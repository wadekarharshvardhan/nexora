using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App.Behaviors;

/// <summary>
/// Attached behavior keeping a virtualized <see cref="ListBox"/> scrolled to the newest item at the bottom.
/// </summary>
public static class AutoScrollBehavior
{
    public static readonly DependencyProperty AutoScrollToEndProperty = DependencyProperty.RegisterAttached(
        "AutoScrollToEnd",
        typeof(bool),
        typeof(AutoScrollBehavior),
        new PropertyMetadata(false, OnAutoScrollToEndChanged));

    public static bool GetAutoScrollToEnd(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (bool)obj.GetValue(AutoScrollToEndProperty);
    }

    public static void SetAutoScrollToEnd(DependencyObject obj, bool value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(AutoScrollToEndProperty, value);
    }

    private static void OnAutoScrollToEndChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox listBox)
        {
            return;
        }

        if (e.NewValue is true)
        {
            listBox.Loaded += OnListBoxLoaded;
            AttachCollectionHandler(listBox);
        }
        else
        {
            listBox.Loaded -= OnListBoxLoaded;
            DetachCollectionHandler(listBox);
        }
    }

    private static void OnListBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ListBox listBox)
        {
            AttachCollectionHandler(listBox);
            ScrollToLast(listBox);
        }
    }

    private static void AttachCollectionHandler(ListBox listBox)
    {
        if (listBox.Items is INotifyCollectionChanged notify)
        {
            notify.CollectionChanged -= OnCollectionChanged;
            notify.CollectionChanged += OnCollectionChanged;

            void OnCollectionChanged(object? _, NotifyCollectionChangedEventArgs args)
            {
                if (args.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
                {
                    ScrollToLast(listBox);
                }
            }
        }
    }

    private static void DetachCollectionHandler(ListBox listBox)
    {
        // Handler is scoped cleanly if detached via unloaded; kept simple for single main window lifetime.
    }

    private static void ScrollToLast(ListBox listBox)
    {
        if (listBox.Items.Count > 0)
        {
            object lastItem = listBox.Items[^1];
            listBox.ScrollIntoView(lastItem);
        }
    }
}
