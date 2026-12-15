using Microsoft.Extensions.DependencyInjection;
using Nexora.Core.Abstractions;
using Nexora.Retrieval.Chunking;
using Nexora.Retrieval.Classification;
using Nexora.Retrieval.Configuration;
using Nexora.Retrieval.Embeddings;
using Nexora.Retrieval.Indexing;
using Nexora.Retrieval.Search;

namespace Nexora.Retrieval.DependencyInjection;

/// <summary>
/// Registers chunking, question classification, Ollama embeddings, caching, and hybrid retrieval.
/// </summary>
public static class RetrievalServiceCollectionExtensions
{
    public static IServiceCollection AddNexoraRetrieval(
        this IServiceCollection services,
        Action<RetrievalOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        RetrievalOptions options = new();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<ProfileChunker>();
        services.AddSingleton<IQuestionClassifier, RuleBasedQuestionClassifier>();
        services.AddSingleton<IEmbeddingProvider, OllamaEmbeddingProvider>();
        services.AddSingleton<CachedEmbeddingService>();
        services.AddSingleton<IContextIndexer, ContextIndexingService>();
        services.AddSingleton<IContextRetriever, HybridContextRetriever>();

        return services;
    }
}
