using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Transcribes detected speech segments into partial and final text updates.
/// </summary>
public interface ITranscriber : IAsyncDisposable
{
    bool IsModelConfigured { get; }

    /// <summary>
    /// Preloads the underlying speech model so the first spoken utterance has minimal startup latency.
    /// </summary>
    Task WarmUpAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    IAsyncEnumerable<TranscriptUpdate> TranscribeSegmentAsync(
        SpeechSegment segment,
        CancellationToken cancellationToken = default);
}
