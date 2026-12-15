using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Data.Sqlite;

namespace Nexora.Data.Repositories;

/// <summary>
/// Dapper-backed SQLite repository for local key-value settings and the candidate's profile.
/// </summary>
public sealed class SettingsRepository : ISettingsRepository
{
    private const string CandidateProfileKey = "candidate.profile";
    private readonly ISqliteConnectionFactory _connectionFactory;

    public SettingsRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    /// <inheritdoc />
    public async Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        const string sql = """
            INSERT INTO Settings (Key, Value, UpdatedAtUtc)
            VALUES (@Key, @Value, @UpdatedAtUtc)
            ON CONFLICT(Key) DO UPDATE SET
                Value = excluded.Value,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                sql,
                new
                {
                    Key = key,
                    Value = value,
                    UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        const string sql = "SELECT Value FROM Settings WHERE Key = @Key;";

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QuerySingleOrDefaultAsync<string>(
            new CommandDefinition(sql, new { Key = key }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        const string sql = "DELETE FROM Settings WHERE Key = @Key;";

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(sql, new { Key = key }, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SaveProfileAsync(CandidateProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        string json = JsonSerializer.Serialize(profile);
        await SetSettingAsync(CandidateProfileKey, json, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CandidateProfile?> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        string? json = await GetSettingAsync(CandidateProfileKey, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<CandidateProfile>(json);
    }
}
