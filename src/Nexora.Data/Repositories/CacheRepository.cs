using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Data.Sqlite;

namespace Nexora.Data.Repositories;

/// <summary>
/// Dapper-backed SQLite repository for local cache entries.
/// </summary>
public sealed class CacheRepository : ICacheRepository
{
    private readonly ISqliteConnectionFactory _connectionFactory;

    public CacheRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    /// <inheritdoc />
    public async Task SetAsync(CacheEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        const string sql = """
            INSERT INTO Cache (CacheKey, PayloadJson, CreatedAtUtc, ExpiresAtUtc)
            VALUES (@CacheKey, @PayloadJson, @CreatedAtUtc, @ExpiresAtUtc)
            ON CONFLICT(CacheKey) DO UPDATE SET
                PayloadJson = excluded.PayloadJson,
                CreatedAtUtc = excluded.CreatedAtUtc,
                ExpiresAtUtc = excluded.ExpiresAtUtc;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new
                {
                    entry.CacheKey,
                    entry.PayloadJson,
                    CreatedAtUtc = entry.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                    ExpiresAtUtc = entry.ExpiresAtUtc?.ToString("O", CultureInfo.InvariantCulture)
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CacheEntry?> GetAsync(string cacheKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);

        const string sql = """
            SELECT CacheKey, PayloadJson, CreatedAtUtc, ExpiresAtUtc
            FROM Cache
            WHERE CacheKey = @CacheKey;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        CacheRow? row = await connection.QuerySingleOrDefaultAsync<CacheRow>(
            new CommandDefinition(sql, new { CacheKey = cacheKey }, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null
            ? null
            : new CacheEntry(
                row.CacheKey,
                row.PayloadJson,
                DateTimeOffset.Parse(row.CreatedAtUtc, CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(row.ExpiresAtUtc) ? null : DateTimeOffset.Parse(row.ExpiresAtUtc, CultureInfo.InvariantCulture));
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string cacheKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);

        const string sql = "DELETE FROM Cache WHERE CacheKey = @CacheKey;";

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(sql, new { CacheKey = cacheKey }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task PurgeExpiredAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default)
    {
        const string sql = """
            DELETE FROM Cache
            WHERE ExpiresAtUtc IS NOT NULL AND ExpiresAtUtc <= @UtcNow;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new { UtcNow = utcNow.ToString("O", CultureInfo.InvariantCulture) },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private sealed class CacheRow
    {
        public string CacheKey { get; init; } = string.Empty;
        public string PayloadJson { get; init; } = string.Empty;
        public string CreatedAtUtc { get; init; } = string.Empty;
        public string? ExpiresAtUtc { get; init; }
    }
}
