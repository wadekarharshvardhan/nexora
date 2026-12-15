using Microsoft.Data.Sqlite;

namespace Nexora.Data.Tests;

/// <summary>
/// Creates an isolated temporary directory and SQLite file path per test and cleans up safely.
/// </summary>
internal sealed class TemporaryDatabaseScope : IDisposable
{
    public TemporaryDatabaseScope()
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), "NexoraTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(RootDirectory);
        DatabasePath = Path.Combine(RootDirectory, "nexora-test.db");
        BackupsDirectory = Path.Combine(RootDirectory, "backups");
    }

    public string RootDirectory { get; }
    public string DatabasePath { get; }
    public string BackupsDirectory { get; }

    public void Dispose()
    {
        // Clear SQLite connection pool so Windows releases file handles before deleting temp files.
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(RootDirectory))
        {
            Directory.Delete(RootDirectory, recursive: true);
        }
    }
}
