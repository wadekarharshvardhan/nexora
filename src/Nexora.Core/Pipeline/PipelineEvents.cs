using Nexora.Core.Models;

namespace Nexora.Core.Pipeline;

/// <summary>
/// Base type for typed pipeline updates consumed by the UI layer.
/// </summary>
public abstract record PipelineUiEvent;

public sealed record AudioLevelUiEvent(AudioSourceKind Source, double RmsLevel) : PipelineUiEvent;

public sealed record VadActivityUiEvent(
    AudioSourceKind Source,
    bool IsSpeechActive,
    Guid SegmentId,
    TimeSpan Offset,
    DateTimeOffset TimestampUtc) : PipelineUiEvent;

public sealed record TranscriptUiEvent(TranscriptUpdate Update) : PipelineUiEvent;

public sealed record QuestionDetectedUiEvent(string QuestionText, double Confidence) : PipelineUiEvent;

public sealed record RetrievalCompletedUiEvent(RetrievalResult Retrieval) : PipelineUiEvent;

public sealed record AnswerStreamStartedUiEvent(
    string QuestionText,
    AssistantMode Mode,
    QuestionClassification Classification,
    IReadOnlyList<RetrievedContextChunk> EvidenceChunks) : PipelineUiEvent;

public sealed record AnswerTokenUiEvent(string Token) : PipelineUiEvent;

public sealed record AnswerCompletedUiEvent(
    string QuestionText,
    AssistantMode Mode,
    string FullText) : PipelineUiEvent;

public sealed record PipelineStageStatusUiEvent(string Stage, string Status) : PipelineUiEvent;

public sealed record PipelineErrorUiEvent(string Stage, string Message) : PipelineUiEvent;
