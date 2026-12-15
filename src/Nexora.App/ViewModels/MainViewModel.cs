using System.Collections.ObjectModel;
using System.Text;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nexora.App.Services;
using Nexora.Audio.Recording;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Speech.Configuration;
using Nexora.Speech.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Central MVVM coordinator for live audio capture, VAD/Whisper transcription, question detection,
/// context retrieval, throttled AI answer streaming, and accessibility/theme controls.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    internal const string ConsentSettingKey = "audio.consent.acknowledged";
    private static readonly TimeSpan StreamThrottleInterval = TimeSpan.FromMilliseconds(60);

    private readonly IAudioDeviceEnumerator _deviceEnumerator;
    private readonly IAudioCapture _audioCapture;
    private readonly ISettingsRepository _settingsRepository;
    private readonly ISessionRepository _sessionRepository;
    private readonly IVoiceActivityDetector _vad;
    private readonly ITranscriber _transcriber;
    private readonly IQuestionDetector _questionDetector;
    private readonly IContextRetriever _contextRetriever;
    private readonly ILanguageModel _languageModel;
    private readonly IAiSettingsService _aiSettingsService;
    private readonly SpeechModelOptions _speechModelOptions;
    private readonly ModelDownloadHelper _modelDownloader;
    private readonly IConsentDialogService _consentDialogService;
    private readonly IFileSaveDialogService _fileSaveDialogService;
    private readonly IClipboardService _clipboardService;
    private readonly IThemeService _themeService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ILogger<MainViewModel> _logger;

    private readonly PcmCaptureBuffer _microphoneBuffer = new();
    private readonly PcmCaptureBuffer _systemAudioBuffer = new();
    private readonly Channel<SpeechSegment> _speechSegmentQueue;
    private readonly CancellationTokenSource _backgroundCts = new();
    private readonly Task _microphoneReaderTask;
    private readonly Task _systemReaderTask;
    private readonly Task _transcriptionWorkerTask;

    private CancellationTokenSource? _answerGenerationCts;
    private InterviewSession? _activeSession;
    private RetrievalResult? _lastRetrieval;

    [ObservableProperty]
    private AudioDeviceInfo? _selectedMicrophoneDevice;

    [ObservableProperty]
    private AudioDeviceInfo? _selectedSystemDevice;

    [ObservableProperty]
    private bool _captureMicrophone = true;

    [ObservableProperty]
    private bool _captureSystemAudio = true;

    [ObservableProperty]
    private bool _isPracticeMode = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSessionActive))]
    [NotifyPropertyChangedFor(nameof(RecordingStatusLabel))]
    [NotifyCanExecuteChangedFor(nameof(StartCaptureCommand))]
    [NotifyCanExecuteChangedFor(nameof(PauseSessionCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCaptureCommand))]
    private bool _isCapturing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSessionActive))]
    [NotifyPropertyChangedFor(nameof(RecordingStatusLabel))]
    [NotifyPropertyChangedFor(nameof(PauseButtonLabel))]
    [NotifyCanExecuteChangedFor(nameof(StartCaptureCommand))]
    [NotifyCanExecuteChangedFor(nameof(PauseSessionCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCaptureCommand))]
    private bool _isPaused;

    [ObservableProperty]
    private double _microphoneLevel;

    [ObservableProperty]
    private double _systemAudioLevel;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveMicrophoneWavCommand))]
    private bool _hasMicrophoneAudio;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSystemWavCommand))]
    private bool _hasSystemAudio;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnswerModeSelected))]
    [NotifyPropertyChangedFor(nameof(IsAnalyzeModeSelected))]
    private AssistantMode _selectedAssistantMode = AssistantMode.Answer;

    [ObservableProperty]
    private string _detectedQuestion = string.Empty;

    [ObservableProperty]
    private string _detectedCategoryLabel = "Awaiting question";

    [ObservableProperty]
    private string _manualQuestionInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyAnswerCommand))]
    private string _streamedAnswer = string.Empty;

    [ObservableProperty]
    private string _answerPanelTitle = "Suggested Answer";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RegenerateAnswerCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExplainTechnicallyCommand))]
    private bool _isGeneratingAnswer;

    [ObservableProperty]
    private bool _hasMissingEvidenceWarning;

    [ObservableProperty]
    private bool _copiedBannerVisible;

    [ObservableProperty]
    private string _modelStatusBadge = "Ollama (Local)";

    [ObservableProperty]
    private string _vadStatus = "VAD: Ready";

    [ObservableProperty]
    private string _transcriptionStatus = "STT: Ready";

    [ObservableProperty]
    private string _aiStatus = "AI: Ready";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionableError))]
    private string? _actionableErrorMessage;

    [ObservableProperty]
    private string _statusMessage = "Ready. Import your profile or click Start Session to begin.";

    [ObservableProperty]
    private bool _isSetupDrawerOpen;

    [ObservableProperty]
    private bool _isHighContrast;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadSpeechModelsCommand))]
    private bool _isDownloadingSpeechModels;

    [ObservableProperty]
    private double _speechModelDownloadProgress;

    [ObservableProperty]
    private string _speechModelsStatusText = "Speech models status unavailable.";

    public MainViewModel(
        IAudioDeviceEnumerator deviceEnumerator,
        IAudioCapture audioCapture,
        ISettingsRepository settingsRepository,
        ISessionRepository sessionRepository,
        IVoiceActivityDetector vad,
        ITranscriber transcriber,
        IQuestionDetector questionDetector,
        IContextRetriever contextRetriever,
        ILanguageModel languageModel,
        IAiSettingsService aiSettingsService,
        SpeechModelOptions speechModelOptions,
        ModelDownloadHelper modelDownloader,
        IConsentDialogService consentDialogService,
        IFileSaveDialogService fileSaveDialogService,
        IClipboardService clipboardService,
        IThemeService themeService,
        IUiDispatcher uiDispatcher,
        ProfileViewModel profile,
        ContextViewModel context,
        AiAssistantViewModel assistant,
        ILogger<MainViewModel> logger)
    {
        _deviceEnumerator = deviceEnumerator ?? throw new ArgumentNullException(nameof(deviceEnumerator));
        _audioCapture = audioCapture ?? throw new ArgumentNullException(nameof(audioCapture));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _vad = vad ?? throw new ArgumentNullException(nameof(vad));
        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        _questionDetector = questionDetector ?? throw new ArgumentNullException(nameof(questionDetector));
        _contextRetriever = contextRetriever ?? throw new ArgumentNullException(nameof(contextRetriever));
        _languageModel = languageModel ?? throw new ArgumentNullException(nameof(languageModel));
        _aiSettingsService = aiSettingsService ?? throw new ArgumentNullException(nameof(aiSettingsService));
        _speechModelOptions = speechModelOptions ?? throw new ArgumentNullException(nameof(speechModelOptions));
        _modelDownloader = modelDownloader ?? throw new ArgumentNullException(nameof(modelDownloader));
        _consentDialogService = consentDialogService ?? throw new ArgumentNullException(nameof(consentDialogService));
        _fileSaveDialogService = fileSaveDialogService ?? throw new ArgumentNullException(nameof(fileSaveDialogService));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Assistant = assistant ?? throw new ArgumentNullException(nameof(assistant));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _speechSegmentQueue = Channel.CreateBounded<SpeechSegment>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

        _deviceEnumerator.DevicesChanged += OnDevicesChanged;
        _audioCapture.SourceStatusChanged += OnSourceStatusChanged;
        _vad.SpeechStarted += OnVadSpeechStarted;
        _vad.SpeechEnded += OnVadSpeechEnded;

        RefreshDevices();
        RefreshSpeechModelStatus();

        _microphoneReaderTask = Task.Run(() => ConsumeFramesAsync(
            _audioCapture.MicrophoneFrames,
            _microphoneBuffer,
            level => MicrophoneLevel = level,
            () => HasMicrophoneAudio = true,
            _backgroundCts.Token));

        _systemReaderTask = Task.Run(() => ConsumeFramesAsync(
            _audioCapture.SystemAudioFrames,
            _systemAudioBuffer,
            level => SystemAudioLevel = level,
            () => HasSystemAudio = true,
            _backgroundCts.Token));

        _transcriptionWorkerTask = Task.Run(() => ProcessSpeechSegmentsAsync(_backgroundCts.Token));
    }

    public ProfileViewModel Profile { get; }
    public ContextViewModel Context { get; }
    public AiAssistantViewModel Assistant { get; }

    public ObservableCollection<AudioDeviceInfo> MicrophoneDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> SystemDevices { get; } = [];
    public ObservableCollection<TranscriptItemViewModel> TranscriptItems { get; } = [];
    public ObservableCollection<RetrievedContextChunk> EvidenceChunks { get; } = [];
    public ObservableCollection<string> FollowUpQuestions { get; } = [];
    public ObservableCollection<string> AnswerCitations { get; } = [];

    public bool IsSessionActive => IsCapturing || IsPaused;
    public bool HasActionableError => !string.IsNullOrWhiteSpace(ActionableErrorMessage);
    public string PauseButtonLabel => IsPaused ? "Resume" : "Pause";

    public string RecordingStatusLabel => IsCapturing
        ? "RECORDING"
        : (IsPaused ? "PAUSED" : "READY");

    public bool IsAnswerModeSelected
    {
        get => SelectedAssistantMode == AssistantMode.Answer;
        set
        {
            if (value)
            {
                SelectedAssistantMode = AssistantMode.Answer;
            }
        }
    }

    public bool IsAnalyzeModeSelected
    {
        get => SelectedAssistantMode == AssistantMode.Analyze;
        set
        {
            if (value)
            {
                SelectedAssistantMode = AssistantMode.Analyze;
            }
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await Profile.LoadProfileCommand.ExecuteAsync(null);
        await Assistant.LoadSettingsCommand.ExecuteAsync(null);
        await RefreshModelStatusAsync(cancellationToken);
    }

    public async Task RefreshModelStatusAsync(CancellationToken cancellationToken = default)
    {
        AiProviderSettings settings = await _aiSettingsService.GetSettingsAsync(cancellationToken);
        ModelStatusBadge = settings.ActiveProvider == LlmProviderKind.Groq
            ? $"Groq • {settings.GroqModel}"
            : $"Ollama • {settings.OllamaModel}";
        AiStatus = settings.ActiveProvider == LlmProviderKind.Groq
            ? "AI: Groq Ready"
            : "AI: Ollama (Local)";
        RefreshSpeechModelStatus();
    }

    private void RefreshSpeechModelStatus()
    {
        bool vadReady = _speechModelOptions.IsSileroModelAvailable;
        bool sttReady = _speechModelOptions.IsWhisperModelAvailable;

        if (vadReady && sttReady)
        {
            SpeechModelsStatusText = "Silero VAD and Whisper Tiny (EN) are ready locally.";
            VadStatus = IsCapturing ? "VAD: Listening" : "VAD: Ready";
            TranscriptionStatus = "STT: Ready";
        }
        else
        {
            SpeechModelsStatusText = "Local speech models are not downloaded yet (optional: download in Setup or type questions directly).";
            VadStatus = vadReady ? "VAD: Ready" : "VAD: Not downloaded";
            TranscriptionStatus = sttReady ? "STT: Ready" : "STT: Not downloaded";
        }
    }

    [RelayCommand]
    public void RefreshDevices()
    {
        IReadOnlyList<AudioDeviceInfo> mics = _deviceEnumerator.GetMicrophoneDevices();
        IReadOnlyList<AudioDeviceInfo> outputs = _deviceEnumerator.GetSystemOutputDevices();

        _uiDispatcher.Invoke(() =>
        {
            string? previousMicId = SelectedMicrophoneDevice?.DeviceId;
            string? previousSystemId = SelectedSystemDevice?.DeviceId;

            MicrophoneDevices.Clear();
            foreach (AudioDeviceInfo mic in mics)
            {
                MicrophoneDevices.Add(mic);
            }

            SystemDevices.Clear();
            foreach (AudioDeviceInfo output in outputs)
            {
                SystemDevices.Add(output);
            }

            SelectedMicrophoneDevice =
                MicrophoneDevices.FirstOrDefault(d => d.DeviceId == previousMicId)
                ?? MicrophoneDevices.FirstOrDefault(d => d.IsDefault)
                ?? MicrophoneDevices.FirstOrDefault();

            SelectedSystemDevice =
                SystemDevices.FirstOrDefault(d => d.DeviceId == previousSystemId)
                ?? SystemDevices.FirstOrDefault(d => d.IsDefault)
                ?? SystemDevices.FirstOrDefault();
        });
    }

    private bool CanStartCapture() => !IsCapturing && !IsPaused;
    private bool CanPauseOrResume() => IsCapturing || IsPaused;
    private bool CanStopCapture() => IsCapturing || IsPaused;
    private bool CanSaveMicrophoneWav() => HasMicrophoneAudio;
    private bool CanSaveSystemWav() => HasSystemAudio;
    private bool CanCopyAnswer() => !string.IsNullOrWhiteSpace(StreamedAnswer);
    private bool CanRegenerateOrExplain() => !IsGeneratingAnswer && !string.IsNullOrWhiteSpace(DetectedQuestion);
    private bool CanDownloadSpeechModels() => !IsDownloadingSpeechModels;

    [RelayCommand(CanExecute = nameof(CanStartCapture))]
    private async Task StartCaptureAsync(CancellationToken cancellationToken)
    {
        ActionableErrorMessage = null;

        if (!CaptureMicrophone && !CaptureSystemAudio)
        {
            ActionableErrorMessage = "Enable at least one audio source (Microphone or System Audio) in Setup.";
            return;
        }

        string? consentValue = await _settingsRepository.GetSettingAsync(ConsentSettingKey, cancellationToken);
        if (!string.Equals(consentValue, "true", StringComparison.OrdinalIgnoreCase))
        {
            bool accepted = await _consentDialogService.ConfirmCaptureConsentAsync(IsPracticeMode, cancellationToken);
            if (!accepted)
            {
                StatusMessage = "Capture did not start because recording consent was declined.";
                return;
            }

            await _settingsRepository.SetSettingAsync(ConsentSettingKey, "true", cancellationToken);
        }

        _microphoneBuffer.Clear();
        _systemAudioBuffer.Clear();
        HasMicrophoneAudio = false;
        HasSystemAudio = false;
        MicrophoneLevel = 0;
        SystemAudioLevel = 0;
        _vad.Reset();

        _activeSession = new InterviewSession(
            Guid.NewGuid(),
            IsPracticeMode ? "Practice Session" : "Assisted Interview Session",
            IsPracticeMode ? SessionMode.Practice : SessionMode.LiveAssisted,
            ConsentAcknowledged: true,
            StartedAtUtc: DateTimeOffset.UtcNow,
            EndedAtUtc: null,
            Notes: null);

        await _sessionRepository.SaveSessionAsync(_activeSession, cancellationToken);

        await StartAudioStreamsAsync(cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanPauseOrResume))]
    private async Task PauseSessionAsync(CancellationToken cancellationToken)
    {
        if (IsCapturing)
        {
            _vad.Flush();
            await _audioCapture.StopAsync(cancellationToken);
            IsCapturing = false;
            IsPaused = true;
            MicrophoneLevel = 0;
            SystemAudioLevel = 0;
            VadStatus = "VAD: Paused";
            StatusMessage = "Session paused. Audio capture is stopped.";
            return;
        }

        if (IsPaused)
        {
            await StartAudioStreamsAsync(cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanStopCapture))]
    private async Task StopCaptureAsync(CancellationToken cancellationToken)
    {
        _vad.Flush();
        await _audioCapture.StopAsync(cancellationToken);

        if (_activeSession is not null)
        {
            InterviewSession completed = _activeSession with { EndedAtUtc = DateTimeOffset.UtcNow };
            await _sessionRepository.SaveSessionAsync(completed, cancellationToken);
            _activeSession = null;
        }

        IsCapturing = false;
        IsPaused = false;
        MicrophoneLevel = 0;
        SystemAudioLevel = 0;
        RefreshSpeechModelStatus();
        StatusMessage = "Session stopped.";
    }

    private async Task StartAudioStreamsAsync(CancellationToken cancellationToken)
    {
        AudioCaptureSelection selection = new(
            SelectedMicrophoneDevice?.DeviceId,
            SelectedSystemDevice?.DeviceId,
            CaptureMicrophone,
            CaptureSystemAudio);

        try
        {
            await _audioCapture.StartAsync(selection, cancellationToken);
            IsCapturing = true;
            IsPaused = false;
            VadStatus = _speechModelOptions.IsSileroModelAvailable ? "VAD: Listening" : "VAD: No model";
            StatusMessage = IsPracticeMode
                ? "Recording active (Practice mode)."
                : "Recording active (Live assisted mode).";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogStartCaptureFailed(_logger, ex);
            IsCapturing = false;
            IsPaused = false;
            ActionableErrorMessage = $"Unable to start audio capture: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SubmitManualQuestionAsync(CancellationToken cancellationToken)
    {
        string question = string.IsNullOrWhiteSpace(ManualQuestionInput)
            ? DetectedQuestion
            : ManualQuestionInput;

        if (string.IsNullOrWhiteSpace(question))
        {
            ActionableErrorMessage = "Enter a question or speak/capture audio to detect a question.";
            return;
        }

        string trimmed = question.Trim();
        ManualQuestionInput = string.Empty;

        TranscriptItems.Add(new TranscriptItemViewModel(
            Guid.NewGuid(),
            AudioSourceKind.Unknown,
            DateTimeOffset.UtcNow,
            trimmed,
            isFinal: true));

        DetectedQuestion = trimmed;
        await GenerateGroundedAnswerAsync(SelectedAssistantMode, cancellationToken);
    }

    [RelayCommand]
    private async Task UseTranscriptItemAsQuestionAsync(TranscriptItemViewModel? item, CancellationToken cancellationToken)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Text))
        {
            return;
        }

        DetectedQuestion = item.Text.Trim();
        await GenerateGroundedAnswerAsync(SelectedAssistantMode, cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanRegenerateOrExplain))]
    private async Task RegenerateAnswerAsync(CancellationToken cancellationToken) =>
        await GenerateGroundedAnswerAsync(SelectedAssistantMode, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanRegenerateOrExplain))]
    private async Task ExplainTechnicallyAsync(CancellationToken cancellationToken) =>
        await GenerateGroundedAnswerAsync(AssistantMode.TechnicalExplanation, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanCopyAnswer))]
    private void CopyAnswer()
    {
        if (string.IsNullOrWhiteSpace(StreamedAnswer))
        {
            return;
        }

        _clipboardService.SetText(StreamedAnswer);
        CopiedBannerVisible = true;
        StatusMessage = "Answer copied to clipboard.";

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1800), _backgroundCts.Token).ConfigureAwait(false);
            _uiDispatcher.Invoke(() => CopiedBannerVisible = false);
        }, _backgroundCts.Token);
    }

    [RelayCommand]
    private void OpenSetupDrawer() => IsSetupDrawerOpen = true;

    [RelayCommand]
    private async Task CloseSetupDrawerAsync()
    {
        IsSetupDrawerOpen = false;
        await RefreshModelStatusAsync();
    }

    [RelayCommand]
    private void ToggleHighContrast()
    {
        IsHighContrast = !IsHighContrast;
        _themeService.ApplyTheme(IsHighContrast);
    }

    [RelayCommand]
    private void DismissError() => ActionableErrorMessage = null;

    [RelayCommand(CanExecute = nameof(CanDownloadSpeechModels))]
    private async Task DownloadSpeechModelsAsync(CancellationToken cancellationToken)
    {
        IsDownloadingSpeechModels = true;
        SpeechModelDownloadProgress = 0;
        ActionableErrorMessage = null;

        try
        {
            Progress<ModelDownloadProgress> progress = new(p =>
            {
                _uiDispatcher.Invoke(() =>
                {
                    SpeechModelDownloadProgress = p.PercentComplete ?? 0;
                    SpeechModelsStatusText = p.PercentComplete.HasValue
                        ? $"Downloading {p.ModelName}: {p.PercentComplete.Value:0}%"
                        : $"Downloading {p.ModelName}...";
                });
            });

            await _modelDownloader.EnsureDefaultSpeechModelsAsync(_speechModelOptions, progress, cancellationToken);
            RefreshSpeechModelStatus();
            StatusMessage = "Local Silero VAD and Whisper models downloaded and SHA-256 verified.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ActionableErrorMessage = $"Model download failed: {ex.Message}";
        }
        finally
        {
            IsDownloadingSpeechModels = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSaveMicrophoneWav))]
    private void SaveMicrophoneWav() =>
        SaveBufferToWav(_microphoneBuffer, "nexora-mic-test.wav", "Microphone");

    [RelayCommand(CanExecute = nameof(CanSaveSystemWav))]
    private void SaveSystemWav() =>
        SaveBufferToWav(_systemAudioBuffer, "nexora-system-test.wav", "System Audio");

    internal async Task GenerateGroundedAnswerAsync(AssistantMode mode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(DetectedQuestion))
        {
            return;
        }

        if (_answerGenerationCts is not null)
        {
            await _answerGenerationCts.CancelAsync();
            _answerGenerationCts.Dispose();
        }

        _answerGenerationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken generationToken = _answerGenerationCts.Token;

        ActionableErrorMessage = null;
        IsGeneratingAnswer = true;
        StreamedAnswer = string.Empty;
        AnswerCitations.Clear();
        AnswerPanelTitle = mode switch
        {
            AssistantMode.Analyze => "Question Analysis",
            AssistantMode.TechnicalExplanation => "Technical Explanation",
            _ => "Suggested Answer"
        };

        try
        {
            AiStatus = "AI: Retrieving context...";
            RetrievalResult retrieval = await _contextRetriever.RetrieveAsync(DetectedQuestion, topK: 5, generationToken);
            _lastRetrieval = retrieval;

            DetectedCategoryLabel = $"{retrieval.Classification.Category} ({retrieval.Classification.Confidence:P0})";
            HasMissingEvidenceWarning = retrieval.Chunks.Count == 0 || retrieval.Chunks[0].Confidence < 0.30;

            EvidenceChunks.Clear();
            foreach (RetrievedContextChunk chunk in retrieval.Chunks)
            {
                EvidenceChunks.Add(chunk);
            }

            foreach (string citation in retrieval.Chunks.Select(c => c.SourceLabel).Distinct(StringComparer.Ordinal))
            {
                AnswerCitations.Add(citation);
            }

            FollowUpQuestions.Clear();
            foreach (string followUp in FollowUpQuestionGenerator.Generate(retrieval.Classification, retrieval.Chunks))
            {
                FollowUpQuestions.Add(followUp);
            }

            CandidateProfile? profile = await _settingsRepository.GetProfileAsync(generationToken);
            LanguageModelRequest request = new(
                DetectedQuestion,
                retrieval.Classification,
                retrieval.Chunks,
                profile,
                mode);

            AiProviderSettings aiSettings = await _aiSettingsService.GetSettingsAsync(generationToken);
            AiStatus = aiSettings.ActiveProvider == LlmProviderKind.Groq
                ? "AI: Streaming (Groq)..."
                : "AI: Streaming (Ollama)...";

            // Throttle token UI updates (~60 ms) so fast streaming never saturates WPF layout.
            StringBuilder buffer = new();
            DateTimeOffset lastUiFlush = DateTimeOffset.MinValue;

            await foreach (string token in _languageModel.StreamAnswerAsync(request, generationToken).ConfigureAwait(false))
            {
                buffer.Append(token);
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (now - lastUiFlush >= StreamThrottleInterval)
                {
                    lastUiFlush = now;
                    string snapshot = buffer.ToString();
                    _uiDispatcher.Invoke(() => StreamedAnswer = snapshot);
                }
            }

            string finalAnswer = buffer.ToString().Trim();
            _uiDispatcher.Invoke(() =>
            {
                StreamedAnswer = finalAnswer;
                AiStatus = aiSettings.ActiveProvider == LlmProviderKind.Groq ? "AI: Groq Ready" : "AI: Ollama (Local)";
                StatusMessage = "Grounded answer ready.";
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer question or cancellation.
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            LogGenerationFailed(_logger, ex);
            _uiDispatcher.Invoke(() =>
            {
                ActionableErrorMessage = ex.Message;
                AiStatus = "AI: Action needed";
            });
        }
        finally
        {
            _uiDispatcher.Invoke(() =>
            {
                IsGeneratingAnswer = false;
                RegenerateAnswerCommand.NotifyCanExecuteChanged();
                ExplainTechnicallyCommand.NotifyCanExecuteChanged();
            });
        }
    }

    private void SaveBufferToWav(PcmCaptureBuffer buffer, string defaultFileName, string label)
    {
        IReadOnlyList<byte[]> chunks = buffer.Snapshot();
        if (chunks.Count == 0)
        {
            StatusMessage = $"No {label} audio recorded yet.";
            return;
        }

        string? filePath = _fileSaveDialogService.PickWavSavePath(defaultFileName);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        AudioWavWriter.WritePcm16MonoWav(filePath, chunks);
        StatusMessage = $"Saved {label} WAV to {filePath}.";
    }

    private async Task ConsumeFramesAsync(
        ChannelReader<AudioFrame> reader,
        PcmCaptureBuffer buffer,
        Action<double> updateLevel,
        Action markHasAudio,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (AudioFrame frame in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!IsCapturing)
                {
                    continue;
                }

                buffer.Append(frame.Pcm16Bytes.Span);
                _vad.ProcessAudio(frame.Source, frame.Pcm16Bytes.Span, frame.CapturedAtUtc);

                double meterPercent = ScaleRmsToMeterPercent(frame.RmsLevel);
                _uiDispatcher.Invoke(() =>
                {
                    if (IsCapturing)
                    {
                        updateLevel(meterPercent);
                        markHasAudio();
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
    }

    private async Task ProcessSpeechSegmentsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (SpeechSegment segment in _speechSegmentQueue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!_transcriber.IsModelConfigured)
                {
                    continue;
                }

                _uiDispatcher.Invoke(() => TranscriptionStatus = "STT: Transcribing...");

                TranscriptUpdate? finalUpdate = null;
                await foreach (TranscriptUpdate update in _transcriber.TranscribeSegmentAsync(segment, cancellationToken).ConfigureAwait(false))
                {
                    if (update.IsFinal)
                    {
                        finalUpdate = update;
                    }

                    _uiDispatcher.Invoke(() => UpsertTranscriptItem(update));
                }

                if (finalUpdate is not null && !string.IsNullOrWhiteSpace(finalUpdate.Text))
                {
                    if (_activeSession is not null)
                    {
                        TranscriptSegment dbSegment = new(
                            finalUpdate.SegmentId,
                            _activeSession.Id,
                            finalUpdate.Source,
                            SpeakerAttribution.Uncertain,
                            finalUpdate.Text,
                            (long)finalUpdate.StartOffset.TotalMilliseconds,
                            (long)finalUpdate.EndOffset.TotalMilliseconds,
                            finalUpdate.TimestampUtc);

                        await _sessionRepository.AddTranscriptSegmentAsync(dbSegment, cancellationToken).ConfigureAwait(false);
                    }

                    QuestionDetectionResult detection = _questionDetector.Detect(finalUpdate.Text);
                    if (detection.IsQuestion)
                    {
                        _uiDispatcher.Invoke(() => DetectedQuestion = detection.QuestionText);
                        await GenerateGroundedAnswerAsync(SelectedAssistantMode, cancellationToken).ConfigureAwait(false);
                    }
                }

                _uiDispatcher.Invoke(() => TranscriptionStatus = "STT: Ready");
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
        catch (Exception ex)
        {
            LogTranscriptionFailed(_logger, ex);
            _uiDispatcher.Invoke(() => ActionableErrorMessage = $"Transcription error: {ex.Message}");
        }
    }

    private void UpsertTranscriptItem(TranscriptUpdate update)
    {
        TranscriptItemViewModel? existing = TranscriptItems.FirstOrDefault(item => item.SegmentId == update.SegmentId);
        if (existing is not null)
        {
            existing.UpdateFrom(update);
            return;
        }

        TranscriptItems.Add(new TranscriptItemViewModel(
            update.SegmentId,
            update.Source,
            update.TimestampUtc,
            update.Text,
            update.IsFinal,
            update.Diarization));
    }

    private void OnVadSpeechStarted(object? sender, SpeechStartedEventArgs e)
    {
        _uiDispatcher.Invoke(() =>
        {
            VadStatus = $"VAD: Speech ({(e.Source == AudioSourceKind.Microphone ? "Mic" : "System")})";
            if (_transcriber.IsModelConfigured)
            {
                UpsertTranscriptItem(new TranscriptUpdate(
                    e.SegmentId,
                    e.Source,
                    "Listening...",
                    IsFinal: false,
                    e.StartOffset,
                    e.StartOffset,
                    e.TimestampUtc,
                    new SpeakerDiarizationHint(null, null)));
            }
        });
    }

    private void OnVadSpeechEnded(object? sender, SpeechEndedEventArgs e)
    {
        _uiDispatcher.Invoke(() => VadStatus = IsCapturing ? "VAD: Listening" : "VAD: Ready");
        _speechSegmentQueue.Writer.TryWrite(e.Segment);
    }

    internal static double ScaleRmsToMeterPercent(double rms)
    {
        if (rms <= 0.0001)
        {
            return 0.0;
        }

        double dbfs = 20.0 * Math.Log10(rms);
        return Math.Clamp(((dbfs + 60.0) / 60.0) * 100.0, 0.0, 100.0);
    }

    private void OnDevicesChanged(object? sender, EventArgs e) => RefreshDevices();

    private void OnSourceStatusChanged(object? sender, AudioSourceStatusChangedEventArgs e)
    {
        _uiDispatcher.Invoke(() =>
        {
            if (e.State is AudioSourceState.Disconnected or AudioSourceState.Error)
            {
                IsCapturing = _audioCapture.IsCapturing;
                if (e.SourceKind == AudioSourceKind.Microphone)
                {
                    MicrophoneLevel = 0;
                }
                else if (e.SourceKind == AudioSourceKind.SystemAudio)
                {
                    SystemAudioLevel = 0;
                }

                if (!string.IsNullOrWhiteSpace(e.Message))
                {
                    ActionableErrorMessage = $"{e.SourceKind}: {e.Message}";
                }
            }
            else if (!string.IsNullOrWhiteSpace(e.Message))
            {
                StatusMessage = $"{e.SourceKind}: {e.Message}";
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to start audio capture.")]
    private static partial void LogStartCaptureFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Background speech transcription worker failed.")]
    private static partial void LogTranscriptionFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Answer generation failed.")]
    private static partial void LogGenerationFailed(ILogger logger, Exception exception);

    public async ValueTask DisposeAsync()
    {
        _deviceEnumerator.DevicesChanged -= OnDevicesChanged;
        _audioCapture.SourceStatusChanged -= OnSourceStatusChanged;
        _vad.SpeechStarted -= OnVadSpeechStarted;
        _vad.SpeechEnded -= OnVadSpeechEnded;

        _speechSegmentQueue.Writer.TryComplete();
        _answerGenerationCts?.Cancel();
        _answerGenerationCts?.Dispose();

        await _backgroundCts.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(
            Task.WhenAll(_microphoneReaderTask, _systemReaderTask, _transcriptionWorkerTask),
            Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        _backgroundCts.Dispose();
    }
}
