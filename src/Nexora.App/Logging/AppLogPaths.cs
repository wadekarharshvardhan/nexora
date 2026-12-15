using System.IO;

namespace Nexora.App.Logging;

/// <summary>
/// Resolves local filesystem paths used for Nexora diagnostic logs.
/// </summary>
public static class AppLogPaths
{
    private const string AppFolderName = "Nexora";
    private const string LogsFolderName = "logs";
    private const string LogFilePattern = "nexora-.log";

    /// <summary>
    /// Gets the directory where rotating log files are stored (%LocalAppData%\Nexora\logs).
    /// </summary>
    public static string GetLogsDirectory(string? localAppDataOverride = null)
    {
        string baseDirectory = string.IsNullOrWhiteSpace(localAppDataOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataOverride;

        return Path.Combine(baseDirectory, AppFolderName, LogsFolderName);
    }

    /// <summary>
    /// Gets the Serilog rolling file path template inside the logs directory.
    /// </summary>
    public static string GetLogFileTemplate(string? localAppDataOverride = null) =>
        Path.Combine(GetLogsDirectory(localAppDataOverride), LogFilePattern);
}
