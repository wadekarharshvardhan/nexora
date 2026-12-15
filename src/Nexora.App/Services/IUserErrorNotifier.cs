namespace Nexora.App.Services;

/// <summary>
/// Presents user-facing error messages without coupling exception handling directly to MessageBox.
/// </summary>
public interface IUserErrorNotifier
{
    /// <summary>
    /// Displays a friendly error dialog to the user.
    /// </summary>
    void ShowError(string title, string message);
}
