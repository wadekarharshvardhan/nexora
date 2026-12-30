using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Nexora.Audio.Devices;
using Nexora.Audio.Processing;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Audio.Capture;

/// <summary>
/// Shared WASAPI capture base built on <see cref="WasapiRecorder"/> supporting microphone and loopback
/// sources, format normalization, sample-rate resets, and graceful unplug recovery.
/// </summary>
public abstract partial class WasapiAudioSourceBase : IAudioSource
{
    private const int SilenceFrameBytes32Ms = 1024; // 512 samples (32 ms) * 2 bytes at 16 kHz mono PCM16
    private static readonly byte[] SilenceFrameBuffer32Ms = new byte[SilenceFrameBytes32Ms];
    // Wait long enough (200 ms) so normal WASAPI jitter never injects zero-sample holes into active speech.
    private static readonly TimeSpan IdleSilenceThreshold = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan IdleSilenceInterval = TimeSpan.FromMilliseconds(32);

    private readonly NAudioDeviceEnumerator _deviceEnumerator;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly Pcm16MonoConverter _converter = new();

    private CancellationTokenSource? _captureCts;
    private Task? _captureLoopTask;
    private volatile bool _isCapturing;
    private bool _disposed;

    protected WasapiAudioSourceBase(NAudioDeviceEnumerator deviceEnumerator, ILogger logger)
    {
        _deviceEnumerator = deviceEnumerator ?? throw new ArgumentNullException(nameof(deviceEnumerator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public abstract AudioSourceKind SourceKind { get; }
    protected abstract DataFlow EndpointFlow { get; }

    /// <summary>
    /// When true, injects silent 32 ms frames while no WASAPI packets arrive so downstream VAD
    /// completes hangover cleanly even when loopback output goes completely silent.
    /// </summary>
    protected virtual bool EmitSilenceWhenIdle => false;

    public bool IsCapturing => _isCapturing;
    public string? ActiveDeviceId { get; private set; }

    public event EventHandler<AudioSourceStatusChangedEventArgs>? StatusChanged;

    protected abstract WasapiRecorder BuildRecorder(MMDevice device);

    /// <inheritdoc />
    public async Task StartAsync(
        string? deviceId,
        ChannelWriter<AudioFrame> targetChannel,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(targetChannel);

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopInternalAsync().ConfigureAwait(false);

            MMDevice initialDevice = _deviceEnumerator.ResolveDevice(EndpointFlow, deviceId);
            string resolvedId = initialDevice.ID;
            initialDevice.Dispose();

            ActiveDeviceId = resolvedId;
            _captureCts = new CancellationTokenSource();
            _isCapturing = true;

            _captureLoopTask = Task.Run(
                () => RunCaptureWithRecoveryAsync(resolvedId, targetChannel, _captureCts.Token),
                _captureCts.Token);
            RaiseStatus(AudioSourceState.Capturing, "Capture started.");
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool wasCapturing = _isCapturing || _captureLoopTask is not null;
            await StopInternalAsync().ConfigureAwait(false);
            if (wasCapturing)
            {
                RaiseStatus(AudioSourceState.Stopped, "Capture stopped.");
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopInternalAsync()
    {
        _isCapturing = false;

        if (_captureCts is not null)
        {
            await _captureCts.CancelAsync().ConfigureAwait(false);
            _captureCts.Dispose();
            _captureCts = null;
        }

        if (_captureLoopTask is not null)
        {
            try
            {
                await _captureLoopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when stopping capture.
            }

            _captureLoopTask = null;
        }
    }

    private async Task RunCaptureWithRecoveryAsync(
        string deviceId,
        ChannelWriter<AudioFrame> targetChannel,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            WasapiRecorder? recorder = null;
            CancellationTokenSource? keepaliveCts = null;
            Task? keepaliveTask = null;

            try
            {
                using MMDevice device = _deviceEnumerator.ResolveDevice(EndpointFlow, deviceId);
                recorder = BuildRecorder(device);
                LogSourceStarted(_logger, SourceKind, device.FriendlyName, recorder.WaveFormat.SampleRate, recorder.WaveFormat.Channels);

                long lastPacketTimestamp = Stopwatch.GetTimestamp();
                if (EmitSilenceWhenIdle)
                {
                    keepaliveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    keepaliveTask = RunIdleSilenceKeepaliveAsync(
                        targetChannel,
                        () => Volatile.Read(ref lastPacketTimestamp),
                        () => Volatile.Write(ref lastPacketTimestamp, Stopwatch.GetTimestamp()),
                        keepaliveCts.Token);
                }

                await foreach (AudioBuffer audioBuffer in recorder.CaptureAsync(cancellationToken).ConfigureAwait(false))
                {
                    Volatile.Write(ref lastPacketTimestamp, Stopwatch.GetTimestamp());

                    if (audioBuffer.Data.IsEmpty)
                    {
                        continue;
                    }

                    byte[] pcm16Bytes = _converter.Convert(audioBuffer.Data.Span, recorder.WaveFormat);
                    if (pcm16Bytes.Length == 0)
                    {
                        continue;
                    }

                    double rmsLevel = AudioLevelCalculator.CalculateNormalizedRms(pcm16Bytes);
                    AudioFrame frame = new(
                        SourceKind,
                        pcm16Bytes,
                        Pcm16MonoConverter.TargetSampleRate,
                        Pcm16MonoConverter.TargetChannels,
                        rmsLevel,
                        DateTimeOffset.UtcNow);

                    targetChannel.TryWrite(frame);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                // If the endpoint is still active, Windows likely changed its sample rate or mix format.
                if (!cancellationToken.IsCancellationRequested && _deviceEnumerator.IsDeviceActive(deviceId))
                {
                    LogSourceReinitialized(_logger, SourceKind, ex.Message);
                    RaiseStatus(AudioSourceState.Reinitialized, "Audio format changed; capture reinitialized.");
                    await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                _isCapturing = false;
                LogSourceDisconnected(_logger, SourceKind, ex.Message);
                RaiseStatus(AudioSourceState.Disconnected, "Audio device disconnected or unavailable.");
                break;
            }
            finally
            {
                if (keepaliveCts is not null)
                {
                    await keepaliveCts.CancelAsync().ConfigureAwait(false);
                    if (keepaliveTask is not null)
                    {
                        try
                        {
                            await keepaliveTask.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            // Expected when closing capture or restarting stream.
                        }
                    }

                    keepaliveCts.Dispose();
                }

                if (recorder is not null)
                {
                    await recorder.DisposeAsync().ConfigureAwait(false);
                }
            }

            if (!cancellationToken.IsCancellationRequested && _deviceEnumerator.IsDeviceActive(deviceId))
            {
                // Stream ended cleanly after a format reset; re-open with the updated format.
                LogSourceReinitialized(_logger, SourceKind, "Capture stream ended unexpectedly");
                RaiseStatus(AudioSourceState.Reinitialized, "Audio stream reset; capture reinitialized.");
                continue;
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                _isCapturing = false;
                LogSourceDisconnected(_logger, SourceKind, "Device became inactive");
                RaiseStatus(AudioSourceState.Disconnected, "Audio device disconnected or unavailable.");
            }

            break;
        }
    }

    private async Task RunIdleSilenceKeepaliveAsync(
        ChannelWriter<AudioFrame> targetChannel,
        Func<long> readLastPacketTimestamp,
        Action touchPacketTimestamp,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(IdleSilenceInterval, cancellationToken).ConfigureAwait(false);

            if (!_isCapturing)
            {
                continue;
            }

            if (Stopwatch.GetElapsedTime(readLastPacketTimestamp()) < IdleSilenceThreshold)
            {
                continue;
            }

            touchPacketTimestamp();
            targetChannel.TryWrite(new AudioFrame(
                SourceKind,
                SilenceFrameBuffer32Ms,
                Pcm16MonoConverter.TargetSampleRate,
                Pcm16MonoConverter.TargetChannels,
                0.0,
                DateTimeOffset.UtcNow));
        }
    }

    private void RaiseStatus(AudioSourceState state, string? message) =>
        StatusChanged?.Invoke(this, new AudioSourceStatusChangedEventArgs(SourceKind, state, message));

    [LoggerMessage(Level = LogLevel.Information, Message = "{SourceKind} capture started on '{DeviceName}' ({SampleRate} Hz, {Channels} ch).")]
    private static partial void LogSourceStarted(ILogger logger, AudioSourceKind sourceKind, string deviceName, int sampleRate, int channels);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{SourceKind} capture reinitialized after interruption: {Reason}")]
    private static partial void LogSourceReinitialized(ILogger logger, AudioSourceKind sourceKind, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{SourceKind} capture disconnected: {Reason}")]
    private static partial void LogSourceDisconnected(ILogger logger, AudioSourceKind sourceKind, string reason);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        _lifecycleGate.Dispose();
        GC.SuppressFinalize(this);
    }
}
