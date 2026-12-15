using System.Security.Cryptography;
using System.Text;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Retrieval.Chunking;
using Nexora.Retrieval.Embeddings;

namespace Nexora.Retrieval.Indexing;

/// <summary>
/// Indexes candidate profile and job description sections into SQLite chunks, FTS5, and cached embeddings.
/// </summary>
public sealed class ContextIndexingService : IContextIndexer
{
    private static readonly Guid ProfileDocumentId = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid JobDescriptionDocumentId = new("22222222-2222-4222-8222-222222222222");

    private readonly ProfileChunker _chunker;
    private readonly IDocumentRepository _documentRepository;
    private readonly CachedEmbeddingService _embeddingService;

    public ContextIndexingService(
        ProfileChunker chunker,
        IDocumentRepository documentRepository,
        CachedEmbeddingService embeddingService)
    {
        _chunker = chunker ?? throw new ArgumentNullException(nameof(chunker));
        _documentRepository = documentRepository ?? throw new ArgumentNullException(nameof(documentRepository));
        _embeddingService = embeddingService ?? throw new ArgumentNullException(nameof(embeddingService));
    }

    /// <inheritdoc />
    public async Task<int> IndexProfileAsync(CandidateProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        IReadOnlyList<DocumentChunkRecord> chunks = _chunker.ChunkProfile(
            profile,
            ProfileDocumentId,
            JobDescriptionDocumentId,
            now);

        List<DocumentChunkRecord> resumeChunks = [.. chunks.Where(c => c.DocumentId == ProfileDocumentId)];
        List<DocumentChunkRecord> jdChunks = [.. chunks.Where(c => c.DocumentId == JobDescriptionDocumentId)];

        await EnsureDocumentAsync(
            ProfileDocumentId,
            "Candidate Profile & Resume",
            "candidate-profile.json",
            DocumentType.Resume,
            string.Join('\n', resumeChunks.Select(c => c.Content)),
            now,
            cancellationToken).ConfigureAwait(false);

        await EnsureDocumentAsync(
            JobDescriptionDocumentId,
            "Target Job Description",
            "job-description.json",
            DocumentType.JobDescription,
            string.Join('\n', jdChunks.Select(c => c.Content)),
            now,
            cancellationToken).ConfigureAwait(false);

        await _documentRepository.ReplaceChunksForDocumentAsync(ProfileDocumentId, resumeChunks, cancellationToken).ConfigureAwait(false);
        await _documentRepository.ReplaceChunksForDocumentAsync(JobDescriptionDocumentId, jdChunks, cancellationToken).ConfigureAwait(false);

        foreach (DocumentChunkRecord chunk in chunks)
        {
            string textToEmbed = string.IsNullOrWhiteSpace(chunk.SourceLabel)
                ? chunk.Content
                : $"{chunk.SourceLabel}\n{chunk.Content}";

            float[]? vector = await _embeddingService.GetOrCreateEmbeddingAsync(textToEmbed, cancellationToken).ConfigureAwait(false);
            if (vector is null || vector.Length == 0)
            {
                continue;
            }

            EmbeddingRecord embedding = new(
                Guid.NewGuid(),
                chunk.Id,
                _embeddingService.ModelName,
                vector.Length,
                CachedEmbeddingService.FloatsToBytes(vector),
                now);

            await _documentRepository.SaveEmbeddingAsync(embedding, cancellationToken).ConfigureAwait(false);
        }

        return chunks.Count;
    }

    private async Task EnsureDocumentAsync(
        Guid documentId,
        string title,
        string fileName,
        DocumentType documentType,
        string contentText,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        DocumentRecord? existing = await _documentRepository.GetDocumentByIdAsync(documentId, cancellationToken).ConfigureAwait(false);
        string sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contentText)));

        DocumentRecord record = new(
            documentId,
            title,
            fileName,
            documentType,
            contentText,
            sha,
            existing?.CreatedAtUtc ?? now,
            now);

        await _documentRepository.SaveDocumentAsync(record, cancellationToken).ConfigureAwait(false);
    }
}
