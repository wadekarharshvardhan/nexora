namespace Nexora.Core.Models;

/// <summary>
/// Classifies user-provided documents used for grounding interview answers.
/// </summary>
public enum DocumentType
{
    Resume = 0,
    Project = 1,
    JobDescription = 2,
    Other = 3
}

/// <summary>
/// Represents a local document imported by the candidate.
/// </summary>
public sealed record DocumentRecord(
    Guid Id,
    string Title,
    string FileName,
    DocumentType DocumentType,
    string ContentText,
    string Sha256Hash,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Represents a searchable text chunk extracted from a <see cref="DocumentRecord"/> with section metadata.
/// </summary>
public sealed record DocumentChunkRecord(
    Guid Id,
    Guid DocumentId,
    int ChunkIndex,
    string Content,
    int TokenCount,
    DateTimeOffset CreatedAtUtc,
    string Section = "",
    string? ProjectName = null,
    string? DateRange = null,
    string SourceLabel = "");

/// <summary>
/// Represents a dense vector embedding associated with a <see cref="DocumentChunkRecord"/>.
/// </summary>
public sealed record EmbeddingRecord(
    Guid Id,
    Guid ChunkId,
    string ModelName,
    int Dimensions,
    ReadOnlyMemory<byte> VectorBytes,
    DateTimeOffset CreatedAtUtc);
