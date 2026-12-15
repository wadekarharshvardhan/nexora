using System.Text.RegularExpressions;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Retrieval.Configuration;
using Nexora.Retrieval.Embeddings;

namespace Nexora.Retrieval.Search;

/// <summary>
/// Combines SQLite FTS5 keyword search with cached Ollama vector cosine similarity
/// to return top grounded evidence chunks with calibrated confidence scores.
/// </summary>
public sealed partial class HybridContextRetriever : IContextRetriever
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "could", "did", "do", "does",
        "for", "from", "had", "has", "have", "how", "i", "in", "is", "it", "me", "my", "of",
        "on", "or", "our", "some", "tell", "that", "the", "their", "them", "this", "to", "us",
        "was", "we", "were", "what", "when", "where", "which", "who", "why", "will", "with",
        "would", "you", "your"
    };

    [GeneratedRegex(@"[A-Za-z0-9_+#\.]{2,}")]
    private static partial Regex QueryTermRegex();

    private readonly IDocumentRepository _documentRepository;
    private readonly CachedEmbeddingService _embeddingService;
    private readonly IQuestionClassifier _questionClassifier;
    private readonly RetrievalOptions _options;

    public HybridContextRetriever(
        IDocumentRepository documentRepository,
        CachedEmbeddingService embeddingService,
        IQuestionClassifier questionClassifier,
        RetrievalOptions options)
    {
        _documentRepository = documentRepository ?? throw new ArgumentNullException(nameof(documentRepository));
        _embeddingService = embeddingService ?? throw new ArgumentNullException(nameof(embeddingService));
        _questionClassifier = questionClassifier ?? throw new ArgumentNullException(nameof(questionClassifier));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async Task<RetrievalResult> RetrieveAsync(
        string query,
        int topK = 5,
        CancellationToken cancellationToken = default)
    {
        QuestionClassification classification = _questionClassifier.Classify(query);
        if (string.IsNullOrWhiteSpace(query))
        {
            return new RetrievalResult(string.Empty, classification, [], UsedVectorSearch: false);
        }

        int clampedTopK = Math.Clamp(topK, 1, 10);
        List<string> queryTerms = ExtractMeaningfulTerms(query);

        // 1. SQLite FTS5 keyword search.
        Dictionary<Guid, CandidateScore> candidates = [];
        string ftsQuery = BuildSafeFtsOrQuery(queryTerms);
        if (ftsQuery.Length > 0)
        {
            IReadOnlyList<FtsChunkMatch> ftsMatches = await _documentRepository
                .SearchChunksFtsAsync(ftsQuery, limit: 25, cancellationToken)
                .ConfigureAwait(false);

            foreach (FtsChunkMatch match in ftsMatches)
            {
                double kwScore = ComputeKeywordScore(match.Chunk, queryTerms, match.PositiveBm25Score);
                candidates[match.Chunk.Id] = new CandidateScore(match.Chunk, keywordScore: kwScore, vectorScore: 0.0);
            }
        }

        // 2. Vector cosine similarity search (when Ollama + stored embeddings are available).
        bool usedVectorSearch = false;
        float[]? queryVector = await _embeddingService.GetOrCreateEmbeddingAsync(query, cancellationToken).ConfigureAwait(false);
        if (queryVector is { Length: > 0 })
        {
            IReadOnlyList<EmbeddingRecord> storedEmbeddings = await _documentRepository
                .GetEmbeddingsByModelAsync(_embeddingService.ModelName, cancellationToken)
                .ConfigureAwait(false);

            if (storedEmbeddings.Count > 0)
            {
                usedVectorSearch = true;
                Dictionary<Guid, DocumentChunkRecord> allChunksById = (await _documentRepository
                    .GetAllChunksAsync(cancellationToken)
                    .ConfigureAwait(false))
                    .ToDictionary(c => c.Id);

                foreach (EmbeddingRecord embedding in storedEmbeddings)
                {
                    if (!allChunksById.TryGetValue(embedding.ChunkId, out DocumentChunkRecord? chunk))
                    {
                        continue;
                    }

                    float[] chunkVector = CachedEmbeddingService.BytesToFloats(embedding.VectorBytes.Span);
                    double cosine = CachedEmbeddingService.CosineSimilarity(queryVector, chunkVector);
                    double vectorScore = CalibrateCosineScore(cosine);

                    if (candidates.TryGetValue(chunk.Id, out CandidateScore? existing))
                    {
                        existing.VectorScore = Math.Max(existing.VectorScore, vectorScore);
                    }
                    else
                    {
                        candidates[chunk.Id] = new CandidateScore(chunk, keywordScore: 0.0, vectorScore: vectorScore);
                    }
                }
            }
        }

        // 3. Hybrid combination & calibrated confidence ranking.
        List<RetrievedContextChunk> ranked = [];
        foreach (CandidateScore candidate in candidates.Values)
        {
            double combined = usedVectorSearch
                ? (_options.KeywordWeight * candidate.KeywordScore) + (_options.VectorWeight * candidate.VectorScore)
                : candidate.KeywordScore;

            if (!string.IsNullOrWhiteSpace(candidate.Chunk.ProjectName)
                && query.Contains(candidate.Chunk.ProjectName, StringComparison.OrdinalIgnoreCase))
            {
                combined = Math.Min(1.0, combined + 0.12);
            }

            if (combined <= 0.01)
            {
                continue;
            }

            double confidence = Math.Clamp(combined, 0.0, 1.0);
            ranked.Add(new RetrievedContextChunk(
                candidate.Chunk.Id,
                candidate.Chunk.Content,
                string.IsNullOrWhiteSpace(candidate.Chunk.SourceLabel) ? candidate.Chunk.Section : candidate.Chunk.SourceLabel,
                candidate.Chunk.Section,
                candidate.Chunk.ProjectName,
                candidate.Chunk.DateRange,
                Math.Round(candidate.KeywordScore, 3),
                Math.Round(candidate.VectorScore, 3),
                Math.Round(combined, 3),
                Math.Round(confidence, 3)));
        }

        List<RetrievedContextChunk> topResults =
        [
            .. ranked
                .OrderByDescending(c => c.CombinedScore)
                .ThenByDescending(c => c.KeywordScore)
                .Take(clampedTopK)
        ];

        return new RetrievalResult(query, classification, topResults, usedVectorSearch);
    }

    internal static List<string> ExtractMeaningfulTerms(string query)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> terms = [];

        foreach (Match match in QueryTermRegex().Matches(query))
        {
            string token = match.Value.Trim('.');
            if (token.Length < 2 || StopWords.Contains(token))
            {
                continue;
            }

            if (seen.Add(token))
            {
                terms.Add(token);
            }
        }

        return terms;
    }

    internal static string BuildSafeFtsOrQuery(IReadOnlyList<string> terms)
    {
        if (terms.Count == 0)
        {
            return string.Empty;
        }

        // Quote every token so FTS5 treats C#, .NET, hyphens, or operator words safely as literals.
        return string.Join(" OR ", terms.Select(t => $"\"{t.Replace("\"", string.Empty, StringComparison.Ordinal)}\""));
    }

    private static double ComputeKeywordScore(
        DocumentChunkRecord chunk,
        List<string> queryTerms,
        double positiveBm25Score)
    {
        if (queryTerms.Count == 0)
        {
            return 0.0;
        }

        string haystack = $"{chunk.Section} {chunk.ProjectName} {chunk.SourceLabel} {chunk.Content}";
        int matchedTerms = queryTerms.Count(term => haystack.Contains(term, StringComparison.OrdinalIgnoreCase));
        double coverage = (double)matchedTerms / queryTerms.Count;
        double bm25Strength = 1.0 - Math.Exp(-positiveBm25Score / 2.5);

        return Math.Clamp((0.65 * coverage) + (0.35 * bm25Strength), 0.0, 1.0);
    }

    private static double CalibrateCosineScore(double cosineSimilarity) =>
        Math.Clamp((cosineSimilarity - 0.30) / 0.55, 0.0, 1.0);

    private sealed class CandidateScore
    {
        public CandidateScore(DocumentChunkRecord chunk, double keywordScore, double vectorScore)
        {
            Chunk = chunk;
            KeywordScore = keywordScore;
            VectorScore = vectorScore;
        }

        public DocumentChunkRecord Chunk { get; }
        public double KeywordScore { get; }
        public double VectorScore { get; set; }
    }
}
