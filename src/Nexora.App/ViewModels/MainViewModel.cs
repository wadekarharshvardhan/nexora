using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nexora.App.Models;
using Nexora.App.Services;
using Nexora.Audio.Recording;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Core.Pipeline;
using Nexora.Speech.Configuration;
using Nexora.Speech.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Central MVVM ViewModel consuming <see cref="ISessionPipeline"/> events and coordinating UI state.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    internal const string ConsentSettingKey = "audio.consent.acknowledged";
    internal const string SpeechLanguageSettingKey = "speech.language";
    private const int WaveformBarCount = 16;
    private const double WaveformBaselineHeight = 3.0;
    private static readonly TimeSpan StreamThrottleInterval = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan MeterThrottleInterval = TimeSpan.FromMilliseconds(33);

    private readonly IAudioDeviceEnumerator _deviceEnumerator;
    private readonly IAudioCapture _audioCapture;
    private readonly ISettingsRepository _settingsRepository;
    private readonly ISessionRepository _sessionRepository;
    private readonly ISessionPipeline _pipeline;
    private readonly IAiSettingsService _aiSettingsService;
    private readonly SpeechModelOptions _speechModelOptions;
    private readonly ModelDownloadHelper _modelDownloader;
    private readonly IConsentDialogService _consentDialogService;
    private readonly IFileSaveDialogService _fileSaveDialogService;
    private readonly IClipboardService _clipboardService;
    private readonly IThemeService _themeService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IDataMaintenanceService? _dataMaintenanceService;
    private readonly ILogger<MainViewModel> _logger;

    private readonly PcmCaptureBuffer _microphoneBuffer = new();
    private readonly PcmCaptureBuffer _systemAudioBuffer = new();
    private readonly CancellationTokenSource _backgroundCts = new();
    private readonly Task _microphoneReaderTask;
    private readonly Task _systemReaderTask;
    private readonly Task _pipelineEventsTask;
    private readonly Task _sessionTimerTask;

    private InterviewSession? _activeSession;
    private TimeSpan _accumulatedElapsed = TimeSpan.Zero;
    private DateTimeOffset? _captureSegmentStartedUtc;
    private AudioSourceKind? _lastLiveTranscriptSource;
    private DateTimeOffset _lastLiveFinalUtc = DateTimeOffset.MinValue;
    private string _committedLivePrefix = string.Empty;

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
    [NotifyPropertyChangedFor(nameof(IsNotCapturing))]
    [NotifyPropertyChangedFor(nameof(RecordingStatusLabel))]
    [NotifyPropertyChangedFor(nameof(HeaderStatusText))]
    [NotifyPropertyChangedFor(nameof(ShowLiveTranscriptStrip))]
    [NotifyPropertyChangedFor(nameof(LiveTranscriptDisplayText))]
    [NotifyPropertyChangedFor(nameof(LiveTranscriptDisplaySource))]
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
    [NotifyPropertyChangedFor(nameof(HasDetectedQuestion))]
    [NotifyCanExecuteChangedFor(nameof(RegenerateAnswerCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExplainTechnicallyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAnswerCommand))]
    [NotifyCanExecuteChangedFor(nameof(SubmitManualQuestionCommand))]
    private string _detectedQuestion = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitManualQuestionCommand))]
    private string _manualQuestionInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLiveTranscript))]
    [NotifyPropertyChangedFor(nameof(ShowLiveTranscriptStrip))]
    [NotifyPropertyChangedFor(nameof(LiveTranscriptDisplayText))]
    [NotifyPropertyChangedFor(nameof(LiveTranscriptDisplaySource))]
    [NotifyCanExecuteChangedFor(nameof(SubmitLiveTranscriptCommand))]
    private string _liveTranscriptText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveTranscriptDisplaySource))]
    private string _liveTranscriptSourceLabel = string.Empty;

    [ObservableProperty]
    private bool _isLiveTranscriptFinal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnswerContent))]
    [NotifyPropertyChangedFor(nameof(HeaderStatusText))]
    [NotifyCanExecuteChangedFor(nameof(CopyAnswerCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAnswerCommand))]
    private string _streamedAnswer = string.Empty;

    [ObservableProperty]
    private string _answerPanelTitle = "Suggested Answer";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderStatusText))]
    [NotifyCanExecuteChangedFor(nameof(RegenerateAnswerCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExplainTechnicallyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAnswerCommand))]
    private bool _isGeneratingAnswer;

    [ObservableProperty]
    private bool _copiedBannerVisible;

    [ObservableProperty]
    private string _modelStatusBadge = "G4F • auto";

    [ObservableProperty]
    private string _vadStatus = "VAD: Ready";

    [ObservableProperty]
    private string _transcriptionStatus = "STT: Ready";

    [ObservableProperty]
    private string _aiStatus = "AI: G4F Ready";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionableError))]
    private string? _actionableErrorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderStatusText))]
    private string _statusMessage = "Ready. Ask a question below or click Mic to start.";

    [ObservableProperty]
    private bool _isSetupDrawerOpen;

    [ObservableProperty]
    private bool _isTranscriptDrawerOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHideLabel))]
    private bool _isCardExpanded = true;

    [ObservableProperty]
    private bool _isChatInputVisible = true;

    [ObservableProperty]
    private string _sessionElapsedText = "00:00";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLightTheme))]
    [NotifyPropertyChangedFor(nameof(ThemeToggleLabel))]
    private AppThemeMode _activeThemeMode = AppThemeMode.Dark;

    [ObservableProperty]
    private bool _isHighContrast;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadSpeechModelsCommand))]
    private bool _isDownloadingSpeechModels;

    [ObservableProperty]
    private double _speechModelDownloadProgress;

    [ObservableProperty]
    private string _speechModelsStatusText = "Speech models status unavailable.";

    public sealed record SpeechLanguageOption(string Code, string DisplayName);

    public IReadOnlyList<SpeechLanguageOption> AvailableSpeechLanguages { get; } =
    [
        new("auto", "Auto-detect (English / Hindi / Marathi)"),
        new("hi", "Hindi (हिन्दी)"),
        new("mr", "Marathi (मराठी)"),
        new("en", "English (en)")
    ];

    private SpeechLanguageOption _selectedSpeechLanguage = null!;

    public SpeechLanguageOption SelectedSpeechLanguage
    {
        get => _selectedSpeechLanguage;
        set
        {
            if (value is null || Equals(_selectedSpeechLanguage, value))
            {
                return;
            }

            _selectedSpeechLanguage = value;
            OnPropertyChanged();
            _speechModelOptions.SpeechLanguageCode = value.Code;
            RefreshSpeechModelStatus();
            if ((value.Code is "hi" or "mr")
                && _speechModelOptions.IsWhisperModelAvailable
                && !_speechModelOptions.IsActiveModelMultilingual)
            {
                ActionableErrorMessage = "Hindi & Marathi transcription require the Multilingual Whisper model. Click 'Download & Verify Speech Models' in Setup -> Audio & Speech.";
            }
            else if (ActionableErrorMessage?.Contains("Multilingual Whisper", StringComparison.Ordinal) == true)
            {
                ActionableErrorMessage = null;
            }

            _ = SaveSpeechLanguageSafeAsync(value.Code);
        }
    }

    public MainViewModel(
        IAudioDeviceEnumerator deviceEnumerator,
        IAudioCapture audioCapture,
        ISettingsRepository settingsRepository,
        ISessionRepository sessionRepository,
        ISessionPipeline pipeline,
        IAiSettingsService aiSettingsService,
        SpeechModelOptions speechModelOptions,
        ModelDownloadHelper modelDownloader,
        IConsentDialogService consentDialogService,
        IFileSaveDialogService fileSaveDialogService,
        IClipboardService clipboardService,
        IThemeService themeService,
        IUiDispatcher uiDispatcher,
        AiAssistantViewModel assistant,
        ILogger<MainViewModel> logger,
        IDataMaintenanceService? dataMaintenanceService = null)
    {
        _deviceEnumerator = deviceEnumerator ?? throw new ArgumentNullException(nameof(deviceEnumerator));
        _audioCapture = audioCapture ?? throw new ArgumentNullException(nameof(audioCapture));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _aiSettingsService = aiSettingsService ?? throw new ArgumentNullException(nameof(aiSettingsService));
        _speechModelOptions = speechModelOptions ?? throw new ArgumentNullException(nameof(speechModelOptions));
        _modelDownloader = modelDownloader ?? throw new ArgumentNullException(nameof(modelDownloader));
        _consentDialogService = consentDialogService ?? throw new ArgumentNullException(nameof(consentDialogService));
        _fileSaveDialogService = fileSaveDialogService ?? throw new ArgumentNullException(nameof(fileSaveDialogService));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        Assistant = assistant ?? throw new ArgumentNullException(nameof(assistant));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _dataMaintenanceService = dataMaintenanceService;

        _deviceEnumerator.DevicesChanged += OnDevicesChanged;
        _audioCapture.SourceStatusChanged += OnSourceStatusChanged;
        Assistant.PropertyChanged += OnAssistantPropertyChanged;

        _selectedSpeechLanguage = AvailableSpeechLanguages.FirstOrDefault(
                l => string.Equals(l.Code, _speechModelOptions.SpeechLanguageCode, StringComparison.OrdinalIgnoreCase))
            ?? AvailableSpeechLanguages[0];

        RefreshDevices();
        RefreshSpeechModelStatus();
        TranscriptItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTranscriptItems));
        ResetWaveformBars();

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

        _pipelineEventsTask = Task.Run(() => ConsumePipelineUiEventsAsync(_backgroundCts.Token));
        _sessionTimerTask = Task.Run(() => RunSessionElapsedClockAsync(_backgroundCts.Token));
    }

    public AiAssistantViewModel Assistant { get; }

    public ObservableCollection<AudioDeviceInfo> MicrophoneDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> SystemDevices { get; } = [];
    public ObservableCollection<TranscriptItemViewModel> TranscriptItems { get; } = [];
    public ObservableCollection<AnswerBlock> AnswerBlocks { get; } = [];
    public ObservableCollection<double> WaveformBars { get; } = [];

    public bool HasTranscriptItems => TranscriptItems.Count > 0;

    public bool IsSessionActive => IsCapturing || IsPaused;
    public bool IsNotCapturing => !IsCapturing;
    public bool IsLightTheme => ActiveThemeMode == AppThemeMode.Light;
    public string ThemeToggleLabel => IsLightTheme ? "Dark" : "Light";
    public bool HasDetectedQuestion => !string.IsNullOrWhiteSpace(DetectedQuestion);
    public bool HasLiveTranscript => !string.IsNullOrWhiteSpace(LiveTranscriptText);
    public bool ShowLiveTranscriptStrip => HasLiveTranscript || IsCapturing;
    public string LiveTranscriptDisplayText => HasLiveTranscript ? LiveTranscriptText : "Listening for speech...";
    public string LiveTranscriptDisplaySource => string.IsNullOrWhiteSpace(LiveTranscriptSourceLabel) ? "Live" : LiveTranscriptSourceLabel;
    public bool HasAnswerContent => !string.IsNullOrWhiteSpace(StreamedAnswer);
    public bool HasActionableError => !string.IsNullOrWhiteSpace(ActionableErrorMessage);
    public string PauseButtonLabel => IsPaused ? "Resume" : "Pause";
    public string ShowHideLabel => IsCardExpanded ? "Hide" : "Show";

    public string HeaderStatusText => IsGeneratingAnswer
        ? "Thinking..."
        : (IsCapturing ? "Listening..." : (HasAnswerContent ? "Answer ready" : StatusMessage));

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
        // Ensure no legacy candidate profile info stays active in settings.
        await _settingsRepository.RemoveSettingAsync("candidate.profile", cancellationToken);
        string? savedSpeechLanguage = await _settingsRepository.GetSettingAsync(SpeechLanguageSettingKey, cancellationToken);
        if (!string.IsNullOrWhiteSpace(savedSpeechLanguage))
        {
            string normalized = SpeechModelOptions.NormalizeLanguageCode(savedSpeechLanguage);
            _speechModelOptions.SpeechLanguageCode = normalized;
            _selectedSpeechLanguage = AvailableSpeechLanguages.FirstOrDefault(
                    l => string.Equals(l.Code, normalized, StringComparison.OrdinalIgnoreCase))
                ?? AvailableSpeechLanguages[0];
            OnPropertyChanged(nameof(SelectedSpeechLanguage));
        }

        await Assistant.LoadSettingsCommand.ExecuteAsync(null);
        await RefreshModelStatusAsync(cancellationToken);
        await _pipeline.StartAsync(cancellationToken);
    }

    public async Task RefreshModelStatusAsync(CancellationToken cancellationToken = default)
    {
        AiProviderSettings settings = await _aiSettingsService.GetSettingsAsync(cancellationToken);
        (ModelStatusBadge, AiStatus) = settings.ActiveProvider switch
        {
            LlmProviderKind.G4f => ($"G4F • {settings.G4fModel}", "AI: G4F Ready"),
            LlmProviderKind.OpenRouter => (
                string.Equals(settings.OpenRouterModel, "liquid/lfm-3-1.7b:free", StringComparison.OrdinalIgnoreCase)
                    ? "OpenRouter • LFM3-1.7B"
                    : $"OpenRouter • {settings.OpenRouterModel}",
                string.Equals(settings.OpenRouterModel, "liquid/lfm-3-1.7b:free", StringComparison.OrdinalIgnoreCase)
                    ? "AI: OpenRouter (LFM3-1.7B)"
                    : $"AI: OpenRouter ({settings.OpenRouterModel})"),
            LlmProviderKind.Groq => ($"Groq • {settings.GroqModel}", "AI: Groq Ready"),
            _ => ($"Ollama • {settings.OllamaModel}", "AI: Ollama (Local)")
        };
        RefreshSpeechModelStatus();
    }

    private void RefreshSpeechModelStatus()
    {
        bool vadReady = _speechModelOptions.IsSileroModelAvailable;
        bool sttReady = _speechModelOptions.IsWhisperModelAvailable;

        if (vadReady && sttReady)
        {
            string modelFileName = System.IO.Path.GetFileName(_speechModelOptions.ResolvedWhisperPath);
            SpeechModelsStatusText = _speechModelOptions.IsActiveModelMultilingual
                ? $"Silero VAD and Multilingual Whisper ({modelFileName}) ready for {SelectedSpeechLanguage.DisplayName}."
                : $"English-only Whisper ({modelFileName}) is active. Click 'Download & Verify Speech Models' below to enable Hindi & Marathi.";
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
    private bool CanClearAnswer() => !string.IsNullOrWhiteSpace(StreamedAnswer) || !string.IsNullOrWhiteSpace(DetectedQuestion) || IsGeneratingAnswer;
    private bool CanSubmitManualQuestion() => !string.IsNullOrWhiteSpace(ManualQuestionInput) || !string.IsNullOrWhiteSpace(DetectedQuestion);
    private bool CanSubmitLiveTranscript() => !string.IsNullOrWhiteSpace(LiveTranscriptText);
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
        _accumulatedElapsed = TimeSpan.Zero;
        SessionElapsedText = "00:00";

        _activeSession = new InterviewSession(
            Guid.NewGuid(),
            IsPracticeMode ? "Practice Session" : "Assisted Interview Session",
            IsPracticeMode ? SessionMode.Practice : SessionMode.LiveAssisted,
            ConsentAcknowledged: true,
            StartedAtUtc: DateTimeOffset.UtcNow,
            EndedAtUtc: null,
            Notes: null);

        await _sessionRepository.SaveSessionAsync(_activeSession, cancellationToken);
        await _pipeline.StartAsync(cancellationToken);
        await StartAudioStreamsAsync(cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanPauseOrResume))]
    private async Task PauseSessionAsync(CancellationToken cancellationToken)
    {
        if (IsCapturing)
        {
            AccumulateElapsedTime();
            await _audioCapture.StopAsync(cancellationToken);
            IsCapturing = false;
            IsPaused = true;
            MicrophoneLevel = 0;
            SystemAudioLevel = 0;
            ResetWaveformBars();
            VadStatus = "VAD: Paused";
            StatusMessage = "Session paused. Audio capture is stopped.";
            return;
        }

        if (IsPaused)
        {
            await _pipeline.StartAsync(cancellationToken);
            await StartAudioStreamsAsync(cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanStopCapture))]
    private async Task StopCaptureAsync(CancellationToken cancellationToken)
    {
        AccumulateElapsedTime();
        await _audioCapture.StopAsync(cancellationToken);
        await _pipeline.StopAsync(waitForDrain: true, cancellationToken);

        if (_activeSession is not null)
        {
            InterviewSession completed = _activeSession with { EndedAtUtc = DateTimeOffset.UtcNow };
            await _sessionRepository.SaveSessionAsync(completed, cancellationToken);
            _activeSession = null;
        }

        _accumulatedElapsed = TimeSpan.Zero;
        SessionElapsedText = "00:00";
        IsCapturing = false;
        IsPaused = false;
        MicrophoneLevel = 0;
        SystemAudioLevel = 0;
        ResetWaveformBars();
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
            _captureSegmentStartedUtc = DateTimeOffset.UtcNow;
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

    [RelayCommand(CanExecute = nameof(CanSubmitManualQuestion))]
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
        IsCardExpanded = true;
        ActionableErrorMessage = null;
        IsGeneratingAnswer = true;
        StreamedAnswer = string.Empty;
        StatusMessage = "Asking AI...";
        await _pipeline.SubmitQuestionAsync(trimmed, SelectedAssistantMode, cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanSubmitLiveTranscript))]
    private async Task SubmitLiveTranscriptAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(LiveTranscriptText))
        {
            return;
        }

        string trimmed = LiveTranscriptText.Trim();
        _committedLivePrefix = string.Empty;
        _lastLiveFinalUtc = DateTimeOffset.MinValue;
        DetectedQuestion = trimmed;
        IsCardExpanded = true;
        ActionableErrorMessage = null;
        IsGeneratingAnswer = true;
        StreamedAnswer = string.Empty;
        StatusMessage = "Asking AI...";
        await _pipeline.SubmitQuestionAsync(trimmed, SelectedAssistantMode, cancellationToken);
    }

    [RelayCommand]
    private async Task UseTranscriptItemAsQuestionAsync(TranscriptItemViewModel? item, CancellationToken cancellationToken)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Text))
        {
            return;
        }

        string trimmed = item.Text.Trim();
        DetectedQuestion = trimmed;
        await _pipeline.SubmitQuestionAsync(trimmed, SelectedAssistantMode, cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanRegenerateOrExplain))]
    private async Task RegenerateAnswerAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(DetectedQuestion))
        {
            await _pipeline.SubmitQuestionAsync(DetectedQuestion, SelectedAssistantMode, cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRegenerateOrExplain))]
    private async Task ExplainTechnicallyAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(DetectedQuestion))
        {
            await _pipeline.SubmitQuestionAsync(DetectedQuestion, AssistantMode.TechnicalExplanation, cancellationToken);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopyAnswer))]
    private void CopyAnswer()
    {
        if (string.IsNullOrWhiteSpace(StreamedAnswer))
        {
            return;
        }

        _clipboardService.SetText(StreamedAnswer);
        ShowCopiedFeedback();
        StatusMessage = "Answer copied to clipboard.";
    }

    [RelayCommand(CanExecute = nameof(CanClearAnswer))]
    private void ClearAnswer()
    {
        _pipeline.CancelActiveAiRequest();
        IsGeneratingAnswer = false;
        DetectedQuestion = string.Empty;
        LiveTranscriptText = string.Empty;
        LiveTranscriptSourceLabel = string.Empty;
        _committedLivePrefix = string.Empty;
        _lastLiveFinalUtc = DateTimeOffset.MinValue;
        StreamedAnswer = string.Empty;
        StatusMessage = "Ready. Ask a question below or click Mic to start.";
    }

    [RelayCommand]
    private void CopyCodeBlock(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        _clipboardService.SetText(code);
        ShowCopiedFeedback();
        StatusMessage = "Code snippet copied to clipboard.";
    }

    private void ShowCopiedFeedback()
    {
        CopiedBannerVisible = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1800), _backgroundCts.Token).ConfigureAwait(false);
            _uiDispatcher.Post(() => CopiedBannerVisible = false);
        }, _backgroundCts.Token);
    }

    [RelayCommand]
    private void ToggleCardVisibility() => IsCardExpanded = !IsCardExpanded;

    [RelayCommand]
    private void ToggleChatInput()
    {
        IsCardExpanded = true;
        IsChatInputVisible = !IsChatInputVisible;
    }

    [RelayCommand]
    private void ToggleTranscriptDrawer()
    {
        IsCardExpanded = true;
        IsTranscriptDrawerOpen = !IsTranscriptDrawerOpen;
    }

    [RelayCommand]
    private void CloseTranscriptDrawer() => IsTranscriptDrawerOpen = false;

    [RelayCommand]
    private void ClearTranscript()
    {
        TranscriptItems.Clear();
        LiveTranscriptText = string.Empty;
        LiveTranscriptSourceLabel = string.Empty;
        _committedLivePrefix = string.Empty;
        _lastLiveFinalUtc = DateTimeOffset.MinValue;
    }

    [RelayCommand]
    private async Task ApplyQuickPromptAsync(string? prompt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return;
        }

        ManualQuestionInput = prompt.Trim();
        await SubmitManualQuestionAsync(cancellationToken);
    }

    [RelayCommand]
    private async Task ClearAllLocalDataAsync(CancellationToken cancellationToken)
    {
        if (_dataMaintenanceService is not null)
        {
            await _dataMaintenanceService.DeleteAllUserDataAsync(cancellationToken);
        }

        TranscriptItems.Clear();
        ClearAnswer();
        await Assistant.LoadSettingsCommand.ExecuteAsync(null);
        await RefreshModelStatusAsync(cancellationToken);
        StatusMessage = "All local database sessions, transcripts, and stored profile data cleared.";
    }

    [RelayCommand]
    private async Task SwitchToAnswerModeAsync(CancellationToken cancellationToken)
    {
        SelectedAssistantMode = AssistantMode.Answer;
        IsCardExpanded = true;
        if (!string.IsNullOrWhiteSpace(ManualQuestionInput))
        {
            await SubmitManualQuestionAsync(cancellationToken);
            return;
        }

        if (!IsGeneratingAnswer && !string.IsNullOrWhiteSpace(DetectedQuestion))
        {
            await _pipeline.SubmitQuestionAsync(DetectedQuestion, AssistantMode.Answer, cancellationToken);
        }
    }

    [RelayCommand]
    private async Task SwitchToAnalyzeModeAsync(CancellationToken cancellationToken)
    {
        SelectedAssistantMode = AssistantMode.Analyze;
        IsCardExpanded = true;
        if (!string.IsNullOrWhiteSpace(ManualQuestionInput))
        {
            await SubmitManualQuestionAsync(cancellationToken);
            return;
        }

        if (!IsGeneratingAnswer && !string.IsNullOrWhiteSpace(DetectedQuestion))
        {
            await _pipeline.SubmitQuestionAsync(DetectedQuestion, AssistantMode.Analyze, cancellationToken);
        }
    }

    [RelayCommand]
    private async Task ToggleMicCaptureAsync(CancellationToken cancellationToken)
    {
        if (!IsCapturing && !IsPaused)
        {
            await StartCaptureAsync(cancellationToken);
            return;
        }

        await PauseSessionAsync(cancellationToken);
    }

    [RelayCommand]
    private void OpenSetupDrawer()
    {
        IsCardExpanded = true;
        IsSetupDrawerOpen = true;
    }

    [RelayCommand]
    private async Task CloseSetupDrawerAsync()
    {
        await _settingsRepository.SetSettingAsync(SpeechLanguageSettingKey, SelectedSpeechLanguage.Code);
        await Assistant.SaveSettingsCommand.ExecuteAsync(null);
        IsSetupDrawerOpen = false;
        ActionableErrorMessage = null;
        await RefreshModelStatusAsync();
    }

    private async Task SaveSpeechLanguageSafeAsync(string code)
    {
        try
        {
            await _settingsRepository.SetSettingAsync(SpeechLanguageSettingKey, code, _backgroundCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ignore during shutdown.
        }
    }

    [RelayCommand]
    private void ToggleLightDarkTheme()
    {
        ActiveThemeMode = ActiveThemeMode == AppThemeMode.Light ? AppThemeMode.Dark : AppThemeMode.Light;
        IsHighContrast = false;
        _themeService.ApplyTheme(ActiveThemeMode);
    }

    [RelayCommand]
    private void ToggleHighContrast()
    {
        IsHighContrast = !IsHighContrast;
        ActiveThemeMode = IsHighContrast ? AppThemeMode.HighContrast : AppThemeMode.Dark;
        _themeService.ApplyTheme(ActiveThemeMode);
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
        long lastUiMeterTick = 0;

        try
        {
            await foreach (AudioFrame frame in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!IsCapturing)
                {
                    continue;
                }

                buffer.Append(frame.Pcm16Bytes.Span);
                _pipeline.EnqueueAudioFrame(frame);

                long now = Stopwatch.GetTimestamp();
                if (lastUiMeterTick != 0 && Stopwatch.GetElapsedTime(lastUiMeterTick, now) < MeterThrottleInterval)
                {
                    continue;
                }

                lastUiMeterTick = now;
                double meterPercent = ScaleRmsToMeterPercent(frame.RmsLevel);
                _uiDispatcher.Post(() =>
                {
                    if (IsCapturing)
                    {
                        updateLevel(meterPercent);
                        markHasAudio();
                        PushWaveformSample(Math.Max(MicrophoneLevel, SystemAudioLevel));
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
    }

    private void ResetWaveformBars()
    {
        if (WaveformBars.Count == WaveformBarCount)
        {
            for (int i = 0; i < WaveformBarCount; i++)
            {
                WaveformBars[i] = WaveformBaselineHeight;
            }

            return;
        }

        WaveformBars.Clear();
        for (int i = 0; i < WaveformBarCount; i++)
        {
            WaveformBars.Add(WaveformBaselineHeight);
        }
    }

    private void PushWaveformSample(double combinedPercent)
    {
        double barHeight = Math.Clamp(WaveformBaselineHeight + (combinedPercent * 0.23), WaveformBaselineHeight, 26.0);
        if (WaveformBars.Count == 0)
        {
            ResetWaveformBars();
        }

        WaveformBars.RemoveAt(0);
        WaveformBars.Add(barHeight);
    }

    private async Task ConsumePipelineUiEventsAsync(CancellationToken cancellationToken)
    {
        StringBuilder streamBuffer = new();
        DateTimeOffset lastTokenFlush = DateTimeOffset.MinValue;

        try
        {
            await foreach (PipelineUiEvent uiEvent in _pipeline.UiEvents.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    switch (uiEvent)
                    {
                        case VadActivityUiEvent vadEvent:
                            _uiDispatcher.Post(() =>
                            {
                                string src = vadEvent.Source == AudioSourceKind.Microphone ? "Mic" : "System";
                                VadStatus = vadEvent.IsSpeechActive
                                    ? $"VAD: Speech ({src})"
                                    : (IsCapturing ? "VAD: Listening" : "VAD: Ready");
                            });
                            break;

                        case TranscriptUiEvent transcriptEvent:
                            _uiDispatcher.Invoke(() =>
                            {
                                UpsertTranscriptItem(transcriptEvent.Update);
                                UpdateLiveTranscriptStrip(transcriptEvent.Update);
                            });
                            if (transcriptEvent.Update.IsFinal
                                && !string.IsNullOrWhiteSpace(transcriptEvent.Update.Text)
                                && _activeSession is not null)
                            {
                                TranscriptSegment dbSegment = new(
                                    transcriptEvent.Update.SegmentId,
                                    _activeSession.Id,
                                    transcriptEvent.Update.Source,
                                    SpeakerAttribution.Uncertain,
                                    transcriptEvent.Update.Text,
                                    (long)transcriptEvent.Update.StartOffset.TotalMilliseconds,
                                    (long)transcriptEvent.Update.EndOffset.TotalMilliseconds,
                                    transcriptEvent.Update.TimestampUtc);

                                await _sessionRepository.AddTranscriptSegmentAsync(dbSegment, cancellationToken).ConfigureAwait(false);
                            }
                            break;

                        case QuestionDetectedUiEvent questionEvent:
                            _uiDispatcher.Invoke(() => DetectedQuestion = questionEvent.QuestionText);
                            break;

                        case RetrievalCompletedUiEvent:
                            break;

                        case AnswerStreamStartedUiEvent startedEvent:
                            streamBuffer.Clear();
                            lastTokenFlush = DateTimeOffset.MinValue;
                            _uiDispatcher.Invoke(() =>
                            {
                                ActionableErrorMessage = null;
                                IsGeneratingAnswer = true;
                                StreamedAnswer = string.Empty;
                                AnswerPanelTitle = startedEvent.Mode switch
                                {
                                    AssistantMode.Analyze => "Question Analysis",
                                    AssistantMode.TechnicalExplanation => "Technical Explanation",
                                    _ => "Suggested Answer"
                                };
                            });
                            break;

                        case AnswerTokenUiEvent tokenEvent:
                            streamBuffer.Append(tokenEvent.Token);
                            DateTimeOffset now = DateTimeOffset.UtcNow;
                            if (now - lastTokenFlush >= StreamThrottleInterval)
                            {
                                lastTokenFlush = now;
                                string snapshot = streamBuffer.ToString();
                                _uiDispatcher.Post(() =>
                                {
                                    if (IsGeneratingAnswer)
                                    {
                                        StreamedAnswer = snapshot;
                                    }
                                });
                            }
                            break;

                        case AnswerCompletedUiEvent completedEvent:
                            streamBuffer.Clear();
                            _uiDispatcher.Invoke(() =>
                            {
                                StreamedAnswer = completedEvent.FullText;
                                IsGeneratingAnswer = false;
                                StatusMessage = "Answer ready.";
                                RegenerateAnswerCommand.NotifyCanExecuteChanged();
                                ExplainTechnicallyCommand.NotifyCanExecuteChanged();
                            });
                            break;

                        case PipelineStageStatusUiEvent statusEvent:
                            _uiDispatcher.Invoke(() =>
                            {
                                if (statusEvent.Stage == "STT")
                                {
                                    TranscriptionStatus = statusEvent.Status;
                                }
                                else if (statusEvent.Stage == "AI")
                                {
                                    AiStatus = statusEvent.Status;
                                    if (string.Equals(statusEvent.Status, "AI: Ready", StringComparison.Ordinal))
                                    {
                                        IsGeneratingAnswer = false;
                                    }
                                }
                            });
                            break;

                        case PipelineErrorUiEvent errorEvent:
                            _uiDispatcher.Invoke(() =>
                            {
                                ActionableErrorMessage = errorEvent.Message;
                                IsGeneratingAnswer = false;
                                if (errorEvent.Stage == "AI")
                                {
                                    AiStatus = "AI: Action needed";
                                }
                            });
                            break;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Never allow a single persistence or UI hiccup to terminate the event loop permanently.
                    LogUiEventHandlingFailed(_logger, ex);
                    _uiDispatcher.Post(() => IsGeneratingAnswer = false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
    }

    private void UpdateLiveTranscriptStrip(TranscriptUpdate update)
    {
        if (string.IsNullOrWhiteSpace(update.Text))
        {
            return;
        }

        string trimmed = update.Text.Trim();
        if (string.Equals(trimmed, "Listening...", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool withinMergeWindow = _lastLiveTranscriptSource == update.Source
            && !string.IsNullOrWhiteSpace(_committedLivePrefix)
            && (now - _lastLiveFinalUtc) <= TimeSpan.FromSeconds(8.0);

        if (!withinMergeWindow)
        {
            _committedLivePrefix = string.Empty;
        }

        string combined = string.IsNullOrWhiteSpace(_committedLivePrefix)
            ? trimmed
            : $"{_committedLivePrefix} {trimmed}";

        if (combined.Length > 1000)
        {
            // Keep the most recent ~850 chars at a word boundary so text never wipes abruptly mid-sentence.
            int trimTarget = combined.Length - 850;
            int spaceIndex = combined.IndexOf(' ', trimTarget);
            combined = spaceIndex > 0 && spaceIndex + 1 < combined.Length
                ? combined[(spaceIndex + 1)..]
                : combined[^850..];
        }

        LiveTranscriptSourceLabel = update.Source switch
        {
            AudioSourceKind.Microphone => "Mic",
            AudioSourceKind.SystemAudio => "System",
            _ => "Audio"
        };
        LiveTranscriptText = combined;
        IsLiveTranscriptFinal = update.IsFinal;
        _lastLiveTranscriptSource = update.Source;

        if (update.IsFinal)
        {
            _committedLivePrefix = combined;
            _lastLiveFinalUtc = now;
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

    private void OnAssistantPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiAssistantViewModel.SelectedProvider)
            or nameof(AiAssistantViewModel.HasSavedG4fKey)
            or nameof(AiAssistantViewModel.HasSavedGroqKey)
            or nameof(AiAssistantViewModel.HasSavedOpenRouterKey)
            or nameof(AiAssistantViewModel.G4fBaseUrl)
            or nameof(AiAssistantViewModel.G4fModel)
            or nameof(AiAssistantViewModel.GroqModel)
            or nameof(AiAssistantViewModel.OpenRouterModel)
            or nameof(AiAssistantViewModel.OllamaModel)
            or nameof(AiAssistantViewModel.AllowCloudInference))
        {
            ActionableErrorMessage = null;
            _ = RefreshModelStatusSafeAsync();
        }
    }

    private async Task RefreshModelStatusSafeAsync()
    {
        try
        {
            await RefreshModelStatusAsync(_backgroundCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ignore during shutdown.
        }
    }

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

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to handle pipeline UI event; continuing event loop.")]
    private static partial void LogUiEventHandlingFailed(ILogger logger, Exception exception);

    public async ValueTask DisposeAsync()
    {
        _deviceEnumerator.DevicesChanged -= OnDevicesChanged;
        _audioCapture.SourceStatusChanged -= OnSourceStatusChanged;
        Assistant.PropertyChanged -= OnAssistantPropertyChanged;

        await _pipeline.DisposeAsync().ConfigureAwait(false);
        await _backgroundCts.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(
            Task.WhenAll(_microphoneReaderTask, _systemReaderTask, _pipelineEventsTask, _sessionTimerTask),
            Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        _backgroundCts.Dispose();
    }

    partial void OnStreamedAnswerChanged(string value)
    {
        IReadOnlyList<AnswerBlock> parsed = FormattedAnswerParser.Parse(value);

        // Update only changed blocks using structural equality to avoid destroying existing RichTextBox controls.
        int sharedCount = Math.Min(AnswerBlocks.Count, parsed.Count);
        for (int i = 0; i < sharedCount; i++)
        {
            if (!AreBlocksEqual(AnswerBlocks[i], parsed[i]))
            {
                AnswerBlocks[i] = parsed[i];
            }
        }

        while (AnswerBlocks.Count > parsed.Count)
        {
            AnswerBlocks.RemoveAt(AnswerBlocks.Count - 1);
        }

        for (int i = sharedCount; i < parsed.Count; i++)
        {
            AnswerBlocks.Add(parsed[i]);
        }
    }

    private static bool AreBlocksEqual(AnswerBlock left, AnswerBlock right)
    {
        if (left.Kind != right.Kind
            || !string.Equals(left.Language, right.Language, StringComparison.Ordinal)
            || !string.Equals(left.Content, right.Content, StringComparison.Ordinal))
        {
            return false;
        }

        if (left.Inlines is null != right.Inlines is null)
        {
            return false;
        }

        if (left.Inlines is not null && right.Inlines is not null && !left.Inlines.SequenceEqual(right.Inlines))
        {
            return false;
        }

        if (left.Rows is null != right.Rows is null)
        {
            return false;
        }

        if (left.Rows is not null && right.Rows is not null)
        {
            if (left.Rows.Count != right.Rows.Count)
            {
                return false;
            }

            for (int r = 0; r < left.Rows.Count; r++)
            {
                if (left.Rows[r].IsHeader != right.Rows[r].IsHeader
                    || !left.Rows[r].Cells.SequenceEqual(right.Rows[r].Cells))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void AccumulateElapsedTime()
    {
        if (_captureSegmentStartedUtc is not null)
        {
            _accumulatedElapsed += DateTimeOffset.UtcNow - _captureSegmentStartedUtc.Value;
            _captureSegmentStartedUtc = null;
        }
    }

    private async Task RunSessionElapsedClockAsync(CancellationToken cancellationToken)
    {
        try
        {
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!IsCapturing || _captureSegmentStartedUtc is null)
                {
                    continue;
                }

                TimeSpan total = _accumulatedElapsed + (DateTimeOffset.UtcNow - _captureSegmentStartedUtc.Value);
                string formatted = total.TotalHours >= 1
                    ? total.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
                    : total.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
                _uiDispatcher.Post(() => SessionElapsedText = formatted);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
    }
}
