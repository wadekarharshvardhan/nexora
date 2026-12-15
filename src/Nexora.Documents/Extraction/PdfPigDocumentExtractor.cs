using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Nexora.Documents.Extraction;

/// <summary>
/// Extracts selectable text from local PDF files using PdfPig with size, format, timeout, and OCR checks.
/// </summary>
public sealed partial class PdfPigDocumentExtractor : IDocumentExtractor
{
    private static readonly byte[] PdfMagicHeader = "%PDF-"u8.ToArray();

    private readonly DocumentExtractionOptions _options;
    private readonly ILogger<PdfPigDocumentExtractor> _logger;

    public PdfPigDocumentExtractor(
        DocumentExtractionOptions options,
        ILogger<PdfPigDocumentExtractor> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ExtractedDocument> ExtractTextAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        ValidatePdfFileMetadata(filePath, _options.MaxFileSizeBytes);
        string sha256 = await ComputeSha256Async(filePath, cancellationToken).ConfigureAwait(false);

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.ExtractionTimeout);
        CancellationToken linkedToken = timeoutCts.Token;

        try
        {
            (string text, int pageCount) = await Task.Run(
                () => ExtractPages(filePath, linkedToken),
                linkedToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(text))
            {
                throw new DocumentExtractionException(
                    "This PDF contains no selectable text and appears to be scanned. OCR is needed before Nexora can import it.",
                    isOcrRequired: true);
            }

            string fileName = Path.GetFileName(filePath);
            if (_logger.IsEnabled(LogLevel.Information))
            {
                LogPdfExtracted(_logger, fileName, pageCount);
            }

            return new ExtractedDocument(fileName, sha256, text, pageCount);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new DocumentExtractionException(
                $"Extracting '{Path.GetFileName(filePath)}' timed out after {_options.ExtractionTimeout.TotalSeconds:0.#} seconds.",
                isOcrRequired: false,
                innerException: ex);
        }
    }

    internal static void ValidatePdfFileMetadata(string filePath, long maxFileSizeBytes)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("The selected PDF file could not be found.", filePath);
        }

        if (!string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            throw new DocumentExtractionException("Only PDF files (.pdf) are supported.");
        }

        FileInfo fileInfo = new(filePath);
        if (fileInfo.Length == 0)
        {
            throw new DocumentExtractionException("The selected PDF file is empty.");
        }

        if (fileInfo.Length > maxFileSizeBytes)
        {
            double maxMb = maxFileSizeBytes / (1024.0 * 1024.0);
            throw new DocumentExtractionException($"PDF files must be {maxMb:0.#} MB or smaller.");
        }

        Span<byte> header = stackalloc byte[PdfMagicHeader.Length];
        using FileStream stream = File.OpenRead(filePath);
        int read = stream.Read(header);
        if (read < PdfMagicHeader.Length || !header.SequenceEqual(PdfMagicHeader))
        {
            throw new DocumentExtractionException("The selected file is not a valid PDF document.");
        }
    }

    internal static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using FileStream stream = File.OpenRead(filePath);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static (string Text, int PageCount) ExtractPages(string filePath, CancellationToken cancellationToken)
    {
        using PdfDocument document = PdfDocument.Open(filePath);
        StringBuilder builder = new();
        int pageCount = document.NumberOfPages;

        foreach (Page page in document.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();

            string pageText = ContentOrderTextExtractor.GetText(page);
            if (!string.IsNullOrWhiteSpace(pageText))
            {
                if (builder.Length > 0)
                {
                    builder.AppendLine();
                }

                builder.AppendLine(pageText.Trim());
            }
        }

        return (builder.ToString().Trim(), pageCount);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Extracted text from PDF '{FileName}' ({PageCount} pages).")]
    private static partial void LogPdfExtracted(ILogger logger, string fileName, int pageCount);
}
