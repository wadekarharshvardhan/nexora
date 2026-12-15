namespace Nexora.Data.Sqlite;

/// <summary>
/// Configuration options for the local SQLite database and pre-migration backups.
/// </summary>
public sealed class NexoraDataOptions
{
    private string _databasePath = GetDefaultDatabasePath();
    private string? _backupsDirectory;

    /// <summary>
    /// Full path to the SQLite database file. Defaults to %LocalAppData%\Nexora\nexora.db.
    /// </summary>
    public string DatabasePath
    {
        get => _databasePath;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _databasePath = value;
        }
    }

    /// <summary>
    /// Directory where pre-migration backups are stored. Defaults to a "backups" folder alongside <see cref="DatabasePath"/>.
    /// </summary>
    public string BackupsDirectory
    {
        get => _backupsDirectory ?? Path.Combine(Path.GetDirectoryName(DatabasePath) ?? AppContext.BaseDirectory, "backups");
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _backupsDirectory = value;
        }
    }

    private static string GetDefaultDatabasePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Nexora", "nexora.db");
    }
}
