using System.Windows;
using System.Windows.Controls;

namespace Nexora.App.Behaviors;

/// <summary>
/// Attached dependency property enabling MVVM two-way binding to a WPF <see cref="PasswordBox"/>
/// without putting logic in XAML code-behind.
/// </summary>
public static class PasswordBoxBinding
{
    // Default null ensures binding an initial string.Empty still invokes OnBoundPasswordChanged on load.
    public static readonly DependencyProperty BoundPasswordProperty = DependencyProperty.RegisterAttached(
        "BoundPassword",
        typeof(string),
        typeof(PasswordBoxBinding),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundPasswordChanged));

    private static readonly DependencyProperty IsUpdatingProperty = DependencyProperty.RegisterAttached(
        "IsUpdating",
        typeof(bool),
        typeof(PasswordBoxBinding),
        new PropertyMetadata(false));

    public static string GetBoundPassword(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (string?)obj.GetValue(BoundPasswordProperty) ?? string.Empty;
    }

    public static void SetBoundPassword(DependencyObject obj, string value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(BoundPasswordProperty, value);
    }

    private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox passwordBox)
        {
            return;
        }

        passwordBox.PasswordChanged -= OnPasswordChanged;
        if (!(bool)passwordBox.GetValue(IsUpdatingProperty))
        {
            string incoming = e.NewValue as string ?? string.Empty;
            if (!string.Equals(passwordBox.Password, incoming, StringComparison.Ordinal))
            {
                passwordBox.Password = incoming;
            }
        }

        passwordBox.PasswordChanged += OnPasswordChanged;
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not PasswordBox passwordBox)
        {
            return;
        }

        passwordBox.SetValue(IsUpdatingProperty, true);
        SetBoundPassword(passwordBox, passwordBox.Password);
        passwordBox.SetValue(IsUpdatingProperty, false);
    }
}
