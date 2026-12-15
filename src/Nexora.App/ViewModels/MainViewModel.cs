using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nexora.App.Services;
using Nexora.Audio.Recording;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Coordinates audio device selection, explicit consent-gated capture, live meters, and debug WAV saving.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    internal const string ConsentSettingKey = "audio.consent.acknowledged";

    private readonly IAudioDeviceEnumerator _deviceEnumerator;
    private readonly IAudioCapture _audioCapture;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IConsentDialogService _consentDialogService;
    private readonly IFileSaveDialogService _fileSaveDialogService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ILogger<MainViewModel> _logger;

    private readonly PcmCaptureBuffer _microphoneBuffer = new();
    private readonly PcmCaptureBuffer _systemAudioBuffer = new();
    private readonly CancellationTokenSource _readerCts = new();
    private readonly Task _microphoneReaderTask;
    private readonly Task _systemReaderTask;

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
    [NotifyCanExecuteChangedFor(nameof(StartCaptureCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCaptureCommand))]
    private bool _isCapturing;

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
    private string _statusMessage = "Ready. Click Start Capture to test microphone and system audio.";

    public MainViewModel(
        IAudioDeviceEnumerator deviceEnumerator,
        IAudioCapture audioCapture,
        ISettingsRepository settingsRepository,
        IConsentDialogService consentDialogService,
        IFileSaveDialogService fileSaveDialogService,
        IUiDispatcher uiDispatcher,
        ProfileViewModel profile,
        ContextViewModel context,
        AiAssistantViewModel assistant,
        ILogger<MainViewModel> logger)
    {
        _deviceEnumerator = deviceEnumerator ?? throw new ArgumentNullException(nameof(deviceEnumerator));
        _audioCapture = audioCapture ?? throw new ArgumentNullException(nameof(audioCapture));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _consentDialogService = consentDialogService ?? throw new ArgumentNullException(nameof(consentDialogService));
        _fileSaveDialogService = fileSaveDialogService ?? throw new ArgumentNullException(nameof(fileSaveDialogService));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Assistant = assistant ?? throw new ArgumentNullException(nameof(assistant));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _deviceEnumerator.DevicesChanged += OnDevicesChanged;
        _audioCapture.SourceStatusChanged += OnSourceStatusChanged;

        RefreshDevices();

        _microphoneReaderTask = Task.Run(() => ConsumeFramesAsync(
            _audioCapture.MicrophoneFrames,
            _microphoneBuffer,
            level => MicrophoneLevel = level,
            () => HasMicrophoneAudio = true,
            _readerCts.Token));

        _systemReaderTask = Task.Run(() => ConsumeFramesAsync(
            _audioCapture.SystemAudioFrames,
            _systemAudioBuffer,
            level => SystemAudioLevel = level,
            () => HasSystemAudio = true,
            _readerCts.Token));
    }

    public ProfileViewModel Profile { get; }
    public ContextViewModel Context { get; }
    public AiAssistantViewModel Assistant { get; }
    public ObservableCollection<AudioDeviceInfo> MicrophoneDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> SystemDevices { get; } = [];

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

    private bool CanStartCapture() => !IsCapturing;
    private bool CanStopCapture() => IsCapturing;
    private bool CanSaveMicrophoneWav() => HasMicrophoneAudio;
    private bool CanSaveSystemWav() => HasSystemAudio;

    [RelayCommand(CanExecute = nameof(CanStartCapture))]
    private async Task StartCaptureAsync(CancellationToken cancellationToken)
    {
        if (!CaptureMicrophone && !CaptureSystemAudio)
        {
            StatusMessage = "Enable at least one audio source (Microphone or System Audio).";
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

        AudioCaptureSelection selection = new(
            SelectedMicrophoneDevice?.DeviceId,
            SelectedSystemDevice?.DeviceId,
            CaptureMicrophone,
            CaptureSystemAudio);

        try
        {
            await _audioCapture.StartAsync(selection, cancellationToken);
            IsCapturing = true;
            StatusMessage = IsPracticeMode
                ? "Recording active (Practice mode)."
                : "Recording active (Live assisted mode).";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogStartCaptureFailed(_logger, ex);
            IsCapturing = false;
            StatusMessage = $"Unable to start capture: {ex.Message}";
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to start audio capture.")]
    private static partial void LogStartCaptureFailed(ILogger logger, Exception exception);

    [RelayCommand(CanExecute = nameof(CanStopCapture))]
    private async Task StopCaptureAsync(CancellationToken cancellationToken)
    {
        await _audioCapture.StopAsync(cancellationToken);
        IsCapturing = false;
        MicrophoneLevel = 0;
        SystemAudioLevel = 0;
        StatusMessage = "Capture stopped.";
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
        System.Threading.Channels.ChannelReader<AudioFrame> reader,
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
            // Expected during application shutdown.
        }
    }

    internal static double ScaleRmsToMeterPercent(double rms)
    {
        if (rms <= 0.0001)
        {
            return 0.0;
        }

        // Convert linear RMS to dBFS (-60 dB floor .. 0 dB peak) so normal speech moves the meter smoothly.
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
            }

            if (!string.IsNullOrWhiteSpace(e.Message))
            {
                StatusMessage = $"{e.SourceKind}: {e.Message}";
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        _deviceEnumerator.DevicesChanged -= OnDevicesChanged;
        _audioCapture.SourceStatusChanged -= OnSourceStatusChanged;
        await _readerCts.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(_microphoneReaderTask, _systemReaderTask).ConfigureAwait(false);
        _readerCts.Dispose();
    }
}
