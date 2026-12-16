using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexora.App.Behaviors;

/// <summary>
/// Provides borderless window dragging and minimize/close button actions in XAML without code-behind logic.
/// </summary>
public static class WindowDragBehavior
{
    public static readonly DependencyProperty EnableDragProperty = DependencyProperty.RegisterAttached(
        "EnableDrag",
        typeof(bool),
        typeof(WindowDragBehavior),
        new PropertyMetadata(false, OnEnableDragChanged));

    public static readonly DependencyProperty ButtonActionProperty = DependencyProperty.RegisterAttached(
        "ButtonAction",
        typeof(string),
        typeof(WindowDragBehavior),
        new PropertyMetadata(null, OnButtonActionChanged));

    public static bool GetEnableDrag(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (bool)obj.GetValue(EnableDragProperty);
    }

    public static void SetEnableDrag(DependencyObject obj, bool value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(EnableDragProperty, value);
    }

    public static string? GetButtonAction(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (string?)obj.GetValue(ButtonActionProperty);
    }

    public static void SetButtonAction(DependencyObject obj, string? value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(ButtonActionProperty, value);
    }

    private static void OnEnableDragChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        if (e.NewValue is true)
        {
            element.MouseLeftButtonDown += OnElementMouseLeftButtonDown;
        }
        else
        {
            element.MouseLeftButtonDown -= OnElementMouseLeftButtonDown;
        }
    }

    private static void OnButtonActionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button)
        {
            return;
        }

        button.Click -= OnActionButtonClick;
        if (!string.IsNullOrWhiteSpace(e.NewValue as string))
        {
            button.Click += OnActionButtonClick;
        }
    }

    private static void OnElementMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed || IsInteractiveChild(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (sender is DependencyObject dep)
        {
            Window.GetWindow(dep)?.DragMove();
        }
    }

    private static void OnActionButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not DependencyObject dep)
        {
            return;
        }

        Window? window = Window.GetWindow(dep);
        if (window is null)
        {
            return;
        }

        switch (GetButtonAction(dep))
        {
            case "Minimize":
                window.WindowState = WindowState.Minimized;
                break;
            case "Close":
                window.Close();
                break;
        }
    }

    private static bool IsInteractiveChild(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is ButtonBase or TextBoxBase or Selector)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }
}
