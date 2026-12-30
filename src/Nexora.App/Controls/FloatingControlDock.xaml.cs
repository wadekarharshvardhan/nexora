using System.Windows.Controls;

namespace Nexora.App.Controls;

/// <summary>
/// Floating top control dock UserControl; all commands and state bind to <see cref="ViewModels.MainViewModel"/>.
/// </summary>
public partial class FloatingControlDock : UserControl
{
    public FloatingControlDock()
    {
        InitializeComponent();
    }
}
