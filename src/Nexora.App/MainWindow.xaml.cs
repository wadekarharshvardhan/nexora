using System.Windows;
using Nexora.App.ViewModels;

namespace Nexora.App;

/// <summary>
/// Main application shell window. All state and commands live in <see cref="MainViewModel"/>.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
