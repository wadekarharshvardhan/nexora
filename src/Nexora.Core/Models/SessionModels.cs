namespace Nexora.Core.Models;

/// <summary>
/// Indicates whether a session is practice-only or live permitted assistance.
/// </summary>
public enum SessionMode
{
    Practice = 0,
    LiveAssisted = 1
}

/// <summary>
/// Keeps microphone and system audio strictly separated so speaker attribution remains honest.
/// </summary>
public enum AudioSourceKind
{
    Unknown = 0,
    Microphone = 1,
    SystemAudio = 2
}

/// <summary>
/// Represents speaker attribution with explicit uncertainty rather than assuming system audio equals interviewer.
/// </summary>
public enum SpeakerAttribution
{
    Uncertain = 0,
    Candidate = 1,
    PossibleInterviewer = 2
}

/// <summary>
/// Represents a mock interview, practice, or live assistance session.
/// </summary>
public sealed record InterviewSession(
    Guid Id,
    string Title,
    SessionMode Mode,
    bool ConsentAcknowledged,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    string? Notes);

/// <summary>
/// Represents a transcribed speech segment tied to a specific audio source.
/// </summary>
public sealed record TranscriptSegment(
    Guid Id,
    Guid SessionId,
    AudioSourceKind AudioSource,
    SpeakerAttribution SpeakerLabel,
    string Text,
    long StartOffsetMs,
    long EndOffsetMs,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// Represents a detected or user-entered interview question within a session.
/// </summary>
public sealed record QuestionRecord(
    Guid Id,
    Guid SessionId,
    string PromptText,
    Guid? SourceSegmentId,
    DateTimeOffset AskedAtUtc);

/// <summary>
/// Represents a grounded answer generated strictly from candidate documents.
/// </summary>
public sealed record AnswerRecord(
    Guid Id,
    Guid QuestionId,
    string ResponseText,
    string ModelName,
    IReadOnlyList<Guid> CitedChunkIds,
    bool HasMissingInformation,
    DateTimeOffset CreatedAtUtc);
