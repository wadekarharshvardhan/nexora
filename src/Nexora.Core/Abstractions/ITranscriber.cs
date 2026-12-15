using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Transcribes detected speech segments into partial and final text updates.
/// </summary>
public interface ITranscriber : IAsyncDisposable
{
    bool IsModelConfigured { get; }

    IAsyncEnumerable<TranscriptUpdate> TranscribeSegmentAsync(
        SpeechSegment segment,
        CancellationToken cancellationToken = default);
}
