namespace Nexora.App.Services;

/// <summary>
/// Marshals property and collection updates onto the UI thread without coupling ViewModels to WPF.
/// </summary>
public interface IUiDispatcher
{
    void Invoke(Action action);

    /// <summary>
    /// Enqueues a UI update asynchronously without blocking background audio or pipeline threads.
    /// </summary>
    void Post(Action action) => Invoke(action);
}

/// <summary>
/// Prompts the user with a local privacy and recording consent reminder before the first capture.
/// </summary>
public interface IConsentDialogService
{
    Task<bool> ConfirmCaptureConsentAsync(bool isPracticeMode, CancellationToken cancellationToken = default);
}

/// <summary>
/// Prompts the user to pick an output file path when saving a debug WAV recording.
/// </summary>
public interface IFileSaveDialogService
{
    string? PickWavSavePath(string defaultFileName);
}

/// <summary>
/// Copies generated answers to the system clipboard cleanly without coupling ViewModels to WPF Clipboard.
/// </summary>
public interface IClipboardService
{
    void SetText(string text);
}

/// <summary>
/// Available visual theme presets for Nexora.
/// </summary>
public enum AppThemeMode
{
    Dark,
    Light,
    HighContrast
}

/// <summary>
/// Switches the active application theme ResourceDictionary at runtime.
/// </summary>
public interface IThemeService
{
    AppThemeMode CurrentTheme { get; }
    bool IsHighContrast { get; }
    bool IsLightTheme { get; }
    void ApplyTheme(bool highContrast);
    void ApplyTheme(AppThemeMode themeMode);
}
