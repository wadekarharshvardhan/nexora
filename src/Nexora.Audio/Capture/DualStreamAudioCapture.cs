using System.Threading.Channels;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Audio.Capture;

/// <summary>
/// Coordinates independent microphone and system-audio streams via separate in-process channels.
/// </summary>
public sealed class DualStreamAudioCapture : IAudioCapture
{
    private const int ChannelCapacity = 256;

    private readonly MicrophoneAudioSource _microphoneSource;
    private readonly SystemAudioSource _systemAudioSource;
    private readonly Channel<AudioFrame> _microphoneChannel;
    private readonly Channel<AudioFrame> _systemAudioChannel;
    private bool _disposed;

    public DualStreamAudioCapture(
        MicrophoneAudioSource microphoneSource,
        SystemAudioSource systemAudioSource)
    {
        _microphoneSource = microphoneSource ?? throw new ArgumentNullException(nameof(microphoneSource));
        _systemAudioSource = systemAudioSource ?? throw new ArgumentNullException(nameof(systemAudioSource));

        BoundedChannelOptions options = new(ChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleWriter = false,
            SingleReader = false
        };

        _microphoneChannel = Channel.CreateBounded<AudioFrame>(options);
        _systemAudioChannel = Channel.CreateBounded<AudioFrame>(options);

        _microphoneSource.StatusChanged += OnSourceStatusChanged;
        _systemAudioSource.StatusChanged += OnSourceStatusChanged;
    }

    public bool IsCapturing => _microphoneSource.IsCapturing || _systemAudioSource.IsCapturing;
    public ChannelReader<AudioFrame> MicrophoneFrames => _microphoneChannel.Reader;
    public ChannelReader<AudioFrame> SystemAudioFrames => _systemAudioChannel.Reader;

    public event EventHandler<AudioSourceStatusChangedEventArgs>? SourceStatusChanged;

    /// <inheritdoc />
    public async Task StartAsync(AudioCaptureSelection selection, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(selection);

        if (!selection.CaptureMicrophone && !selection.CaptureSystemAudio)
        {
            throw new InvalidOperationException("At least one audio source must be selected.");
        }

        List<Task> startTasks = [];
        if (selection.CaptureMicrophone)
        {
            startTasks.Add(_microphoneSource.StartAsync(selection.MicrophoneDeviceId, _microphoneChannel.Writer, cancellationToken));
        }

        if (selection.CaptureSystemAudio)
        {
            startTasks.Add(_systemAudioSource.StartAsync(selection.SystemDeviceId, _systemAudioChannel.Writer, cancellationToken));
        }

        try
        {
            await Task.WhenAll(startTasks).ConfigureAwait(false);
        }
        catch
        {
            // Ensure partial captures do not stay open if the other stream fails to start.
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await Task.WhenAll(
            _microphoneSource.StopAsync(cancellationToken),
            _systemAudioSource.StopAsync(cancellationToken)).ConfigureAwait(false);
    }

    private void OnSourceStatusChanged(object? sender, AudioSourceStatusChangedEventArgs e) =>
        SourceStatusChanged?.Invoke(this, e);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _microphoneSource.StatusChanged -= OnSourceStatusChanged;
        _systemAudioSource.StatusChanged -= OnSourceStatusChanged;
        _microphoneChannel.Writer.TryComplete();
        _systemAudioChannel.Writer.TryComplete();
        await _microphoneSource.DisposeAsync().ConfigureAwait(false);
        await _systemAudioSource.DisposeAsync().ConfigureAwait(false);
        _disposed = true;
    }
}
