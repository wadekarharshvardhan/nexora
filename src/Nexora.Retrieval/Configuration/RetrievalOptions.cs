namespace Nexora.Retrieval.Configuration;

/// <summary>
/// Configuration for chunking, Ollama embeddings, and hybrid retrieval scoring.
/// </summary>
public sealed class RetrievalOptions
{
    public string OllamaBaseUrl { get; set; } = "http://localhost:11434";
    public string EmbeddingModelName { get; set; } = "nomic-embed-text";
    public TimeSpan EmbeddingTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public int MinChunkTokens { get; set; } = 200;
    public int MaxChunkTokens { get; set; } = 360;
    public int ChunkOverlapTokens { get; set; } = 40;

    public int DefaultTopK { get; set; } = 5;
    public double KeywordWeight { get; set; } = 0.45;
    public double VectorWeight { get; set; } = 0.55;
}
