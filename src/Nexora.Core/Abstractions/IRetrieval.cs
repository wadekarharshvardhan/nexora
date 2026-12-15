using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Classifies interview questions into categories (rules-based with optional LLM fallback later).
/// </summary>
public interface IQuestionClassifier
{
    QuestionClassification Classify(string question);
}

/// <summary>
/// Generates dense vector embeddings for text using a local model (such as Ollama nomic-embed-text).
/// </summary>
public interface IEmbeddingProvider
{
    string ModelName { get; }

    Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>
/// Splits a candidate's profile and job description into overlapping searchable chunks and updates the local index.
/// </summary>
public interface IContextIndexer
{
    Task<int> IndexProfileAsync(CandidateProfile profile, CancellationToken cancellationToken = default);
}

/// <summary>
/// Retrieves the top grounded evidence chunks for an interview question using hybrid keyword + vector search.
/// </summary>
public interface IContextRetriever
{
    Task<RetrievalResult> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default);
}
