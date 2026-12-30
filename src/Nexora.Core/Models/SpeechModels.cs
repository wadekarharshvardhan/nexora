namespace Nexora.Core.Models;

/// <summary>
/// Hook for future speaker diarization metadata with an explicit confidence score.
/// Never auto-assigns an "Interviewer" label from audio source alone.
/// </summary>
public sealed record SpeakerDiarizationHint(
    string? SpeakerCluster,
    double? Confidence);

/// <summary>
/// Represents a continuous speech chunk detected by voice activity detection,
/// including pre-roll audio before speech onset.
/// </summary>
public sealed record SpeechSegment(
    Guid SegmentId,
    AudioSourceKind Source,
    ReadOnlyMemory<byte> Pcm16Bytes,
    TimeSpan StartOffset,
    TimeSpan EndOffset,
    DateTimeOffset StartedAtUtc,
    bool IsPartialSnapshot = false);

/// <summary>
/// Event arguments emitted when speech onset is detected on a stream.
/// </summary>
public sealed class SpeechStartedEventArgs : EventArgs
{
    public SpeechStartedEventArgs(
        Guid segmentId,
        AudioSourceKind source,
        TimeSpan startOffset,
        DateTimeOffset timestampUtc)
    {
        SegmentId = segmentId;
        Source = source;
        StartOffset = startOffset;
        TimestampUtc = timestampUtc;
    }

    public Guid SegmentId { get; }
    public AudioSourceKind Source { get; }
    public TimeSpan StartOffset { get; }
    public DateTimeOffset TimestampUtc { get; }
}

/// <summary>
/// Event arguments emitted when a speech segment finishes after the hangover period.
/// </summary>
public sealed class SpeechEndedEventArgs : EventArgs
{
    public SpeechEndedEventArgs(SpeechSegment segment)
    {
        Segment = segment ?? throw new ArgumentNullException(nameof(segment));
    }

    public SpeechSegment Segment { get; }
}

/// <summary>
/// Represents either an in-progress partial transcript or a finalized replacement transcript.
/// </summary>
public sealed record TranscriptUpdate(
    Guid SegmentId,
    AudioSourceKind Source,
    string Text,
    bool IsFinal,
    TimeSpan StartOffset,
    TimeSpan EndOffset,
    DateTimeOffset TimestampUtc,
    SpeakerDiarizationHint Diarization);

/// <summary>
/// Reports progress while downloading local speech models.
/// </summary>
public sealed record ModelDownloadProgress(
    string ModelName,
    long BytesDownloaded,
    long? TotalBytes,
    double? PercentComplete);
