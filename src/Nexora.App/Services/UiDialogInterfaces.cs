namespace Nexora.App.Services;

/// <summary>
/// Marshals property and collection updates onto the UI thread without coupling ViewModels to WPF.
/// </summary>
public interface IUiDispatcher
{
    void Invoke(Action action);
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
/// Prompts the user to pick a local PDF file to import.
/// </summary>
public interface IFileOpenDialogService
{
    string? PickPdfOpenPath(string title);
}

/// <summary>
/// Copies generated answers to the system clipboard cleanly without coupling ViewModels to WPF Clipboard.
/// </summary>
public interface IClipboardService
{
    void SetText(string text);
}

/// <summary>
/// Switches the active application theme ResourceDictionary at runtime.
/// </summary>
public interface IThemeService
{
    bool IsHighContrast { get; }
    void ApplyTheme(bool highContrast);
}
