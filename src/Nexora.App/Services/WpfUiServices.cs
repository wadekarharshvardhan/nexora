using System.Windows;
using Microsoft.Win32;

namespace Nexora.App.Services;

/// <summary>
/// WPF implementation of <see cref="IUiDispatcher"/>.
/// </summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    public void Invoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        Application? app = Application.Current;
        if (app?.Dispatcher is null || app.Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        app.Dispatcher.Invoke(action);
    }
}

/// <summary>
/// Displays the mandatory first-session privacy and consent reminder dialog.
/// </summary>
public sealed class WpfConsentDialogService : IConsentDialogService
{
    public Task<bool> ConfirmCaptureConsentAsync(bool isPracticeMode, CancellationToken cancellationToken = default)
    {
        string modeSummary = isPracticeMode
            ? "You are currently in Practice mode."
            : "You are about to capture audio for live interview assistance.";

        string message =
            $"{modeSummary}\n\n" +
            "• Audio is processed locally on your PC and is never uploaded or shared.\n" +
            "• A visible red RECORDING badge stays on screen whenever audio capture is active.\n" +
            "• Only record live interviews where the interviewer and platform explicitly permit it.\n\n" +
            "Do you want to enable audio capture now?";

        MessageBoxResult result = MessageBox.Show(
            message,
            "Nexora - Recording Consent Reminder",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        return Task.FromResult(result == MessageBoxResult.Yes);
    }
}

/// <summary>
/// Opens a standard Windows Save File dialog for WAV debug exports.
/// </summary>
public sealed class WpfFileSaveDialogService : IFileSaveDialogService
{
    public string? PickWavSavePath(string defaultFileName)
    {
        SaveFileDialog dialog = new()
        {
            Title = "Save Test WAV",
            FileName = defaultFileName,
            DefaultExt = ".wav",
            Filter = "WAV audio (*.wav)|*.wav"
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

/// <summary>
/// Opens a standard Windows Open File dialog filtered to PDF files.
/// </summary>
public sealed class WpfFileOpenDialogService : IFileOpenDialogService
{
    public string? PickPdfOpenPath(string title)
    {
        OpenFileDialog dialog = new()
        {
            Title = title,
            DefaultExt = ".pdf",
            Filter = "PDF documents (*.pdf)|*.pdf"
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

/// <summary>
/// Copies text onto the Windows WPF clipboard.
/// </summary>
public sealed class WpfClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Clipboard.SetText(text);
    }
}

/// <summary>
/// Swaps between Dark Glass and High Contrast ResourceDictionaries in <see cref="Application.Resources"/>.
/// </summary>
public sealed class WpfThemeService : IThemeService
{
    public bool IsHighContrast { get; private set; }

    public void ApplyTheme(bool highContrast)
    {
        IsHighContrast = highContrast;

        Application? app = Application.Current;
        if (app is null)
        {
            return;
        }

        string relativePath = highContrast
            ? "Themes/HighContrastTheme.xaml"
            : "Themes/DarkGlassTheme.xaml";

        ResourceDictionary nextTheme = new()
        {
            Source = new Uri(relativePath, UriKind.Relative)
        };

        app.Resources.MergedDictionaries.Clear();
        app.Resources.MergedDictionaries.Add(nextTheme);
    }
}
