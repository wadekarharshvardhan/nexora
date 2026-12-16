using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Data.Migrations;
using Nexora.Data.Repositories;
using Nexora.Data.Sqlite;
using Nexora.Retrieval.Chunking;
using Nexora.Retrieval.Classification;
using Nexora.Retrieval.Configuration;
using Nexora.Retrieval.Embeddings;
using Nexora.Retrieval.Indexing;
using Nexora.Retrieval.Search;
using NSubstitute;

namespace Nexora.Retrieval.Tests;

public sealed class RetrievalTests : IDisposable
{
    private readonly string _tempDir;

    public RetrievalTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NexoraRetrievalTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ProfileChunker_LongSection_ShouldSplitInto200To400TokenChunksWithOverlapAndMetadata()
    {
        RetrievalOptions options = new()
        {
            MinChunkTokens = 200,
            MaxChunkTokens = 320,
            ChunkOverlapTokens = 40
        };
        ProfileChunker chunker = new(options);

        // Build a ~750-word project entry so it must split across multiple overlapping chunks.
        string body = string.Join(' ', Enumerable.Range(1, 700).Select(i => $"token{i}"));
        string projectsText = $"Nexora - Local Interview Assistant (2025 - Present)\n{body}";

        CandidateProfile profile = new(
            "Aarav",
            "Senior .NET Engineer",
            "Contoso",
            null,
            DateTimeOffset.UtcNow,
            new ParsedResume("Aarav", "", "", projectsText, "C#, WPF, SQLite", "", ""));

        IReadOnlyList<DocumentChunkRecord> chunks = chunker.ChunkProfile(
            profile,
            Guid.NewGuid(),
            Guid.NewGuid(),
            DateTimeOffset.UtcNow);

        List<DocumentChunkRecord> projectChunks = [.. chunks.Where(c => c.Section == "Projects")];
        projectChunks.Count.Should().BeGreaterThanOrEqualTo(2);

        // All non-trailing chunks should fall in the 200-400 token window.
        foreach (DocumentChunkRecord chunk in projectChunks.Take(projectChunks.Count - 1))
        {
            chunk.TokenCount.Should().BeInRange(200, 400);
            chunk.ProjectName.Should().Be("Nexora");
            chunk.DateRange.Should().Be("2025 - Present");
            chunk.SourceLabel.Should().Be("Resume • Projects");
        }

        // Verify overlap: end of chunk 0 overlaps with start of chunk 1.
        string[] firstWords = projectChunks[0].Content.Split(' ');
        string lastWordOfFirst = firstWords[^1];
        projectChunks[1].Content.Should().Contain(lastWordOfFirst);
    }

    [Theory]
    [InlineData("Tell me about a time you resolved a conflict on your team.", QuestionCategory.Behavioural)]
    [InlineData("Explain how async/await and thread pools work in .NET.", QuestionCategory.Technical)]
    [InlineData("Walk me through the architecture of the Nexora project you built.", QuestionCategory.ProjectDeepDive)]
    [InlineData("What are your salary expectations and notice period?", QuestionCategory.Hr)]
    [InlineData("Write a function to invert a binary tree and state time complexity.", QuestionCategory.Coding)]
    [InlineData("How would you design a distributed rate limiter for high throughput?", QuestionCategory.SystemDesign)]
    public void QuestionClassifier_ShouldIdentifyAllRequiredCategories(string question, QuestionCategory expected)
    {
        RuleBasedQuestionClassifier classifier = new();

        QuestionClassification result = classifier.Classify(question);

        result.Category.Should().Be(expected);
        result.Confidence.Should().BeGreaterThan(0.5);
        result.MatchedSignals.Should().NotBeEmpty();
    }

    [Fact]
    public async Task CachedEmbeddingService_WhenSameTextEmbeddedTwice_ShouldCallProviderOnlyOnce()
    {
        (_, _, CacheRepository cacheRepo) = await CreateSqliteStoresAsync("embed-cache.db");
        IEmbeddingProvider provider = Substitute.For<IEmbeddingProvider>();
        provider.ModelName.Returns("nomic-embed-text");
        provider.EmbedAsync("Nexora SQLite FTS5 indexing", Arg.Any<CancellationToken>())
            .Returns([0.1f, 0.2f, 0.3f, 0.4f]);

        CachedEmbeddingService service = new(provider, cacheRepo);

        float[]? first = await service.GetOrCreateEmbeddingAsync("Nexora SQLite FTS5 indexing");
        float[]? second = await service.GetOrCreateEmbeddingAsync("Nexora SQLite FTS5 indexing");

        first.Should().Equal(0.1f, 0.2f, 0.3f, 0.4f);
        second.Should().Equal(0.1f, 0.2f, 0.3f, 0.4f);
        await provider.Received(1).EmbedAsync("Nexora SQLite FTS5 indexing", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OllamaEmbeddingProvider_ShouldParseEmbedResponseAndHandleOfflineGracefully()
    {
        StubHttpMessageHandler okHandler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"embeddings\":[[0.25,0.5,0.75]]}", Encoding.UTF8, "application/json")
        });

        using HttpClient okClient = new(okHandler) { BaseAddress = new Uri("http://localhost:11434") };
        using OllamaEmbeddingProvider okProvider = new(
            new RetrievalOptions(),
            NullLogger<OllamaEmbeddingProvider>.Instance,
            okClient);

        float[]? vector = await okProvider.EmbedAsync("test text");
        vector.Should().Equal(0.25f, 0.5f, 0.75f);

        StubHttpMessageHandler offlineHandler = new(_ => throw new HttpRequestException("Connection refused"));
        using HttpClient offlineClient = new(offlineHandler) { BaseAddress = new Uri("http://localhost:11434") };
        using OllamaEmbeddingProvider offlineProvider = new(
            new RetrievalOptions(),
            NullLogger<OllamaEmbeddingProvider>.Instance,
            offlineClient);

        float[]? fallback = await offlineProvider.EmbedAsync("test text");
        fallback.Should().BeNull();
    }

    [Fact]
    public async Task HybridRetriever_ProjectQuestionShouldRankProjectFirstAndUnrelatedQuestionShouldReturnLowConfidence()
    {
        (DocumentRepository docRepo, _, CacheRepository cacheRepo) = await CreateSqliteStoresAsync("hybrid.db");
        RetrievalOptions options = new();
        IEmbeddingProvider semanticProvider = new DeterministicTopicEmbeddingProvider();
        CachedEmbeddingService embeddingService = new(semanticProvider, cacheRepo);

        ContextIndexingService indexer = new(new ProfileChunker(options), docRepo, embeddingService);
        HybridContextRetriever retriever = new(docRepo, embeddingService, new RuleBasedQuestionClassifier(), options);

        CandidateProfile profile = new(
            "Aarav Sharma",
            "Senior .NET Engineer",
            "Contoso",
            "Desktop systems engineer",
            DateTimeOffset.UtcNow,
            new ParsedResume(
                "Aarav Sharma",
                "8 years building Windows desktop applications in C# and WPF.",
                "Contoso - Senior Engineer (2022 - Present)\nLed migration to encrypted SQLite storage.",
                "Nexora - Local Interview Assistant (2025 - Present)\nBuilt dual-stream WASAPI audio capture with NAudio, Silero VAD, and local Whisper transcription.\n\nPulseDB - Telemetry Time-Series Store (2021 - 2023)\nImplemented lock-free ring buffers and segment compaction in .NET.",
                "C#, .NET 10, WPF, SQLite, FTS5, NAudio, ONNX Runtime",
                "B.Tech Computer Science",
                "Azure Developer Associate"),
            new ParsedJobDescription(
                "Senior .NET Desktop Engineer",
                "C#, WPF, SQLite, audio or real-time pipelines",
                "ONNX Runtime and local LLM integration",
                "Build responsive desktop tools with local storage."));

        int indexedCount = await indexer.IndexProfileAsync(profile);
        indexedCount.Should().BeGreaterThanOrEqualTo(6);

        // Specific project question should rank Nexora project chunk first.
        RetrievalResult projectResult = await retriever.RetrieveAsync(
            "Tell me about the Nexora project and its WASAPI audio capture.",
            topK: 5);

        projectResult.Classification.Category.Should().Be(QuestionCategory.ProjectDeepDive);
        projectResult.UsedVectorSearch.Should().BeTrue();
        projectResult.Chunks.Should().NotBeEmpty();
        projectResult.Chunks.Count.Should().BeLessThanOrEqualTo(5);
        projectResult.Chunks[0].ProjectName.Should().Be("Nexora");
        projectResult.Chunks[0].SourceLabel.Should().Be("Resume • Projects");
        projectResult.Chunks[0].Confidence.Should().BeGreaterThan(0.55);

        // Unrelated question should yield low confidence (or no matching chunks).
        RetrievalResult unrelatedResult = await retriever.RetrieveAsync(
            "What is your favorite sourdough bread oven temperature recipe?",
            topK: 5);

        double maxConfidence = unrelatedResult.Chunks.Count == 0
            ? 0.0
            : unrelatedResult.Chunks.Max(c => c.Confidence);

        maxConfidence.Should().BeLessThan(0.30);
    }

    [Fact]
    public async Task KeywordOnlyRetriever_WhenOllamaOffline_ShouldStillReturnProjectChunkFirst()
    {
        (DocumentRepository docRepo, _, CacheRepository cacheRepo) = await CreateSqliteStoresAsync("fts-only.db");
        RetrievalOptions options = new();

        IEmbeddingProvider offlineProvider = Substitute.For<IEmbeddingProvider>();
        offlineProvider.ModelName.Returns("nomic-embed-text");
        offlineProvider.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((float[]?)null);

        CachedEmbeddingService embeddingService = new(offlineProvider, cacheRepo);
        ContextIndexingService indexer = new(new ProfileChunker(options), docRepo, embeddingService);
        HybridContextRetriever retriever = new(docRepo, embeddingService, new RuleBasedQuestionClassifier(), options);

        CandidateProfile profile = new(
            "Maya",
            "Backend Engineer",
            null,
            null,
            DateTimeOffset.UtcNow,
            new ParsedResume(
                "Maya",
                "Distributed systems developer.",
                "",
                "Atlas - Distributed Cache Engine (2023 - 2025)\nBuilt consistent hashing and gossip membership.\n\nLedger - Invoice PDF Exporter (2021 - 2022)\nGenerated PDF invoices.",
                "C#, SQLite, Distributed Systems",
                "",
                ""));

        await indexer.IndexProfileAsync(profile);

        RetrievalResult result = await retriever.RetrieveAsync("Walk me through the Atlas distributed cache project", topK: 4);

        result.UsedVectorSearch.Should().BeFalse();
        result.Chunks.Should().NotBeEmpty();
        result.Chunks[0].ProjectName.Should().Be("Atlas");
        result.Chunks[0].Confidence.Should().BeGreaterThan(0.50);
    }

    [Fact]
    public async Task OllamaEmbeddingProvider_WhenEndpointReturns404_ShouldEnterCooldownAndSkipRepeatedCalls()
    {
        int calls = 0;
        using HttpClient httpClient = new(new StubHttpMessageHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }))
        {
            BaseAddress = new Uri("http://localhost:11434")
        };

        using OllamaEmbeddingProvider provider = new(
            new RetrievalOptions(),
            NullLogger<OllamaEmbeddingProvider>.Instance,
            httpClient);

        (await provider.EmbedAsync("chunk one")).Should().BeNull();
        (await provider.EmbedAsync("chunk two")).Should().BeNull();

        // First call probes /api/embed then /api/embeddings (2 HTTP calls); second call skips via 404 cooldown.
        calls.Should().Be(2);
    }

    private async Task<(DocumentRepository DocRepo, SqliteConnectionFactory Factory, CacheRepository CacheRepo)> CreateSqliteStoresAsync(string dbFileName)
    {
        NexoraDataOptions dataOptions = new()
        {
            DatabasePath = Path.Combine(_tempDir, dbFileName),
            BackupsDirectory = Path.Combine(_tempDir, "backups")
        };

        SqliteConnectionFactory factory = new(dataOptions);
        DatabaseMigrationRunner runner = new(dataOptions, factory, NullLogger<DatabaseMigrationRunner>.Instance);
        await runner.MigrateAsync();

        return (new DocumentRepository(factory), factory, new CacheRepository(factory));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// Maps text topics to orthogonal unit-like vectors so cosine similarity tests run deterministically offline.
    /// </summary>
    private sealed class DeterministicTopicEmbeddingProvider : IEmbeddingProvider
    {
        public string ModelName => "nomic-embed-text";

        public Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default)
        {
            string lower = text.ToLowerInvariant();
            float[] vec =
            [
                ContainsAny(lower, "nexora", "wasapi", "naudio", "whisper", "audio", "speech", "interview") ? 1.0f : 0.05f,
                ContainsAny(lower, "pulsedb", "telemetry", "ring", "compaction") ? 1.0f : 0.05f,
                ContainsAny(lower, "sqlite", "fts5", "encrypted", "storage", "wpf", "desktop", "c#") ? 0.9f : 0.05f,
                ContainsAny(lower, "sourdough", "bread", "oven", "recipe") ? 1.0f : 0.05f
            ];

            return Task.FromResult<float[]?>(vec);
        }

        private static bool ContainsAny(string text, params string[] terms) =>
            terms.Any(t => text.Contains(t, StringComparison.Ordinal));
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
