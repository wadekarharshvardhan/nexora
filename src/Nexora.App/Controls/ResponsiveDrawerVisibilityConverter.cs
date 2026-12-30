using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Nexora.App.Controls;

/// <summary>
/// Converts a container width plus boolean drawer toggle into either side-by-side docked or overlay visibility.
/// </summary>
public sealed class ResponsiveDrawerVisibilityConverter : IMultiValueConverter
{
    public bool MatchWide { get; set; } = true;
    public double WideThreshold { get; set; } = 920.0;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is [bool isOpen, double width])
        {
            if (!isOpen)
            {
                return Visibility.Collapsed;
            }

            bool isWide = width >= WideThreshold;
            return (MatchWide ? isWide : !isWide) ? Visibility.Visible : Visibility.Collapsed;
        }

        return Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
