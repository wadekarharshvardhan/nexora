using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Nexora.App.Logging;

namespace Nexora.App.Services;

/// <summary>
/// Captures unhandled UI, background-domain, and task exceptions, logs diagnostics,
/// and shows a friendly non-technical dialog to the user.
/// </summary>
public sealed partial class GlobalExceptionHandler : IDisposable
{
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IUserErrorNotifier _errorNotifier;
    private readonly string _logsDirectory;
    private Application? _application;
    private bool _disposed;

    public GlobalExceptionHandler(
        ILogger<GlobalExceptionHandler> logger,
        IUserErrorNotifier errorNotifier)
        : this(logger, errorNotifier, AppLogPaths.GetLogsDirectory())
    {
    }

    internal GlobalExceptionHandler(
        ILogger<GlobalExceptionHandler> logger,
        IUserErrorNotifier errorNotifier,
        string logsDirectory)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _errorNotifier = errorNotifier ?? throw new ArgumentNullException(nameof(errorNotifier));
        _logsDirectory = logsDirectory ?? throw new ArgumentNullException(nameof(logsDirectory));
    }

    /// <summary>
    /// Attaches global exception hooks for the running WPF application.
    /// </summary>
    public void Attach(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);

        if (_application is not null)
        {
            return;
        }

        _application = application;
        _application.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>
    /// Logs an unhandled exception and optionally displays a friendly dialog.
    /// </summary>
    public void HandleException(Exception exception, string source, bool showDialog)
    {
        ArgumentNullException.ThrowIfNull(exception);

        // Log only operational error details; never log transcripts or document text.
        LogUnhandledException(_logger, source, exception);

        if (!showDialog)
        {
            return;
        }

        string message = BuildFriendlyMessage(_logsDirectory);
        _errorNotifier.ShowError("Nexora - Unexpected Error", message);
    }

    internal static string BuildFriendlyMessage(string logsDirectory) =>
        "Something unexpected happened in Nexora.\n\n" +
        "Your local files were not sent anywhere. Diagnostic details have been saved to:\n" +
        logsDirectory;

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        HandleException(e.Exception, "WPF Dispatcher", showDialog: true);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            HandleException(exception, "AppDomain", showDialog: !e.IsTerminating);
            return;
        }

        LogNonClsUnhandledException(_logger);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception captured from {ExceptionSource}.")]
    private static partial void LogUnhandledException(ILogger logger, string exceptionSource, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Non-CLS unhandled exception object received from AppDomain.")]
    private static partial void LogNonClsUnhandledException(ILogger logger);

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        HandleException(e.Exception, "TaskScheduler", showDialog: false);
        e.SetObserved();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_application is not null)
        {
            _application.DispatcherUnhandledException -= OnDispatcherUnhandledException;
            _application = null;
        }

        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        _disposed = true;
    }
}
