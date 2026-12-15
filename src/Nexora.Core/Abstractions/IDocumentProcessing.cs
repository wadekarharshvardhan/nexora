using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Extracts text from validated local documents (such as PDFs).
/// </summary>
public interface IDocumentExtractor
{
    Task<ExtractedDocument> ExtractTextAsync(string filePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Parses raw resume text into structured editable sections.
/// </summary>
public interface IResumeParser
{
    ParsedResume Parse(string resumeText);
}

/// <summary>
/// Parses raw job description text into structured editable sections.
/// </summary>
public interface IJobDescriptionParser
{
    ParsedJobDescription Parse(string jobDescriptionText);
}

/// <summary>
/// Imports resume and job-description PDFs with hash-based caching and SQLite persistence.
/// </summary>
public interface IDocumentImportService
{
    Task<ImportedResumeResult> ImportResumeAsync(string filePath, CancellationToken cancellationToken = default);
    Task<ImportedJobDescriptionResult> ImportJobDescriptionAsync(string filePath, CancellationToken cancellationToken = default);
}
