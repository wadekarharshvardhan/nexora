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
    private readonly Queue<string> _recentSessionTurns = new();

    private Channel<AudioFrame>? _vadInputChannel;
    private Channel<SpeechSegment>? _systemSttChannel;
    private Channel<SpeechSegment>? _micSttChannel;
    private Channel<bool>? _sttWakeSignal;
    private Channel<TranscriptUpdate>? _questionDetectorChannel;
    private Channel<AiWorkItem>? _aiInputChannel;

    private SpeechSegment? _latestSystemSnapshot;
    private SpeechSegment? _latestMicSnapshot;

    private CancellationTokenSource? _pipelineCts;
    private CancellationTokenSource? _activeAiJobCts;
    private Task? _vadTask;
    private Task? _sttTask;
    private Task? _questionDetectorTask;
    private Task? _aiTask;

    private volatile bool _isRunning;
    private volatile bool _acceptingAudio;
    private long _latestAiRequestId;
    private long _latestUserRequestId;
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

            lock (_recentSessionTurns)
            {
                _recentSessionTurns.Clear();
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
            _sttWakeSignal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false
            });
            Interlocked.Exchange(ref _latestSystemSnapshot, null);
            Interlocked.Exchange(ref _latestMicSnapshot, null);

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

            _vad.Reset();
            _vad.SpeechStarted += OnVadSpeechStarted;
            _vad.SpeechSnapshotReady += OnVadSpeechSnapshotReady;
            _vad.SpeechEnded += OnVadSpeechEnded;

            _acceptingAudio = true;
            _isRunning = true;

            _ = Task.Run(() => WarmUpTranscriberSafeAsync(stageToken), stageToken);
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

        long reqId = Interlocked.Increment(ref _latestAiRequestId);
        Volatile.Write(ref _latestUserRequestId, reqId);
        EnqueueLatestAiWork(new AiWorkItem(questionText.Trim(), mode, IsUserInitiated: true, reqId));
    }

    /// <inheritdoc />
    public void CancelActiveAiRequest()
    {
        Interlocked.Increment(ref _latestAiRequestId);
        Volatile.Write(ref _latestUserRequestId, 0);
        CancelActiveAiJob();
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
            _vad.SpeechSnapshotReady -= OnVadSpeechSnapshotReady;
            _vad.SpeechEnded -= OnVadSpeechEnded;

            // Stage 2: Drain STT (system-audio priority first, then microphone).
            Interlocked.Exchange(ref _latestSystemSnapshot, null);
            Interlocked.Exchange(ref _latestMicSnapshot, null);
            _systemSttChannel?.Writer.TryComplete();
            _micSttChannel?.Writer.TryComplete();
            _sttWakeSignal?.Writer.TryComplete();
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
        ChannelReader<bool> wakeReader = _sttWakeSignal!.Reader;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                SpeechSegment? nextSegment = null;
                bool isFinalSegment = true;

                // Priority policy: finalized SystemAudio -> finalized Microphone -> latest SystemAudio snapshot -> latest Microphone snapshot.
                if (systemReader.TryRead(out SpeechSegment? sysSegment))
                {
                    ClearSnapshotIfSameSegment(ref _latestSystemSnapshot, sysSegment.SegmentId);
                    nextSegment = sysSegment;
                }
                else if (micReader.TryRead(out SpeechSegment? micSegment))
                {
                    ClearSnapshotIfSameSegment(ref _latestMicSnapshot, micSegment.SegmentId);
                    nextSegment = micSegment;
                }
                else if (Interlocked.Exchange(ref _latestSystemSnapshot, null) is { } sysSnapshot)
                {
                    nextSegment = sysSnapshot;
                    isFinalSegment = false;
                }
                else if (Interlocked.Exchange(ref _latestMicSnapshot, null) is { } micSnapshot)
                {
                    nextSegment = micSnapshot;
                    isFinalSegment = false;
                }
                else
                {
                    if (!await wakeReader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    while (wakeReader.TryRead(out _))
                    {
                    }

                    continue;
                }

                await TranscribeWithGateAsync(nextSegment, isFinalSegment, cancellationToken).ConfigureAwait(false);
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

    private async Task WarmUpTranscriberSafeAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_transcriber.IsModelConfigured)
            {
                await _transcriber.WarmUpAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected if session stops before warmup finishes.
        }
        catch (Exception ex)
        {
            EmitUiEvent(new PipelineErrorUiEvent("STT", $"Model warmup error: {ex.Message}"));
        }
    }

    private async Task TranscribeWithGateAsync(SpeechSegment segment, bool isFinalSegment, CancellationToken cancellationToken)
    {
        if (!_transcriber.IsModelConfigured)
        {
            return;
        }

        await _sttConcurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EmitUiEvent(new PipelineStageStatusUiEvent("STT", "STT: Transcribing..."));

            SpeechSegment transcriberInput = isFinalSegment ? segment : segment with { IsPartialSnapshot = true };
            await foreach (TranscriptUpdate update in _transcriber.TranscribeSegmentAsync(transcriberInput, cancellationToken).ConfigureAwait(false))
            {
                TranscriptUpdate normalized = isFinalSegment ? update : update with { IsFinal = false };
                EmitUiEvent(new TranscriptUiEvent(normalized));

                if (isFinalSegment
                    && normalized.IsFinal
                    && !string.IsNullOrWhiteSpace(normalized.Text)
                    && _questionDetectorChannel is not null)
                {
                    await _questionDetectorChannel.Writer.WriteAsync(normalized, cancellationToken).ConfigureAwait(false);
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
        Dictionary<AudioSourceKind, SourceUtteranceContext> contexts = [];
        TimeSpan contextExpiry = TimeSpan.FromSeconds(15);
        const int maxContextChars = 1400;

        try
        {
            await foreach (TranscriptUpdate update in input.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.IsNullOrWhiteSpace(update.Text))
                {
                    continue;
                }

                if (!contexts.TryGetValue(update.Source, out SourceUtteranceContext? sourceContext))
                {
                    sourceContext = new SourceUtteranceContext(contextExpiry, maxContextChars);
                    contexts[update.Source] = sourceContext;
                }

                string combinedQuestionContext = sourceContext.AppendAndBuild(update.Text, update.TimestampUtc);

                QuestionDetectionResult latestDetection = _questionDetector.Detect(update.Text);
                QuestionDetectionResult combinedDetection = latestDetection.IsQuestion
                    ? new QuestionDetectionResult(true, combinedQuestionContext, latestDetection.Confidence)
                    : (string.Equals(combinedQuestionContext, update.Text, StringComparison.Ordinal)
                        ? latestDetection
                        : _questionDetector.Detect(combinedQuestionContext));

                if (!combinedDetection.IsQuestion)
                {
                    continue;
                }

                string dispatchText = combinedDetection.QuestionText;
                sourceContext.Clear();

                // Never override an active user-initiated Ask/Regenerate/Explain request with passive background audio.
                if (Volatile.Read(ref _latestUserRequestId) != 0 || _llmConcurrencyGate.CurrentCount == 0)
                {
                    continue;
                }

                EmitUiEvent(new QuestionDetectedUiEvent(dispatchText, combinedDetection.Confidence));
                long reqId = Interlocked.Increment(ref _latestAiRequestId);
                EnqueueLatestAiWork(new AiWorkItem(dispatchText, AssistantMode.Answer, IsUserInitiated: false, reqId));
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
                if (item.RequestId != Volatile.Read(ref _latestAiRequestId))
                {
                    continue;
                }

                await _llmConcurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                CancellationTokenSource jobCts = CreateActiveAiJobCts(cancellationToken);
                using CancellationTokenSource timeoutCts = new(_options.AiJobTimeout);
                using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(jobCts.Token, timeoutCts.Token);

                try
                {
                    await ProcessAiWorkItemAsync(item, linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    if (timeoutCts.IsCancellationRequested && !jobCts.IsCancellationRequested)
                    {
                        EmitUiEvent(new PipelineErrorUiEvent("AI", "AI request timed out. Click Clear or switch models in Setup -> AI."));
                    }
                    else if (item.RequestId == Volatile.Read(ref _latestAiRequestId))
                    {
                        // Reset stage indicator only when no newer request is already queued.
                        EmitUiEvent(new PipelineStageStatusUiEvent("AI", "AI: Ready"));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    EmitUiEvent(new PipelineErrorUiEvent("AI", ex.Message));
                }
                finally
                {
                    if (item.IsUserInitiated && item.RequestId == Volatile.Read(ref _latestUserRequestId))
                    {
                        Interlocked.CompareExchange(ref _latestUserRequestId, 0, item.RequestId);
                    }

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

        string? recentContext = BuildRecentSessionContext(item.QuestionText);
        LanguageModelRequest request = new(
            item.QuestionText,
            classification,
            [],
            Profile: null,
            item.Mode,
            recentContext);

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

        RecordSessionTurn(item.QuestionText, finalText);
        EmitUiEvent(new AnswerCompletedUiEvent(item.QuestionText, item.Mode, finalText));
        EmitUiEvent(new PipelineStageStatusUiEvent("AI", "AI: Ready"));
    }

    private string? BuildRecentSessionContext(string currentQuestion)
    {
        if (!IsFollowUpQuestion(currentQuestion))
        {
            return null;
        }

        lock (_recentSessionTurns)
        {
            if (_recentSessionTurns.Count == 0)
            {
                return null;
            }

            List<string> relevant = [.. _recentSessionTurns.Where(t => !t.StartsWith($"Q: {currentQuestion.Trim()}", StringComparison.OrdinalIgnoreCase))];
            return relevant.Count == 0 ? null : string.Join("\n\n", relevant);
        }
    }

    internal static bool IsFollowUpQuestion(string question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return false;
        }

        string lower = question.Trim().ToLowerInvariant();
        string[] tokens = lower.Split([' ', '\t', ',', '.', '?', '!'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
        {
            if (token is "it" or "its" or "this" or "that" or "these" or "those" or "above" or "previous"
                or "optimize" or "complexity" or "elaborate" or "further" or "more" or "also" or "instead"
                or "follow-up" or "followup" or "इसे" or "इसका" or "इसकी" or "यामध्ये" or "हे" or "ते")
            {
                return true;
            }
        }

        return lower.StartsWith("why ", StringComparison.Ordinal)
            || lower.StartsWith("how about ", StringComparison.Ordinal)
            || lower.StartsWith("what about ", StringComparison.Ordinal);
    }

    private void RecordSessionTurn(string question, string answer)
    {
        string trimmedQ = question.Trim();
        string trimmedA = answer.Trim();
        if (trimmedA.Length > 160)
        {
            trimmedA = trimmedA[..160] + "...";
        }

        string entry = $"Q: {trimmedQ}\nA: {trimmedA}";
        lock (_recentSessionTurns)
        {
            _recentSessionTurns.Enqueue(entry);
            while (_recentSessionTurns.Count > 2)
            {
                _recentSessionTurns.Dequeue();
            }
        }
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

    private void OnVadSpeechSnapshotReady(object? sender, SpeechEndedEventArgs e)
    {
        if (!_transcriber.IsModelConfigured)
        {
            return;
        }

        if (e.Segment.Source == AudioSourceKind.SystemAudio)
        {
            Interlocked.Exchange(ref _latestSystemSnapshot, e.Segment);
        }
        else
        {
            Interlocked.Exchange(ref _latestMicSnapshot, e.Segment);
        }

        _sttWakeSignal?.Writer.TryWrite(true);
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
            _sttWakeSignal?.Writer.TryWrite(true);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
        {
            // Ignore segments arriving after shutdown began.
        }
    }

    private static void ClearSnapshotIfSameSegment(ref SpeechSegment? slot, Guid finalizedSegmentId)
    {
        SpeechSegment? current = Volatile.Read(ref slot);
        if (current is not null && current.SegmentId == finalizedSegmentId)
        {
            Interlocked.CompareExchange(ref slot, null, current);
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

    private sealed record AiWorkItem(string QuestionText, AssistantMode Mode, bool IsUserInitiated, long RequestId);

    private sealed class SourceUtteranceContext
    {
        private readonly TimeSpan _expiry;
        private readonly int _maxChars;
        private readonly List<(DateTimeOffset TimestampUtc, string Text)> _parts = [];
        private DateTimeOffset _lastUpdatedUtc = DateTimeOffset.MinValue;

        public SourceUtteranceContext(TimeSpan expiry, int maxChars)
        {
            _expiry = expiry;
            _maxChars = maxChars;
        }

        public string AppendAndBuild(string text, DateTimeOffset timestampUtc)
        {
            string trimmed = text.Trim();
            if (_lastUpdatedUtc != DateTimeOffset.MinValue && (timestampUtc - _lastUpdatedUtc) > _expiry)
            {
                _parts.Clear();
            }

            _parts.Add((timestampUtc, trimmed));
            _lastUpdatedUtc = timestampUtc;

            while (_parts.Count > 1 && ComputeLength() > _maxChars)
            {
                _parts.RemoveAt(0);
            }

            return string.Join(' ', _parts.Select(p => p.Text));
        }

        public void Clear()
        {
            _parts.Clear();
            _lastUpdatedUtc = DateTimeOffset.MinValue;
        }

        private int ComputeLength() =>
            _parts.Sum(p => p.Text.Length) + Math.Max(0, _parts.Count - 1);
    }
}
