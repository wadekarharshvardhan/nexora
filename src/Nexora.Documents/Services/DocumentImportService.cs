using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Documents.Extraction;

namespace Nexora.Documents.Services;

/// <summary>
/// Orchestrates PDF validation, SHA-256 hash caching, text extraction, parsing, and SQLite persistence.
/// </summary>
public sealed partial class DocumentImportService : IDocumentImportService
{
    private const string CachePrefix = "doc-parse:v1";

    private readonly IDocumentExtractor _extractor;
    private readonly IResumeParser _resumeParser;
    private readonly IJobDescriptionParser _jobDescriptionParser;
    private readonly IDocumentRepository _documentRepository;
    private readonly ICacheRepository _cacheRepository;
    private readonly DocumentExtractionOptions _options;
    private readonly ILogger<DocumentImportService> _logger;

    public DocumentImportService(
        IDocumentExtractor extractor,
        IResumeParser resumeParser,
        IJobDescriptionParser jobDescriptionParser,
        IDocumentRepository documentRepository,
        ICacheRepository cacheRepository,
        DocumentExtractionOptions options,
        ILogger<DocumentImportService> logger)
    {
        _extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        _resumeParser = resumeParser ?? throw new ArgumentNullException(nameof(resumeParser));
        _jobDescriptionParser = jobDescriptionParser ?? throw new ArgumentNullException(nameof(jobDescriptionParser));
        _documentRepository = documentRepository ?? throw new ArgumentNullException(nameof(documentRepository));
        _cacheRepository = cacheRepository ?? throw new ArgumentNullException(nameof(cacheRepository));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ImportedResumeResult> ImportResumeAsync(string filePath, CancellationToken cancellationToken = default)
    {
        (DocumentRecord doc, ParsedResume parsed, bool fromCache) = await ImportCoreAsync(
            filePath,
            DocumentType.Resume,
            _resumeParser.Parse,
            cancellationToken).ConfigureAwait(false);

        return new ImportedResumeResult(doc, parsed, fromCache);
    }

    /// <inheritdoc />
    public async Task<ImportedJobDescriptionResult> ImportJobDescriptionAsync(string filePath, CancellationToken cancellationToken = default)
    {
        (DocumentRecord doc, ParsedJobDescription parsed, bool fromCache) = await ImportCoreAsync(
            filePath,
            DocumentType.JobDescription,
            _jobDescriptionParser.Parse,
            cancellationToken).ConfigureAwait(false);

        return new ImportedJobDescriptionResult(doc, parsed, fromCache);
    }

    private async Task<(DocumentRecord Document, TParsed Parsed, bool FromCache)> ImportCoreAsync<TParsed>(
        string filePath,
        DocumentType documentType,
        Func<string, TParsed> parseFunc,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        PdfPigDocumentExtractor.ValidatePdfFileMetadata(filePath, _options.MaxFileSizeBytes);
        string sha256 = await PdfPigDocumentExtractor.ComputeSha256Async(filePath, cancellationToken).ConfigureAwait(false);
        string cacheKey = $"{CachePrefix}:{documentType}:{sha256}";

        CacheEntry? cachedEntry = await _cacheRepository.GetAsync(cacheKey, cancellationToken).ConfigureAwait(false);
        if (cachedEntry is not null)
        {
            CachedDocumentPayload<TParsed>? payload = JsonSerializer.Deserialize<CachedDocumentPayload<TParsed>>(cachedEntry.PayloadJson);
            if (payload is not null)
            {
                LogCacheHit(_logger, documentType);
                return (payload.Document, payload.Parsed, FromCache: true);
            }
        }

        ExtractedDocument extracted = await _extractor.ExtractTextAsync(filePath, cancellationToken).ConfigureAwait(false);
        TParsed parsed = parseFunc(extracted.ExtractedText);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        DocumentRecord document = new(
            Guid.NewGuid(),
            Path.GetFileNameWithoutExtension(extracted.FileName),
            extracted.FileName,
            documentType,
            extracted.ExtractedText,
            extracted.Sha256Hash,
            now,
            now);

        await _documentRepository.SaveDocumentAsync(document, cancellationToken).ConfigureAwait(false);

        CachedDocumentPayload<TParsed> cachePayload = new(document, parsed);
        CacheEntry newCacheEntry = new(
            cacheKey,
            JsonSerializer.Serialize(cachePayload),
            now,
            ExpiresAtUtc: null);

        await _cacheRepository.SetAsync(newCacheEntry, cancellationToken).ConfigureAwait(false);
        LogDocumentImported(_logger, documentType, extracted.PageCount);

        return (document, parsed, FromCache: false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded parsed {DocumentType} from SHA-256 hash cache.")]
    private static partial void LogCacheHit(ILogger logger, DocumentType documentType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Imported and cached {DocumentType} ({PageCount} pages).")]
    private static partial void LogDocumentImported(ILogger logger, DocumentType documentType, int pageCount);

    private sealed record CachedDocumentPayload<TParsed>(DocumentRecord Document, TParsed Parsed);
}
