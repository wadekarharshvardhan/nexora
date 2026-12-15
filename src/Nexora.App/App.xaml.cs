using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexora.App.Services;
using Nexora.App.ViewModels;

namespace Nexora.App;

/// <summary>
/// WPF application entry point that delegates composition and lifecycle to <see cref="IHost"/>.
/// </summary>
public partial class App : Application
{
    private IHost? _host;

    [LoggerMessage(Level = LogLevel.Information, Message = "Nexora started.")]
    private static partial void LogAppStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Nexora shutting down.")]
    private static partial void LogAppStopping(ILogger logger);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            _host = AppHostFactory.CreateHost(e.Args);

            GlobalExceptionHandler exceptionHandler = _host.Services.GetRequiredService<GlobalExceptionHandler>();
            exceptionHandler.Attach(this);

            await _host.StartAsync(CancellationToken.None);

            ILogger<App> logger = _host.Services.GetRequiredService<ILogger<App>>();
            LogAppStarted(logger);

            MainWindow mainWindow = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();

            MainViewModel mainViewModel = _host.Services.GetRequiredService<MainViewModel>();
            await mainViewModel.InitializeAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Ensure startup failures are both logged and surfaced clearly before shutting down.
            Serilog.Log.Error(ex, "Fatal error during Nexora startup.");
            MessageBox.Show(
                "Nexora could not start. Please check the diagnostic logs in %LocalAppData%\\Nexora\\logs.",
                "Nexora - Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            try
            {
                ILogger<App>? logger = _host.Services.GetService<ILogger<App>>();
                if (logger is not null)
                {
                    LogAppStopping(logger);
                }

                using CancellationTokenSource shutdownCts = new(TimeSpan.FromSeconds(3));
                _host.StopAsync(shutdownCts.Token).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Error while stopping Nexora host.");
            }
            finally
            {
                if (_host is IAsyncDisposable asyncHost)
                {
                    asyncHost.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
                }
                else
                {
                    _host.Dispose();
                }

                _host = null;
            }
        }

        Serilog.Log.CloseAndFlush();
        base.OnExit(e);
    }
}
