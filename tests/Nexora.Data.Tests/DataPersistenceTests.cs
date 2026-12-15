using Dapper;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Data.DependencyInjection;
using Nexora.Data.Migrations;
using Nexora.Data.Repositories;
using Nexora.Data.Sqlite;

namespace Nexora.Data.Tests;

public sealed class DataPersistenceTests
{
    [Fact]
    public async Task StartupHost_ShouldEnableWalForeignKeysAndCreateAllTables()
    {
        using TemporaryDatabaseScope scope = new();
        using IHost host = BuildTestHost(scope);
        await host.StartAsync();

        ISqliteConnectionFactory factory = host.Services.GetRequiredService<ISqliteConnectionFactory>();
        await using SqliteConnection connection = await factory.OpenConnectionAsync();

        string journalMode = await connection.QuerySingleAsync<string>("PRAGMA journal_mode;");
        long foreignKeys = await connection.QuerySingleAsync<long>("PRAGMA foreign_keys;");
        List<string> tables = [.. await connection.QueryAsync<string>(
            "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;")];

        journalMode.Should().BeEquivalentTo("wal");
        foreignKeys.Should().Be(1);
        tables.Should().Contain([
            "Answers",
            "Cache",
            "Chunks",
            "Documents",
            "Embeddings",
            "Questions",
            "SchemaMigrations",
            "Sessions",
            "Settings",
            "TranscriptSegments"
        ]);

        // Verify foreign key constraints actively reject orphaned chunk inserts.
        IDocumentRepository documents = host.Services.GetRequiredService<IDocumentRepository>();
        DocumentChunkRecord orphanChunk = new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            0,
            "Orphan text",
            2,
            DateTimeOffset.UtcNow);

        Func<Task> act = async () => await documents.SaveChunksAsync([orphanChunk]);
        await act.Should().ThrowAsync<SqliteException>();

        await host.StopAsync();
    }

    [Fact]
    public async Task ProfileAndSession_ShouldSurviveRestartingTestHost()
    {
        using TemporaryDatabaseScope scope = new();

        DateTimeOffset now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
        CandidateProfile expectedProfile = new(
            "Aarav Sharma",
            "Senior .NET Engineer",
            "Contoso",
            "Built local-first desktop services in C#.",
            now);

        Guid sessionId = Guid.NewGuid();
        InterviewSession expectedSession = new(
            sessionId,
            "Backend Mock Interview",
            SessionMode.Practice,
            ConsentAcknowledged: true,
            StartedAtUtc: now,
            EndedAtUtc: now.AddMinutes(25),
            Notes: "Focused on SQLite and async streams.");

        Guid segmentId = Guid.NewGuid();
        TranscriptSegment expectedSegment = new(
            segmentId,
            sessionId,
            AudioSourceKind.SystemAudio,
            SpeakerAttribution.Uncertain,
            "Tell me about a concurrency bug you solved.",
            StartOffsetMs: 1200,
            EndOffsetMs: 4900,
            CreatedAtUtc: now.AddSeconds(5));

        Guid questionId = Guid.NewGuid();
        QuestionRecord expectedQuestion = new(
            questionId,
            sessionId,
            "Tell me about a concurrency bug you solved.",
            segmentId,
            now.AddSeconds(6));

        Guid citedChunkId = Guid.NewGuid();
        AnswerRecord expectedAnswer = new(
            Guid.NewGuid(),
            questionId,
            "On my local indexing service, I replaced shared locks with Channels.",
            "llama3.2",
            [citedChunkId],
            HasMissingInformation: false,
            CreatedAtUtc: now.AddSeconds(8));

        // Host lifecycle 1: save profile and full session data.
        using (IHost firstHost = BuildTestHost(scope))
        {
            await firstHost.StartAsync();

            ISettingsRepository settings = firstHost.Services.GetRequiredService<ISettingsRepository>();
            ISessionRepository sessions = firstHost.Services.GetRequiredService<ISessionRepository>();

            await settings.SaveProfileAsync(expectedProfile);
            await sessions.SaveSessionAsync(expectedSession);
            await sessions.AddTranscriptSegmentAsync(expectedSegment);
            await sessions.AddQuestionAsync(expectedQuestion);
            await sessions.AddAnswerAsync(expectedAnswer);

            await firstHost.StopAsync();
        }

        SqliteConnection.ClearAllPools();

        // Host lifecycle 2: verify all data survived restarting the test host.
        using (IHost secondHost = BuildTestHost(scope))
        {
            await secondHost.StartAsync();

            ISettingsRepository settings = secondHost.Services.GetRequiredService<ISettingsRepository>();
            ISessionRepository sessions = secondHost.Services.GetRequiredService<ISessionRepository>();

            CandidateProfile? loadedProfile = await settings.GetProfileAsync();
            InterviewSession? loadedSession = await sessions.GetSessionByIdAsync(sessionId);
            IReadOnlyList<TranscriptSegment> loadedSegments = await sessions.GetTranscriptSegmentsAsync(sessionId);
            IReadOnlyList<QuestionRecord> loadedQuestions = await sessions.GetQuestionsAsync(sessionId);
            IReadOnlyList<AnswerRecord> loadedAnswers = await sessions.GetAnswersForQuestionAsync(questionId);

            loadedProfile.Should().Be(expectedProfile);
            loadedSession.Should().Be(expectedSession);
            loadedSegments.Should().ContainSingle().Which.Should().Be(expectedSegment);
            loadedQuestions.Should().ContainSingle().Which.Should().Be(expectedQuestion);
            loadedAnswers.Should().ContainSingle();
            loadedAnswers[0].ResponseText.Should().Be(expectedAnswer.ResponseText);
            loadedAnswers[0].CitedChunkIds.Should().Equal(citedChunkId);

            await secondHost.StopAsync();
        }
    }

    [Fact]
    public async Task DocumentsAndCache_ShouldPersistAndRespectCascadeAndExpiry()
    {
        using TemporaryDatabaseScope scope = new();
        using IHost host = BuildTestHost(scope);
        await host.StartAsync();

        IDocumentRepository documents = host.Services.GetRequiredService<IDocumentRepository>();
        ICacheRepository cache = host.Services.GetRequiredService<ICacheRepository>();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid docId = Guid.NewGuid();
        Guid chunkId = Guid.NewGuid();

        DocumentRecord doc = new(docId, "Resume", "resume.pdf", DocumentType.Resume, "C# .NET WPF", "abc123", now, now);
        DocumentChunkRecord chunk = new(chunkId, docId, 0, "C# .NET WPF", 3, now);
        byte[] vectorBytes = [1, 2, 3, 4];
        EmbeddingRecord embedding = new(Guid.NewGuid(), chunkId, "nomic-embed-text", 4, vectorBytes, now);

        await documents.SaveDocumentAsync(doc);
        await documents.SaveChunksAsync([chunk]);
        await documents.SaveEmbeddingAsync(embedding);

        (await documents.GetDocumentByIdAsync(docId)).Should().Be(doc);
        (await documents.GetChunksByDocumentIdAsync(docId)).Should().ContainSingle().Which.Should().Be(chunk);

        EmbeddingRecord? loadedEmbedding = await documents.GetEmbeddingByChunkIdAsync(chunkId, "nomic-embed-text");
        loadedEmbedding.Should().NotBeNull();
        loadedEmbedding!.VectorBytes.ToArray().Should().Equal(vectorBytes);

        // Deleting parent document should cascade delete chunks and embeddings.
        await documents.DeleteDocumentAsync(docId);
        (await documents.GetChunksByDocumentIdAsync(docId)).Should().BeEmpty();
        (await documents.GetEmbeddingByChunkIdAsync(chunkId, "nomic-embed-text")).Should().BeNull();

        await cache.SetAsync(new CacheEntry("expired-key", "{}", now.AddHours(-2), now.AddHours(-1)));
        await cache.SetAsync(new CacheEntry("active-key", "{\"ok\":true}", now, now.AddHours(1)));
        await cache.PurgeExpiredAsync(now);

        (await cache.GetAsync("expired-key")).Should().BeNull();
        (await cache.GetAsync("active-key")).Should().NotBeNull();

        await host.StopAsync();
    }

    [Fact]
    public async Task MigrationRunner_ShouldBackupAndUpgradeOldDatabaseWithoutLosingData()
    {
        using TemporaryDatabaseScope scope = new();
        NexoraDataOptions options = new()
        {
            DatabasePath = scope.DatabasePath,
            BackupsDirectory = scope.BackupsDirectory
        };
        SqliteConnectionFactory connectionFactory = new(options);

        IReadOnlyList<DatabaseMigration> v1Only = [.. EmbeddedMigrationProvider.LoadMigrations().Where(m => m.Version == 1)];
        DatabaseMigrationRunner v1Runner = new(
            options,
            connectionFactory,
            NullLogger<DatabaseMigrationRunner>.Instance,
            v1Only);

        string? initialBackup = await v1Runner.MigrateAsync();
        initialBackup.Should().BeNull();

        // Populate v1 database with profile and session data before upgrading.
        SettingsRepository settingsRepo = new(connectionFactory);
        SessionRepository sessionRepo = new(connectionFactory);

        DateTimeOffset startedAt = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        CandidateProfile profile = new("Maya", "Staff Engineer", null, "Distributed systems", startedAt);
        Guid sessionId = Guid.NewGuid();
        InterviewSession session = new(sessionId, "Legacy Session", SessionMode.Practice, true, startedAt, null, "Keep me");

        await settingsRepo.SaveProfileAsync(profile);
        await sessionRepo.SaveSessionAsync(session);

        // Now upgrade from v1 -> v100 with a new schema migration.
        List<DatabaseMigration> upgradedMigrations =
        [
            .. v1Only,
            new DatabaseMigration(100, "AddSessionSummary", "ALTER TABLE Sessions ADD COLUMN Summary TEXT NULL;")
        ];

        DatabaseMigrationRunner upgradeRunner = new(
            options,
            connectionFactory,
            NullLogger<DatabaseMigrationRunner>.Instance,
            upgradedMigrations);

        string? backupPath = await upgradeRunner.MigrateAsync();

        backupPath.Should().NotBeNullOrWhiteSpace();
        File.Exists(backupPath).Should().BeTrue();

        // Running again when up-to-date should be a no-op with no extra backup.
        string? secondRunBackup = await upgradeRunner.MigrateAsync();
        secondRunBackup.Should().BeNull();

        // Verify v1 data survived and v100 column exists.
        (await settingsRepo.GetProfileAsync()).Should().Be(profile);
        (await sessionRepo.GetSessionByIdAsync(sessionId)).Should().Be(session);

        await using SqliteConnection connection = await connectionFactory.OpenConnectionAsync();
        List<int> appliedVersions = [.. await connection.QueryAsync<int>("SELECT Version FROM SchemaMigrations ORDER BY Version;")];
        appliedVersions.Should().Equal(1, 100);

        List<string> sessionColumns = [.. await connection.QueryAsync<string>("SELECT name FROM pragma_table_info('Sessions');")];
        sessionColumns.Should().Contain("Summary");
    }

    [Fact]
    public async Task DeleteAllUserData_ShouldClearAllTablesAndBackups()
    {
        using TemporaryDatabaseScope scope = new();
        using IHost host = BuildTestHost(scope);
        await host.StartAsync();

        ISettingsRepository settings = host.Services.GetRequiredService<ISettingsRepository>();
        IDocumentRepository documents = host.Services.GetRequiredService<IDocumentRepository>();
        ISessionRepository sessions = host.Services.GetRequiredService<ISessionRepository>();
        ICacheRepository cache = host.Services.GetRequiredService<ICacheRepository>();
        IDataMaintenanceService maintenance = host.Services.GetRequiredService<IDataMaintenanceService>();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid docId = Guid.NewGuid();
        Guid chunkId = Guid.NewGuid();
        Guid sessionId = Guid.NewGuid();
        Guid questionId = Guid.NewGuid();

        await settings.SaveProfileAsync(new CandidateProfile("Test", "Dev", null, null, now));
        await documents.SaveDocumentAsync(new DocumentRecord(docId, "Doc", "doc.txt", DocumentType.Resume, "text", "hash", now, now));
        await documents.SaveChunksAsync([new DocumentChunkRecord(chunkId, docId, 0, "text", 1, now)]);
        await documents.SaveEmbeddingAsync(new EmbeddingRecord(Guid.NewGuid(), chunkId, "model", 2, new byte[] { 1, 2 }, now));
        await sessions.SaveSessionAsync(new InterviewSession(sessionId, "Session", SessionMode.Practice, true, now, null, null));
        await sessions.AddTranscriptSegmentAsync(new TranscriptSegment(Guid.NewGuid(), sessionId, AudioSourceKind.Microphone, SpeakerAttribution.Candidate, "hello", 0, 100, now));
        await sessions.AddQuestionAsync(new QuestionRecord(questionId, sessionId, "Why?", null, now));
        await sessions.AddAnswerAsync(new AnswerRecord(Guid.NewGuid(), questionId, "Because.", "model", [chunkId], false, now));
        await cache.SetAsync(new CacheEntry("key", "{}", now, null));

        Directory.CreateDirectory(scope.BackupsDirectory);
        string dummyBackup = Path.Combine(scope.BackupsDirectory, "old-backup.db");
        await File.WriteAllTextAsync(dummyBackup, "old");

        await maintenance.DeleteAllUserDataAsync();

        (await settings.GetProfileAsync()).Should().BeNull();
        (await documents.GetAllDocumentsAsync()).Should().BeEmpty();
        (await sessions.GetAllSessionsAsync()).Should().BeEmpty();
        (await cache.GetAsync("key")).Should().BeNull();
        File.Exists(dummyBackup).Should().BeFalse();

        await host.StopAsync();
    }

    private static IHost BuildTestHost(TemporaryDatabaseScope scope)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddNexoraData(options =>
        {
            options.DatabasePath = scope.DatabasePath;
            options.BackupsDirectory = scope.BackupsDirectory;
        });

        return builder.Build();
    }
}
