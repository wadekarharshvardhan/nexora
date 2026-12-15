using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Persists candidate documents, text chunks, and vector embeddings.
/// </summary>
public interface IDocumentRepository : IRepository
{
    Task SaveDocumentAsync(DocumentRecord document, CancellationToken cancellationToken = default);
    Task<DocumentRecord?> GetDocumentByIdAsync(Guid documentId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentRecord>> GetAllDocumentsAsync(CancellationToken cancellationToken = default);
    Task DeleteDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task SaveChunksAsync(IReadOnlyList<DocumentChunkRecord> chunks, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentChunkRecord>> GetChunksByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task SaveEmbeddingAsync(EmbeddingRecord embedding, CancellationToken cancellationToken = default);
    Task<EmbeddingRecord?> GetEmbeddingByChunkIdAsync(Guid chunkId, string modelName, CancellationToken cancellationToken = default);
}
