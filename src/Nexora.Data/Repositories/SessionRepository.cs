using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Data.Sqlite;

namespace Nexora.Data.Repositories;

/// <summary>
/// Dapper-backed SQLite repository for interview sessions, transcript segments, questions, and answers.
/// </summary>
public sealed class SessionRepository : ISessionRepository
{
    private readonly ISqliteConnectionFactory _connectionFactory;

    public SessionRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    /// <inheritdoc />
    public async Task SaveSessionAsync(InterviewSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        const string sql = """
            INSERT INTO Sessions (Id, Title, Mode, ConsentAcknowledged, StartedAtUtc, EndedAtUtc, Notes)
            VALUES (@Id, @Title, @Mode, @ConsentAcknowledged, @StartedAtUtc, @EndedAtUtc, @Notes)
            ON CONFLICT(Id) DO UPDATE SET
                Title = excluded.Title,
                Mode = excluded.Mode,
                ConsentAcknowledged = excluded.ConsentAcknowledged,
                EndedAtUtc = excluded.EndedAtUtc,
                Notes = excluded.Notes;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new
                {
                    Id = session.Id.ToString("D"),
                    session.Title,
                    Mode = session.Mode.ToString(),
                    ConsentAcknowledged = session.ConsentAcknowledged ? 1 : 0,
                    StartedAtUtc = session.StartedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                    EndedAtUtc = session.EndedAtUtc?.ToString("O", CultureInfo.InvariantCulture),
                    session.Notes
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<InterviewSession?> GetSessionByIdAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, Title, Mode, ConsentAcknowledged, StartedAtUtc, EndedAtUtc, Notes
            FROM Sessions
            WHERE Id = @Id;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        SessionRow? row = await connection.QuerySingleOrDefaultAsync<SessionRow>(
            new CommandDefinition(sql, new { Id = sessionId.ToString("D") }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : MapSession(row);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<InterviewSession>> GetAllSessionsAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, Title, Mode, ConsentAcknowledged, StartedAtUtc, EndedAtUtc, Notes
            FROM Sessions
            ORDER BY StartedAtUtc DESC;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<SessionRow> rows = await connection.QueryAsync<SessionRow>(
            new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(MapSession)];
    }

    /// <inheritdoc />
    public async Task DeleteSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = "DELETE FROM Sessions WHERE Id = @Id;";

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(sql, new { Id = sessionId.ToString("D") }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task AddTranscriptSegmentAsync(TranscriptSegment segment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);

        const string sql = """
            INSERT INTO TranscriptSegments
                (Id, SessionId, AudioSource, SpeakerLabel, Text, StartOffsetMs, EndOffsetMs, CreatedAtUtc)
            VALUES
                (@Id, @SessionId, @AudioSource, @SpeakerLabel, @Text, @StartOffsetMs, @EndOffsetMs, @CreatedAtUtc);
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new
                {
                    Id = segment.Id.ToString("D"),
                    SessionId = segment.SessionId.ToString("D"),
                    AudioSource = segment.AudioSource.ToString(),
                    SpeakerLabel = segment.SpeakerLabel.ToString(),
                    segment.Text,
                    segment.StartOffsetMs,
                    segment.EndOffsetMs,
                    CreatedAtUtc = segment.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture)
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TranscriptSegment>> GetTranscriptSegmentsAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, SessionId, AudioSource, SpeakerLabel, Text, StartOffsetMs, EndOffsetMs, CreatedAtUtc
            FROM TranscriptSegments
            WHERE SessionId = @SessionId
            ORDER BY StartOffsetMs ASC, CreatedAtUtc ASC;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<TranscriptSegmentRow> rows = await connection.QueryAsync<TranscriptSegmentRow>(
            new CommandDefinition(sql, new { SessionId = sessionId.ToString("D") }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(MapTranscriptSegment)];
    }

    /// <inheritdoc />
    public async Task AddQuestionAsync(QuestionRecord question, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);

        const string sql = """
            INSERT INTO Questions (Id, SessionId, PromptText, SourceSegmentId, AskedAtUtc)
            VALUES (@Id, @SessionId, @PromptText, @SourceSegmentId, @AskedAtUtc);
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new
                {
                    Id = question.Id.ToString("D"),
                    SessionId = question.SessionId.ToString("D"),
                    question.PromptText,
                    SourceSegmentId = question.SourceSegmentId?.ToString("D"),
                    AskedAtUtc = question.AskedAtUtc.ToString("O", CultureInfo.InvariantCulture)
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<QuestionRecord>> GetQuestionsAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, SessionId, PromptText, SourceSegmentId, AskedAtUtc
            FROM Questions
            WHERE SessionId = @SessionId
            ORDER BY AskedAtUtc ASC;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<QuestionRow> rows = await connection.QueryAsync<QuestionRow>(
            new CommandDefinition(sql, new { SessionId = sessionId.ToString("D") }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(MapQuestion)];
    }

    /// <inheritdoc />
    public async Task AddAnswerAsync(AnswerRecord answer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(answer);

        const string sql = """
            INSERT INTO Answers
                (Id, QuestionId, ResponseText, ModelName, CitedChunkIdsJson, HasMissingInformation, CreatedAtUtc)
            VALUES
                (@Id, @QuestionId, @ResponseText, @ModelName, @CitedChunkIdsJson, @HasMissingInformation, @CreatedAtUtc);
            """;

        string citedJson = JsonSerializer.Serialize(answer.CitedChunkIds);

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new
                {
                    Id = answer.Id.ToString("D"),
                    QuestionId = answer.QuestionId.ToString("D"),
                    answer.ResponseText,
                    answer.ModelName,
                    CitedChunkIdsJson = citedJson,
                    HasMissingInformation = answer.HasMissingInformation ? 1 : 0,
                    CreatedAtUtc = answer.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture)
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AnswerRecord>> GetAnswersForQuestionAsync(Guid questionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, QuestionId, ResponseText, ModelName, CitedChunkIdsJson, HasMissingInformation, CreatedAtUtc
            FROM Answers
            WHERE QuestionId = @QuestionId
            ORDER BY CreatedAtUtc ASC;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<AnswerRow> rows = await connection.QueryAsync<AnswerRow>(
            new CommandDefinition(sql, new { QuestionId = questionId.ToString("D") }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(MapAnswer)];
    }

    private static InterviewSession MapSession(SessionRow row) =>
        new(
            Guid.Parse(row.Id),
            row.Title,
            Enum.Parse<SessionMode>(row.Mode),
            row.ConsentAcknowledged != 0,
            DateTimeOffset.Parse(row.StartedAtUtc, CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(row.EndedAtUtc) ? null : DateTimeOffset.Parse(row.EndedAtUtc, CultureInfo.InvariantCulture),
            row.Notes);

    private static TranscriptSegment MapTranscriptSegment(TranscriptSegmentRow row) =>
        new(
            Guid.Parse(row.Id),
            Guid.Parse(row.SessionId),
            Enum.Parse<AudioSourceKind>(row.AudioSource),
            Enum.Parse<SpeakerAttribution>(row.SpeakerLabel),
            row.Text,
            row.StartOffsetMs,
            row.EndOffsetMs,
            DateTimeOffset.Parse(row.CreatedAtUtc, CultureInfo.InvariantCulture));

    private static QuestionRecord MapQuestion(QuestionRow row) =>
        new(
            Guid.Parse(row.Id),
            Guid.Parse(row.SessionId),
            row.PromptText,
            string.IsNullOrWhiteSpace(row.SourceSegmentId) ? null : Guid.Parse(row.SourceSegmentId),
            DateTimeOffset.Parse(row.AskedAtUtc, CultureInfo.InvariantCulture));

    private static AnswerRecord MapAnswer(AnswerRow row)
    {
        Guid[] citedChunks = JsonSerializer.Deserialize<Guid[]>(row.CitedChunkIdsJson) ?? [];
        return new AnswerRecord(
            Guid.Parse(row.Id),
            Guid.Parse(row.QuestionId),
            row.ResponseText,
            row.ModelName,
            citedChunks,
            row.HasMissingInformation != 0,
            DateTimeOffset.Parse(row.CreatedAtUtc, CultureInfo.InvariantCulture));
    }

    private sealed class SessionRow
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Mode { get; init; } = string.Empty;
        public long ConsentAcknowledged { get; init; }
        public string StartedAtUtc { get; init; } = string.Empty;
        public string? EndedAtUtc { get; init; }
        public string? Notes { get; init; }
    }

    private sealed class TranscriptSegmentRow
    {
        public string Id { get; init; } = string.Empty;
        public string SessionId { get; init; } = string.Empty;
        public string AudioSource { get; init; } = string.Empty;
        public string SpeakerLabel { get; init; } = string.Empty;
        public string Text { get; init; } = string.Empty;
        public long StartOffsetMs { get; init; }
        public long EndOffsetMs { get; init; }
        public string CreatedAtUtc { get; init; } = string.Empty;
    }

    private sealed class QuestionRow
    {
        public string Id { get; init; } = string.Empty;
        public string SessionId { get; init; } = string.Empty;
        public string PromptText { get; init; } = string.Empty;
        public string? SourceSegmentId { get; init; }
        public string AskedAtUtc { get; init; } = string.Empty;
    }

    private sealed class AnswerRow
    {
        public string Id { get; init; } = string.Empty;
        public string QuestionId { get; init; } = string.Empty;
        public string ResponseText { get; init; } = string.Empty;
        public string ModelName { get; init; } = string.Empty;
        public string CitedChunkIdsJson { get; init; } = "[]";
        public long HasMissingInformation { get; init; }
        public string CreatedAtUtc { get; init; } = string.Empty;
    }
}
