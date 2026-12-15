namespace Nexora.Documents.Extraction;

/// <summary>
/// Validation and safety limits for local PDF extraction.
/// </summary>
public sealed class DocumentExtractionOptions
{
    public const long DefaultMaxFileSizeBytes = 20L * 1024 * 1024;

    public long MaxFileSizeBytes { get; set; } = DefaultMaxFileSizeBytes;
    public TimeSpan ExtractionTimeout { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>
/// Exception thrown when a PDF fails validation, times out, or requires OCR.
/// </summary>
public sealed class DocumentExtractionException : Exception
{
    public DocumentExtractionException(string message, bool isOcrRequired = false, Exception? innerException = null)
        : base(message, innerException)
    {
        IsOcrRequired = isOcrRequired;
    }

    public bool IsOcrRequired { get; }
}
