using System.Text;
using System.Threading.Channels;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Core.Pipeline;

/// <summary>
/// Bounded-channel pipeline connecting Audio -> VAD -> STT -> Question detector -> Retriever -> LLM -> UI.
/// </summary>
public sealed class SessionPipeline : ISessionPipeline
{
    private readonly IVoiceActivityDetector _vad;
    private readonly ITranscriber _transcriber;
    private readonly IQuestionDetector _questionDetector;
    private readonly IContextRetriever? _contextRetriever;
    private readonly ILanguageModel _languageModel;
    private readonly ISettingsRepository? _settingsRepository;
    private readonly PipelineOptions _options;

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _sttConcurrencyGate;
    private readonly SemaphoreSlim _llmConcurrencyGate;
    private readonly Channel<PipelineUiEvent> _uiEventsChannel;
    private readonly object _aiCtsLock = new();
    private readonly List<string> _shutdownOrder = [];

    private Channel<AudioFrame>? _vadInputChannel;
    private Channel<SpeechSegment>? _systemSttChannel;
    private Channel<SpeechSegment>? _micSttChannel;
    private Channel<TranscriptUpdate>? _questionDetectorChannel;
    private Channel<AiWorkItem>? _aiInputChannel;

    private CancellationTokenSource? _pipelineCts;
    private CancellationTokenSource? _activeAiJobCts;
    private Task? _vadTask;
    private Task? _sttTask;
    private Task? _questionDetectorTask;
    private Task? _aiTask;

    private volatile bool _isRunning;
    private volatile bool _acceptingAudio;
    private bool _disposed;

    public SessionPipeline(
        IVoiceActivityDetector vad,
        ITranscriber transcriber,
        IQuestionDetector questionDetector,
        IContextRetriever? contextRetriever,
        ILanguageModel languageModel,
        ISettingsRepository? settingsRepository = null,
        PipelineOptions? options = null)
    {
        _vad = vad ?? throw new ArgumentNullException(nameof(vad));
        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        _questionDetector = questionDetector ?? throw new ArgumentNullException(nameof(questionDetector));
        _contextRetriever = contextRetriever;
        _languageModel = languageModel ?? throw new ArgumentNullException(nameof(languageModel));
        _settingsRepository = settingsRepository;
        _options = options ?? new PipelineOptions();

        int maxStt = Math.Max(1, _options.MaxConcurrentSttJobs);
        int maxLlm = Math.Max(1, _options.MaxConcurrentLlmJobs);
        _sttConcurrencyGate = new SemaphoreSlim(maxStt, maxStt);
        _llmConcurrencyGate = new SemaphoreSlim(maxLlm, maxLlm);

        _uiEventsChannel = Channel.CreateBounded<PipelineUiEvent>(new BoundedChannelOptions(_options.UiEventChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false
        });
    }

    public bool IsRunning => _isRunning;
    public ChannelReader<PipelineUiEvent> UiEvents => _uiEventsChannel.Reader;

    internal IReadOnlyList<string> LastShutdownOrder
    {
        get
        {
            lock (_shutdownOrder)
            {
                return [.. _shutdownOrder];
            }
        }
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_isRunning)
            {
                return;
            }

            lock (_shutdownOrder)
            {
                _shutdownOrder.Clear();
            }

            _vadInputChannel = Channel.CreateBounded<AudioFrame>(new BoundedChannelOptions(_options.AudioChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });

            // Two bounded Wait channels allow strict System-audio priority over Microphone in STT.
            BoundedChannelOptions sttChannelOptions = new(_options.SttChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            };
            _systemSttChannel = Channel.CreateBounded<SpeechSegment>(sttChannelOptions);
            _micSttChannel = Channel.CreateBounded<SpeechSegment>(sttChannelOptions);

            _questionDetectorChannel = Channel.CreateBounded<TranscriptUpdate>(new BoundedChannelOptions(_options.TranscriptChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

            // Keep only the latest question for the AI stage.
            _aiInputChannel = Channel.CreateBounded<AiWorkItem>(new BoundedChannelOptions(_options.QuestionChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });

            _pipelineCts = new CancellationTokenSource();
            CancellationToken stageToken = _pipelineCts.Token;

            _vad.SpeechStarted += OnVadSpeechStarted;
            _vad.SpeechEnded += OnVadSpeechEnded;

            _acceptingAudio = true;
            _isRunning = true;

            _vadTask = Task.Run(() => RunVadStageAsync(stageToken), stageToken);
            _sttTask = Task.Run(() => RunSttStageAsync(stageToken), stageToken);
            _questionDetectorTask = Task.Run(() => RunQuestionDetectorStageAsync(stageToken), stageToken);
            _aiTask = Task.Run(() => RunAiStageAsync(stageToken), stageToken);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <inheritdoc />
    public void EnqueueAudioFrame(AudioFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        if (!_acceptingAudio)
        {
            return;
        }

        _uiEventsChannel.Writer.TryWrite(new AudioLevelUiEvent(frame.Source, frame.RmsLevel));

        Channel<AudioFrame>? vadChannel = _vadInputChannel;
        if (vadChannel is null)
        {
            return;
        }

        // Never block the audio capture thread. Shed silent frames first when queue nears capacity.
        if (frame.RmsLevel < _options.SilenceDropThresholdRms
            && vadChannel.Reader.Count >= Math.Max(1, _options.AudioChannelCapacity - 2))
        {
            return;
        }

        vadChannel.Writer.TryWrite(frame);
    }

    /// <inheritdoc />
    public async Task SubmitQuestionAsync(
        string questionText,
        AssistantMode mode = AssistantMode.Answer,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(questionText);

        if (!_isRunning)
        {
            await StartAsync(cancellationToken).ConfigureAwait(false);
        }

        EnqueueLatestAiWork(new AiWorkItem(questionText.Trim(), mode));
    }

    /// <inheritdoc />
    public async Task StopAsync(bool waitForDrain = true, CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_isRunning)
            {
                return;
            }

            _acceptingAudio = false;

            if (!waitForDrain && _pipelineCts is not null)
            {
                CancelActiveAiJob();
                await _pipelineCts.CancelAsync().ConfigureAwait(false);
            }

            // Stage 1: Stop Audio -> VAD and flush active speech segments.
            _vadInputChannel?.Writer.TryComplete();
            await WaitStageAsync(_vadTask, "VAD", cancellationToken).ConfigureAwait(false);

            _vad.SpeechStarted -= OnVadSpeechStarted;
            _vad.SpeechEnded -= OnVadSpeechEnded;

            // Stage 2: Drain STT (system-audio priority first, then microphone).
            _systemSttChannel?.Writer.TryComplete();
            _micSttChannel?.Writer.TryComplete();
            await WaitStageAsync(_sttTask, "STT", cancellationToken).ConfigureAwait(false);

            // Stage 3: Drain Question Detector.
            _questionDetectorChannel?.Writer.TryComplete();
            await WaitStageAsync(_questionDetectorTask, "QuestionDetector", cancellationToken).ConfigureAwait(false);

            // Stage 4: Drain or stop Retriever + LLM.
            _aiInputChannel?.Writer.TryComplete();
            await WaitStageAsync(_aiTask, "RetrieverAndLlm", cancellationToken).ConfigureAwait(false);

            _pipelineCts?.Dispose();
            _pipelineCts = null;
            _isRunning = false;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task WaitStageAsync(Task? stageTask, string stageName, CancellationToken cancellationToken)
    {
        if (stageTask is null)
        {
            return;
        }

        try
        {
            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_options.StageShutdownTimeout);
            await stageTask.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (_pipelineCts is not null && !_pipelineCts.IsCancellationRequested)
            {
                await _pipelineCts.CancelAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            EmitUiEvent(new PipelineErrorUiEvent(stageName, ex.Message));
        }
        finally
        {
            lock (_shutdownOrder)
            {
                _shutdownOrder.Add(stageName);
            }
        }
    }

    private async Task RunVadStageAsync(CancellationToken cancellationToken)
    {
        Channel<AudioFrame> input = _vadInputChannel!;
        try
        {
            await foreach (AudioFrame frame in input.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                _vad.ProcessAudio(frame.Source, frame.Pcm16Bytes.Span, frame.CapturedAtUtc);
            }

            _vad.Flush();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected during forced stop.
        }
        catch (Exception ex)
        {
            EmitUiEvent(new PipelineErrorUiEvent("VAD", ex.Message));
        }
    }

    private async Task RunSttStageAsync(CancellationToken cancellationToken)
    {
        ChannelReader<SpeechSegment> systemReader = _systemSttChannel!.Reader;
        ChannelReader<SpeechSegment> micReader = _micSttChannel!.Reader;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                SpeechSegment? nextSegment = null;

                // Priority policy: always transcribe SystemAudio before Microphone segments.
                if (systemReader.TryRead(out SpeechSegment? sysSegment))
                {
                    nextSegment = sysSegment;
                }
                else if (micReader.TryRead(out SpeechSegment? micSegment))
                {
                    nextSegment = micSegment;
                }
                else
                {
                    bool sysOpen = !systemReader.Completion.IsCompleted;
                    bool micOpen = !micReader.Completion.IsCompleted;
                    if (!sysOpen && !micOpen)
                    {
                        break;
                    }

                    if (sysOpen && micOpen)
                    {
                        await Task.WhenAny(
                            systemReader.WaitToReadAsync(cancellationToken).AsTask(),
                            micReader.WaitToReadAsync(cancellationToken).AsTask()).ConfigureAwait(false);
                    }
                    else if (sysOpen)
                    {
                        await systemReader.WaitToReadAsync(cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await micReader.WaitToReadAsync(cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                await TranscribeWithGateAsync(nextSegment, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected during forced stop.
        }
        catch (Exception ex)
        {
            EmitUiEvent(new PipelineErrorUiEvent("STT", ex.Message));
        }
    }

    private async Task TranscribeWithGateAsync(SpeechSegment segment, CancellationToken cancellationToken)
    {
        if (!_transcriber.IsModelConfigured)
        {
            return;
        }

        await _sttConcurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EmitUiEvent(new PipelineStageStatusUiEvent("STT", "STT: Transcribing..."));

            await foreach (TranscriptUpdate update in _transcriber.TranscribeSegmentAsync(segment, cancellationToken).ConfigureAwait(false))
            {
                EmitUiEvent(new TranscriptUiEvent(update));

                if (update.IsFinal && !string.IsNullOrWhiteSpace(update.Text) && _questionDetectorChannel is not null)
                {
                    await _questionDetectorChannel.Writer.WriteAsync(update, cancellationToken).ConfigureAwait(false);
                }
            }

            EmitUiEvent(new PipelineStageStatusUiEvent("STT", "STT: Ready"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            EmitUiEvent(new PipelineErrorUiEvent("STT", $"Transcription error: {ex.Message}"));
        }
        finally
        {
            _sttConcurrencyGate.Release();
        }
    }

    private async Task RunQuestionDetectorStageAsync(CancellationToken cancellationToken)
    {
        Channel<TranscriptUpdate> input = _questionDetectorChannel!;
        try
        {
            await foreach (TranscriptUpdate update in input.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                QuestionDetectionResult detection = _questionDetector.Detect(update.Text);
                if (!detection.IsQuestion)
                {
                    continue;
                }

                EmitUiEvent(new QuestionDetectedUiEvent(detection.QuestionText, detection.Confidence));
                EnqueueLatestAiWork(new AiWorkItem(detection.QuestionText, AssistantMode.Answer));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected during forced stop.
        }
        catch (Exception ex)
        {
            EmitUiEvent(new PipelineErrorUiEvent("QuestionDetector", ex.Message));
        }
    }

    private async Task RunAiStageAsync(CancellationToken cancellationToken)
    {
        Channel<AiWorkItem> input = _aiInputChannel!;
        try
        {
            await foreach (AiWorkItem item in input.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await _llmConcurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                CancellationTokenSource jobCts = CreateActiveAiJobCts(cancellationToken);

                try
                {
                    await ProcessAiWorkItemAsync(item, jobCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Previous job superseded by a newer question; reset stage indicator if idle.
                    EmitUiEvent(new PipelineStageStatusUiEvent("AI", "AI: Ready"));
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
                {
                    EmitUiEvent(new PipelineErrorUiEvent("AI", ex.Message));
                }
                finally
                {
                    DisposeActiveAiJobCts(jobCts);
                    _llmConcurrencyGate.Release();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected during forced stop.
        }
    }

    private async Task ProcessAiWorkItemAsync(AiWorkItem item, CancellationToken jobToken)
    {
        _ = _contextRetriever;
        _ = _settingsRepository;

        QuestionClassification classification = new(QuestionCategory.Technical, 1.0, []);
        RetrievalResult retrieval = new(item.QuestionText, classification, [], UsedVectorSearch: false);
        EmitUiEvent(new RetrievalCompletedUiEvent(retrieval));

        EmitUiEvent(new AnswerStreamStartedUiEvent(
            item.QuestionText,
            item.Mode,
            classification,
            []));

        LanguageModelRequest request = new(
            item.QuestionText,
            classification,
            [],
            Profile: null,
            item.Mode);

        EmitUiEvent(new PipelineStageStatusUiEvent("AI", "AI: Streaming..."));

        StringBuilder answerBuffer = new();
        await foreach (string token in _languageModel.StreamAnswerAsync(request, jobToken).ConfigureAwait(false))
        {
            answerBuffer.Append(token);
            EmitUiEvent(new AnswerTokenUiEvent(token));
        }

        string finalText = answerBuffer.ToString().Trim();
        if (string.IsNullOrWhiteSpace(finalText))
        {
            throw new InvalidOperationException("The language model completed without returning any answer text.");
        }

        EmitUiEvent(new AnswerCompletedUiEvent(item.QuestionText, item.Mode, finalText));
        EmitUiEvent(new PipelineStageStatusUiEvent("AI", "AI: Ready"));
    }

    private void EnqueueLatestAiWork(AiWorkItem item)
    {
        // Cancel any in-flight retrieval/LLM job so only the latest question runs.
        CancelActiveAiJob();
        _aiInputChannel?.Writer.TryWrite(item);
    }

    private CancellationTokenSource CreateActiveAiJobCts(CancellationToken pipelineToken)
    {
        CancellationTokenSource jobCts = CancellationTokenSource.CreateLinkedTokenSource(pipelineToken);
        lock (_aiCtsLock)
        {
            _activeAiJobCts = jobCts;
        }

        return jobCts;
    }

    private void CancelActiveAiJob()
    {
        lock (_aiCtsLock)
        {
            _activeAiJobCts?.Cancel();
        }
    }

    private void DisposeActiveAiJobCts(CancellationTokenSource jobCts)
    {
        lock (_aiCtsLock)
        {
            if (ReferenceEquals(_activeAiJobCts, jobCts))
            {
                _activeAiJobCts = null;
            }
        }

        jobCts.Dispose();
    }

    private void OnVadSpeechStarted(object? sender, SpeechStartedEventArgs e)
    {
        EmitUiEvent(new VadActivityUiEvent(e.Source, IsSpeechActive: true, e.SegmentId, e.StartOffset, e.TimestampUtc));

        if (_transcriber.IsModelConfigured)
        {
            EmitUiEvent(new TranscriptUiEvent(new TranscriptUpdate(
                e.SegmentId,
                e.Source,
                "Listening...",
                IsFinal: false,
                e.StartOffset,
                e.StartOffset,
                e.TimestampUtc,
                new SpeakerDiarizationHint(null, null))));
        }
    }

    private void OnVadSpeechEnded(object? sender, SpeechEndedEventArgs e)
    {
        EmitUiEvent(new VadActivityUiEvent(e.Segment.Source, IsSpeechActive: false, e.Segment.SegmentId, e.Segment.EndOffset, e.Segment.StartedAtUtc));

        Channel<SpeechSegment>? target = e.Segment.Source == AudioSourceKind.SystemAudio
            ? _systemSttChannel
            : _micSttChannel;

        if (target is null)
        {
            return;
        }

        CancellationToken token = _pipelineCts?.Token ?? CancellationToken.None;
        try
        {
            target.Writer.WriteAsync(e.Segment, token).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
        {
            // Ignore segments arriving after shutdown began.
        }
    }

    private void EmitUiEvent(PipelineUiEvent uiEvent) =>
        _uiEventsChannel.Writer.TryWrite(uiEvent);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync(waitForDrain: false).ConfigureAwait(false);
        _uiEventsChannel.Writer.TryComplete();
        _sttConcurrencyGate.Dispose();
        _llmConcurrencyGate.Dispose();
        _lifecycleLock.Dispose();
        _disposed = true;
    }

    private sealed record AiWorkItem(string QuestionText, AssistantMode Mode);
}
