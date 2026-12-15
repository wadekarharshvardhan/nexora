using Microsoft.Data.Sqlite;

namespace Nexora.Data.Sqlite;

/// <summary>
/// Opens SQLite connections configured with WAL journaling and enforced foreign keys.
/// </summary>
public interface ISqliteConnectionFactory
{
    Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="ISqliteConnectionFactory"/> using <see cref="NexoraDataOptions"/>.
/// </summary>
public sealed class SqliteConnectionFactory : ISqliteConnectionFactory
{
    private readonly NexoraDataOptions _options;

    public SqliteConnectionFactory(NexoraDataOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        string? directory = Path.GetDirectoryName(_options.DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = _options.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = true
        };

        SqliteConnection connection = new(builder.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            // Enable WAL mode and foreign key constraints on every opened connection.
            // WHY: WAL allows concurrent reads while writing, and foreign keys protect relational integrity.
            await using SqliteCommand pragmaCommand = connection.CreateCommand();
            pragmaCommand.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA foreign_keys = ON;
                PRAGMA busy_timeout = 5000;
                """;
            await pragmaCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
