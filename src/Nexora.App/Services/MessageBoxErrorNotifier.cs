using System.Windows;

namespace Nexora.App.Services;

/// <summary>
/// Shows error dialogs on the WPF UI thread using standard Windows message boxes.
/// </summary>
public sealed class MessageBoxErrorNotifier : IUserErrorNotifier
{
    /// <inheritdoc />
    public void ShowError(string title, string message)
    {
        Application? app = Application.Current;
        if (app?.Dispatcher is not null && !app.Dispatcher.CheckAccess())
        {
            // Marshal to the UI thread when an exception originates from a background worker.
            app.Dispatcher.Invoke(() => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error));
            return;
        }

        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
