using System.Threading.Channels;
using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Captures audio from a single physical or loopback source and emits 16 kHz mono 16-bit PCM frames.
/// </summary>
public interface IAudioSource : IAsyncDisposable
{
    AudioSourceKind SourceKind { get; }
    bool IsCapturing { get; }
    string? ActiveDeviceId { get; }

    event EventHandler<AudioSourceStatusChangedEventArgs>? StatusChanged;

    Task StartAsync(
        string? deviceId,
        ChannelWriter<AudioFrame> targetChannel,
        CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}
