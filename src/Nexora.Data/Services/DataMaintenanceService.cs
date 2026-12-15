using System.Data.Common;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Nexora.Core.Abstractions;
using Nexora.Data.Sqlite;

namespace Nexora.Data.Services;

/// <summary>
/// Implements privacy maintenance operations including complete removal of local user data.
/// </summary>
public sealed partial class DataMaintenanceService : IDataMaintenanceService
{
    private readonly NexoraDataOptions _options;
    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly ILogger<DataMaintenanceService> _logger;

    public DataMaintenanceService(
        NexoraDataOptions options,
        ISqliteConnectionFactory connectionFactory,
        ILogger<DataMaintenanceService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task DeleteAllUserDataAsync(CancellationToken cancellationToken = default)
    {
        await using SqliteConnection connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using (DbTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            // Delete child rows before parent rows so foreign keys stay satisfied.
            const string deleteSql = """
                DELETE FROM Answers;
                DELETE FROM Questions;
                DELETE FROM TranscriptSegments;
                DELETE FROM Sessions;
                DELETE FROM Embeddings;
                DELETE FROM Chunks;
                DELETE FROM Documents;
                DELETE FROM Settings;
                DELETE FROM Cache;
                """;

            await connection.ExecuteAsync(
                new CommandDefinition(deleteSql, transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        // Compact the database and truncate the WAL so deleted transcripts/documents do not linger on disk.
        await connection.ExecuteAsync(
            new CommandDefinition("PRAGMA wal_checkpoint(TRUNCATE); VACUUM;", cancellationToken: cancellationToken)).ConfigureAwait(false);

        DeleteBackupFiles();
        LogUserDataDeleted(_logger);
    }

    private void DeleteBackupFiles()
    {
        if (!Directory.Exists(_options.BackupsDirectory))
        {
            return;
        }

        foreach (string backupFile in Directory.EnumerateFiles(_options.BackupsDirectory, "*.db"))
        {
            File.Delete(backupFile);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "All local user data and pre-migration backups were deleted.")]
    private static partial void LogUserDataDeleted(ILogger logger);
}
