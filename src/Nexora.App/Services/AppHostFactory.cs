using System.Globalization;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Nexora.App.Logging;
using Serilog;
using Serilog.Events;

namespace Nexora.App.Services;

/// <summary>
/// Builds the generic host with configuration, Serilog file logging, and application services.
/// </summary>
public static class AppHostFactory
{
    private const long MaxLogFileBytes = 10 * 1024 * 1024;
    private const int RetainedLogFileCount = 14;

    /// <summary>
    /// Creates and configures the application <see cref="IHost"/>.
    /// </summary>
    public static IHost CreateHost(string[]? args = null, string? localAppDataOverride = null)
    {
        string logsDirectory = AppLogPaths.GetLogsDirectory(localAppDataOverride);
        Directory.CreateDirectory(logsDirectory);

        string logFileTemplate = AppLogPaths.GetLogFileTemplate(localAppDataOverride);

        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args ?? []);

        // Configure Serilog to write only operational diagnostics to a rotating local file.
        // WHY: Nexora is local-first and privacy-preserving; transcripts and document text must never be logged.
        builder.Services.AddSerilog((_, loggerConfig) =>
        {
            loggerConfig
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                .MinimumLevel.Override("System", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .WriteTo.File(
                    path: logFileTemplate,
                    formatProvider: CultureInfo.InvariantCulture,
                    rollingInterval: RollingInterval.Day,
                    rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: MaxLogFileBytes,
                    retainedFileCountLimit: RetainedLogFileCount,
                    flushToDiskInterval: TimeSpan.FromSeconds(1));
        });

        builder.Services.AddSingleton<IUserErrorNotifier, MessageBoxErrorNotifier>();
        builder.Services.AddSingleton<GlobalExceptionHandler>();
        builder.Services.AddSingleton<MainWindow>();

        return builder.Build();
    }
}
