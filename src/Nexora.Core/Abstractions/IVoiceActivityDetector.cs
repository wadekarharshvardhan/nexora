using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Processes 32 ms 16 kHz mono 16-bit PCM frames and emits speech-start and speech-end events
/// using pre-roll and hangover buffering.
/// </summary>
public interface IVoiceActivityDetector : IDisposable
{
    event EventHandler<SpeechStartedEventArgs>? SpeechStarted;
    event EventHandler<SpeechEndedEventArgs>? SpeechEnded;
    event EventHandler<SpeechEndedEventArgs>? SpeechSnapshotReady;

    /// <summary>
    /// Feeds 16 kHz mono 16-bit PCM audio bytes for a specific <paramref name="source"/>.
    /// </summary>
    void ProcessAudio(AudioSourceKind source, ReadOnlySpan<byte> pcm16Bytes, DateTimeOffset timestampUtc);

    /// <summary>
    /// Finalizes any currently open speech segment (for example, at end-of-stream or stop).
    /// </summary>
    void Flush();

    /// <summary>
    /// Resets internal model and buffer state.
    /// </summary>
    void Reset();
}
