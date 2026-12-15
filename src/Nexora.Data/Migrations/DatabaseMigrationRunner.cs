using System.Data.Common;
using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexora.Data.Sqlite;

namespace Nexora.Data.Migrations;

/// <summary>
/// Applies versioned SQL migrations in order and backs up existing databases before upgrading.
/// </summary>
public sealed partial class DatabaseMigrationRunner
{
    private readonly NexoraDataOptions _options;
    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly ILogger<DatabaseMigrationRunner> _logger;
    private readonly IReadOnlyList<DatabaseMigration> _migrations;

    public DatabaseMigrationRunner(
        NexoraDataOptions options,
        ISqliteConnectionFactory connectionFactory,
        ILogger<DatabaseMigrationRunner> logger)
        : this(options, connectionFactory, logger, EmbeddedMigrationProvider.LoadMigrations())
    {
    }

    internal DatabaseMigrationRunner(
        NexoraDataOptions options,
        ISqliteConnectionFactory connectionFactory,
        ILogger<DatabaseMigrationRunner> logger,
        IReadOnlyList<DatabaseMigration> migrations)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _migrations = [.. (migrations ?? throw new ArgumentNullException(nameof(migrations))).OrderBy(m => m.Version)];
    }

    /// <summary>
    /// Ensures the database exists, backs up prior versions when needed, and applies pending migrations.
    /// </summary>
    public async Task<string?> MigrateAsync(CancellationToken cancellationToken = default)
    {
        bool databaseExistsWithData = File.Exists(_options.DatabasePath) && new FileInfo(_options.DatabasePath).Length > 0;
        HashSet<int> appliedVersions = databaseExistsWithData
            ? await ReadAppliedVersionsAsync(cancellationToken).ConfigureAwait(false)
            : [];

        List<DatabaseMigration> pending = [.. _migrations.Where(m => !appliedVersions.Contains(m.Version))];
        if (pending.Count == 0 && databaseExistsWithData)
        {
            return null;
        }

        string? backupPath = null;
        if (databaseExistsWithData && pending.Count > 0)
        {
            backupPath = await CreatePreMigrationBackupAsync(pending[0].Version, cancellationToken).ConfigureAwait(false);
        }

        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        const string createHistoryTableSql = """
            CREATE TABLE IF NOT EXISTS SchemaMigrations (
                Version INTEGER PRIMARY KEY,
                Name TEXT NOT NULL,
                AppliedAtUtc TEXT NOT NULL
            );
            """;

        await connection.ExecuteAsync(new CommandDefinition(createHistoryTableSql, cancellationToken: cancellationToken)).ConfigureAwait(false);

        foreach (DatabaseMigration migration in pending)
        {
            await ApplySingleMigrationAsync(connection, migration, cancellationToken).ConfigureAwait(false);
        }

        return backupPath;
    }

    private async Task<HashSet<int>> ReadAppliedVersionsAsync(CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        string? tableName = await connection.QuerySingleOrDefaultAsync<string>(
            new CommandDefinition(
                "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'SchemaMigrations';",
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (tableName is null)
        {
            return [];
        }

        IEnumerable<int> versions = await connection.QueryAsync<int>(
            new CommandDefinition("SELECT Version FROM SchemaMigrations;", cancellationToken: cancellationToken)).ConfigureAwait(false);

        return [.. versions];
    }

    private async Task<string> CreatePreMigrationBackupAsync(int nextVersion, CancellationToken cancellationToken)
    {
        // Flush any pending WAL pages into the main database file so the copied file is self-contained.
        await using (SqliteConnection checkpointConnection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            await checkpointConnection.ExecuteAsync(
                new CommandDefinition("PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        // Release pooled handles before copying the file on Windows.
        SqliteConnection.ClearAllPools();

        Directory.CreateDirectory(_options.BackupsDirectory);

        string dbFileName = Path.GetFileNameWithoutExtension(_options.DatabasePath);
        string timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        string backupFileName = $"{dbFileName}-before-v{nextVersion}-{timestamp}.db";
        string backupPath = Path.Combine(_options.BackupsDirectory, backupFileName);

        File.Copy(_options.DatabasePath, backupPath, overwrite: true);
        LogBackupCreated(_logger, backupPath, nextVersion);
        return backupPath;
    }

    private async Task ApplySingleMigrationAsync(
        SqliteConnection connection,
        DatabaseMigration migration,
        CancellationToken cancellationToken)
    {
        await using DbTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await connection.ExecuteAsync(
            new CommandDefinition(migration.Sql, transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        const string insertHistorySql = """
            INSERT INTO SchemaMigrations (Version, Name, AppliedAtUtc)
            VALUES (@Version, @Name, @AppliedAtUtc);
            """;

        await connection.ExecuteAsync(
            new CommandDefinition(
                insertHistorySql,
                new
                {
                    migration.Version,
                    migration.Name,
                    AppliedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                },
                transaction: transaction,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        LogMigrationApplied(_logger, migration.Version, migration.Name);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Created pre-migration database backup at {BackupPath} before version {NextVersion}.")]
    private static partial void LogBackupCreated(ILogger logger, string backupPath, int nextVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied database migration {Version} ({MigrationName}).")]
    private static partial void LogMigrationApplied(ILogger logger, int version, string migrationName);
}

/// <summary>
/// Runs pending database migrations automatically when the host starts.
/// </summary>
public sealed class DatabaseMigrationHostedService : IHostedService
{
    private readonly DatabaseMigrationRunner _migrationRunner;

    public DatabaseMigrationHostedService(DatabaseMigrationRunner migrationRunner)
    {
        _migrationRunner = migrationRunner ?? throw new ArgumentNullException(nameof(migrationRunner));
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken) =>
        await _migrationRunner.MigrateAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
