using System.Data.Common;
using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Data.Sqlite;

namespace Nexora.Data.Repositories;

/// <summary>
/// Dapper-backed SQLite repository for documents, chunks, and embeddings.
/// </summary>
public sealed class DocumentRepository : IDocumentRepository
{
    private readonly ISqliteConnectionFactory _connectionFactory;

    public DocumentRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    /// <inheritdoc />
    public async Task SaveDocumentAsync(DocumentRecord document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        const string sql = """
            INSERT INTO Documents (Id, Title, FileName, DocumentType, ContentText, Sha256Hash, CreatedAtUtc, UpdatedAtUtc)
            VALUES (@Id, @Title, @FileName, @DocumentType, @ContentText, @Sha256Hash, @CreatedAtUtc, @UpdatedAtUtc)
            ON CONFLICT(Id) DO UPDATE SET
                Title = excluded.Title,
                FileName = excluded.FileName,
                DocumentType = excluded.DocumentType,
                ContentText = excluded.ContentText,
                Sha256Hash = excluded.Sha256Hash,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new
                {
                    Id = document.Id.ToString("D"),
                    document.Title,
                    document.FileName,
                    DocumentType = document.DocumentType.ToString(),
                    document.ContentText,
                    document.Sha256Hash,
                    CreatedAtUtc = document.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                    UpdatedAtUtc = document.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture)
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<DocumentRecord?> GetDocumentByIdAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, Title, FileName, DocumentType, ContentText, Sha256Hash, CreatedAtUtc, UpdatedAtUtc
            FROM Documents
            WHERE Id = @Id;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        DocumentRow? row = await connection.QuerySingleOrDefaultAsync<DocumentRow>(
            new CommandDefinition(sql, new { Id = documentId.ToString("D") }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : MapDocument(row);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DocumentRecord>> GetAllDocumentsAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, Title, FileName, DocumentType, ContentText, Sha256Hash, CreatedAtUtc, UpdatedAtUtc
            FROM Documents
            ORDER BY UpdatedAtUtc DESC;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<DocumentRow> rows = await connection.QueryAsync<DocumentRow>(
            new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(MapDocument)];
    }

    /// <inheritdoc />
    public async Task DeleteDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        const string sql = "DELETE FROM Documents WHERE Id = @Id;";

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(sql, new { Id = documentId.ToString("D") }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SaveChunksAsync(IReadOnlyList<DocumentChunkRecord> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        if (chunks.Count == 0)
        {
            return;
        }

        const string sql = """
            INSERT INTO Chunks
                (Id, DocumentId, ChunkIndex, Content, TokenCount, CreatedAtUtc, Section, ProjectName, DateRange, SourceLabel)
            VALUES
                (@Id, @DocumentId, @ChunkIndex, @Content, @TokenCount, @CreatedAtUtc, @Section, @ProjectName, @DateRange, @SourceLabel)
            ON CONFLICT(Id) DO UPDATE SET
                ChunkIndex = excluded.ChunkIndex,
                Content = excluded.Content,
                TokenCount = excluded.TokenCount,
                Section = excluded.Section,
                ProjectName = excluded.ProjectName,
                DateRange = excluded.DateRange,
                SourceLabel = excluded.SourceLabel;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using DbTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await InsertChunksInTransactionAsync(connection, transaction, sql, chunks, cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ReplaceChunksForDocumentAsync(
        Guid documentId,
        IReadOnlyList<DocumentChunkRecord> chunks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        const string deleteSql = "DELETE FROM Chunks WHERE DocumentId = @DocumentId;";
        const string insertSql = """
            INSERT INTO Chunks
                (Id, DocumentId, ChunkIndex, Content, TokenCount, CreatedAtUtc, Section, ProjectName, DateRange, SourceLabel)
            VALUES
                (@Id, @DocumentId, @ChunkIndex, @Content, @TokenCount, @CreatedAtUtc, @Section, @ProjectName, @DateRange, @SourceLabel);
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using DbTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await connection.ExecuteAsync(
            new CommandDefinition(deleteSql, new { DocumentId = documentId.ToString("D") }, transaction: transaction, cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        if (chunks.Count > 0)
        {
            await InsertChunksInTransactionAsync(connection, transaction, insertSql, chunks, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertChunksInTransactionAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        string sql,
        IReadOnlyList<DocumentChunkRecord> chunks,
        CancellationToken cancellationToken)
    {
        foreach (DocumentChunkRecord chunk in chunks)
        {
            await connection.ExecuteAsync(
                new CommandDefinition(
                    sql,
                    new
                    {
                        Id = chunk.Id.ToString("D"),
                        DocumentId = chunk.DocumentId.ToString("D"),
                        chunk.ChunkIndex,
                        chunk.Content,
                        chunk.TokenCount,
                        CreatedAtUtc = chunk.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                        chunk.Section,
                        chunk.ProjectName,
                        chunk.DateRange,
                        chunk.SourceLabel
                    },
                    transaction: transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DocumentChunkRecord>> GetChunksByDocumentIdAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, DocumentId, ChunkIndex, Content, TokenCount, CreatedAtUtc, Section, ProjectName, DateRange, SourceLabel
            FROM Chunks
            WHERE DocumentId = @DocumentId
            ORDER BY ChunkIndex ASC;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<ChunkRow> rows = await connection.QueryAsync<ChunkRow>(
            new CommandDefinition(sql, new { DocumentId = documentId.ToString("D") }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(MapChunk)];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DocumentChunkRecord>> GetAllChunksAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT Id, DocumentId, ChunkIndex, Content, TokenCount, CreatedAtUtc, Section, ProjectName, DateRange, SourceLabel
            FROM Chunks
            ORDER BY DocumentId, ChunkIndex ASC;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<ChunkRow> rows = await connection.QueryAsync<ChunkRow>(
            new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(MapChunk)];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FtsChunkMatch>> SearchChunksFtsAsync(
        string ftsMatchQuery,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ftsMatchQuery) || limit <= 0)
        {
            return [];
        }

        const string sql = """
            SELECT
                c.Id, c.DocumentId, c.ChunkIndex, c.Content, c.TokenCount, c.CreatedAtUtc,
                c.Section, c.ProjectName, c.DateRange, c.SourceLabel,
                (-bm25(ChunksFts, 0.0, 1.5, 2.5, 1.0, 1.0)) AS PositiveBm25Score
            FROM ChunksFts
            INNER JOIN Chunks c ON c.Id = ChunksFts.ChunkId
            WHERE ChunksFts MATCH @MatchQuery
            ORDER BY bm25(ChunksFts, 0.0, 1.5, 2.5, 1.0, 1.0) ASC
            LIMIT @Limit;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<FtsChunkRow> rows = await connection.QueryAsync<FtsChunkRow>(
            new CommandDefinition(
                sql,
                new { MatchQuery = ftsMatchQuery, Limit = limit },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(row => new FtsChunkMatch(MapChunk(row), Math.Max(0.0, row.PositiveBm25Score)))];
    }

    /// <inheritdoc />
    public async Task SaveEmbeddingAsync(EmbeddingRecord embedding, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(embedding);

        const string sql = """
            INSERT INTO Embeddings (Id, ChunkId, ModelName, Dimensions, VectorBlob, CreatedAtUtc)
            VALUES (@Id, @ChunkId, @ModelName, @Dimensions, @VectorBlob, @CreatedAtUtc)
            ON CONFLICT(ChunkId, ModelName) DO UPDATE SET
                Dimensions = excluded.Dimensions,
                VectorBlob = excluded.VectorBlob,
                CreatedAtUtc = excluded.CreatedAtUtc;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new
                {
                    Id = embedding.Id.ToString("D"),
                    ChunkId = embedding.ChunkId.ToString("D"),
                    embedding.ModelName,
                    embedding.Dimensions,
                    VectorBlob = embedding.VectorBytes.ToArray(),
                    CreatedAtUtc = embedding.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture)
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<EmbeddingRecord?> GetEmbeddingByChunkIdAsync(Guid chunkId, string modelName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);

        const string sql = """
            SELECT Id, ChunkId, ModelName, Dimensions, VectorBlob, CreatedAtUtc
            FROM Embeddings
            WHERE ChunkId = @ChunkId AND ModelName = @ModelName;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        EmbeddingRow? row = await connection.QuerySingleOrDefaultAsync<EmbeddingRow>(
            new CommandDefinition(
                sql,
                new { ChunkId = chunkId.ToString("D"), ModelName = modelName },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : MapEmbedding(row);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EmbeddingRecord>> GetEmbeddingsByModelAsync(string modelName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);

        const string sql = """
            SELECT Id, ChunkId, ModelName, Dimensions, VectorBlob, CreatedAtUtc
            FROM Embeddings
            WHERE ModelName = @ModelName;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<EmbeddingRow> rows = await connection.QueryAsync<EmbeddingRow>(
            new CommandDefinition(sql, new { ModelName = modelName }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. rows.Select(MapEmbedding)];
    }

    private static DocumentRecord MapDocument(DocumentRow row) =>
        new(
            Guid.Parse(row.Id),
            row.Title,
            row.FileName,
            Enum.Parse<DocumentType>(row.DocumentType),
            row.ContentText,
            row.Sha256Hash,
            DateTimeOffset.Parse(row.CreatedAtUtc, CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(row.UpdatedAtUtc, CultureInfo.InvariantCulture));

    private static DocumentChunkRecord MapChunk(ChunkRow row) =>
        new(
            Guid.Parse(row.Id),
            Guid.Parse(row.DocumentId),
            row.ChunkIndex,
            row.Content,
            row.TokenCount,
            DateTimeOffset.Parse(row.CreatedAtUtc, CultureInfo.InvariantCulture),
            row.Section,
            row.ProjectName,
            row.DateRange,
            row.SourceLabel);

    private static EmbeddingRecord MapEmbedding(EmbeddingRow row) =>
        new(
            Guid.Parse(row.Id),
            Guid.Parse(row.ChunkId),
            row.ModelName,
            row.Dimensions,
            new ReadOnlyMemory<byte>(row.VectorBlob),
            DateTimeOffset.Parse(row.CreatedAtUtc, CultureInfo.InvariantCulture));

    private sealed class DocumentRow
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public string DocumentType { get; init; } = string.Empty;
        public string ContentText { get; init; } = string.Empty;
        public string Sha256Hash { get; init; } = string.Empty;
        public string CreatedAtUtc { get; init; } = string.Empty;
        public string UpdatedAtUtc { get; init; } = string.Empty;
    }

    private class ChunkRow
    {
        public string Id { get; init; } = string.Empty;
        public string DocumentId { get; init; } = string.Empty;
        public int ChunkIndex { get; init; }
        public string Content { get; init; } = string.Empty;
        public int TokenCount { get; init; }
        public string CreatedAtUtc { get; init; } = string.Empty;
        public string Section { get; init; } = string.Empty;
        public string? ProjectName { get; init; }
        public string? DateRange { get; init; }
        public string SourceLabel { get; init; } = string.Empty;
    }

    private sealed class FtsChunkRow : ChunkRow
    {
        public double PositiveBm25Score { get; init; }
    }

    private sealed class EmbeddingRow
    {
        public string Id { get; init; } = string.Empty;
        public string ChunkId { get; init; } = string.Empty;
        public string ModelName { get; init; } = string.Empty;
        public int Dimensions { get; init; }
        public byte[] VectorBlob { get; init; } = [];
        public string CreatedAtUtc { get; init; } = string.Empty;
    }
}
