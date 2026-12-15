namespace Nexora.Core.Models;

/// <summary>
/// Categories used to adapt interview retrieval and answer framing.
/// </summary>
public enum QuestionCategory
{
    General = 0,
    Behavioural = 1,
    Technical = 2,
    ProjectDeepDive = 3,
    Hr = 4,
    Coding = 5,
    SystemDesign = 6
}

/// <summary>
/// Result of classifying an interview question.
/// </summary>
public sealed record QuestionClassification(
    QuestionCategory Category,
    double Confidence,
    IReadOnlyList<string> MatchedSignals);

/// <summary>
/// Raw SQLite FTS5 keyword match before hybrid score calibration.
/// </summary>
public sealed record FtsChunkMatch(
    DocumentChunkRecord Chunk,
    double PositiveBm25Score);

/// <summary>
/// Ranked evidence chunk returned by <see cref="Abstractions.IContextRetriever"/>.
/// </summary>
public sealed record RetrievedContextChunk(
    Guid ChunkId,
    string Content,
    string SourceLabel,
    string Section,
    string? ProjectName,
    string? DateRange,
    double KeywordScore,
    double VectorScore,
    double CombinedScore,
    double Confidence);

/// <summary>
/// Complete retrieval response containing question classification and ranked evidence chunks.
/// </summary>
public sealed record RetrievalResult(
    string Query,
    QuestionClassification Classification,
    IReadOnlyList<RetrievedContextChunk> Chunks,
    bool UsedVectorSearch);
