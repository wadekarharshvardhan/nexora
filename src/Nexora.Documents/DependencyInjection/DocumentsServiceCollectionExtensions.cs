using Microsoft.Extensions.DependencyInjection;
using Nexora.Core.Abstractions;
using Nexora.Documents.Extraction;
using Nexora.Documents.Parsing;
using Nexora.Documents.Services;

namespace Nexora.Documents.DependencyInjection;

/// <summary>
/// Registers PDF extraction, rule-based parsing, and hash-cached document import services.
/// </summary>
public static class DocumentsServiceCollectionExtensions
{
    public static IServiceCollection AddNexoraDocuments(
        this IServiceCollection services,
        Action<DocumentExtractionOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        DocumentExtractionOptions options = new();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<IDocumentExtractor, PdfPigDocumentExtractor>();
        services.AddSingleton<IResumeParser, RuleBasedResumeParser>();
        services.AddSingleton<IJobDescriptionParser, RuleBasedJobDescriptionParser>();
        services.AddSingleton<IDocumentImportService, DocumentImportService>();

        return services;
    }
}
