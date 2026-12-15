namespace Nexora.Core.Models;

/// <summary>
/// Structured sections parsed from a candidate's resume without inventing missing fields.
/// </summary>
public sealed record ParsedResume(
    string? CandidateName,
    string Summary,
    string Experience,
    string Projects,
    string Skills,
    string Education,
    string Certifications,
    string UnclassifiedText = "");

/// <summary>
/// Structured sections parsed from a target job description without inventing missing fields.
/// </summary>
public sealed record ParsedJobDescription(
    string Role,
    string RequiredSkills,
    string NiceToHaveSkills,
    string Responsibilities);

/// <summary>
/// Result of extracting raw text from a validated local PDF file.
/// </summary>
public sealed record ExtractedDocument(
    string FileName,
    string Sha256Hash,
    string ExtractedText,
    int PageCount);

/// <summary>
/// Result of importing and parsing a resume PDF, including whether it came from the local hash cache.
/// </summary>
public sealed record ImportedResumeResult(
    DocumentRecord Document,
    ParsedResume Resume,
    bool FromCache);

/// <summary>
/// Result of importing and parsing a job-description PDF, including whether it came from the local hash cache.
/// </summary>
public sealed record ImportedJobDescriptionResult(
    DocumentRecord Document,
    ParsedJobDescription JobDescription,
    bool FromCache);

/// <summary>
/// Stores the candidate's local profile preferences and editable extracted resume/job sections.
/// </summary>
public sealed record CandidateProfile(
    string DisplayName,
    string TargetRole,
    string? TargetCompany,
    string? Summary,
    DateTimeOffset UpdatedAtUtc,
    ParsedResume? Resume = null,
    ParsedJobDescription? JobDescription = null);

/// <summary>
/// Represents a local key-value cache entry.
/// </summary>
public sealed record CacheEntry(
    string CacheKey,
    string PayloadJson,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc);
