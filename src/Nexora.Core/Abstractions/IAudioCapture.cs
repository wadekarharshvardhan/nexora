using System.Threading.Channels;
using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Coordinates separate microphone and system-audio capture streams without merging them.
/// </summary>
public interface IAudioCapture : IAsyncDisposable
{
    bool IsCapturing { get; }

    /// <summary>
    /// Stream of 16 kHz mono 16-bit PCM frames captured from the microphone.
    /// </summary>
    ChannelReader<AudioFrame> MicrophoneFrames { get; }

    /// <summary>
    /// Stream of 16 kHz mono 16-bit PCM frames captured from system loopback audio.
    /// </summary>
    ChannelReader<AudioFrame> SystemAudioFrames { get; }

    event EventHandler<AudioSourceStatusChangedEventArgs>? SourceStatusChanged;

    Task StartAsync(AudioCaptureSelection selection, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}
