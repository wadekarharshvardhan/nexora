using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nexora.App.Behaviors;

/// <summary>
/// Attached behaviors for smart chronological auto-scrolling that pauses when a user scrolls up manually.
/// </summary>
public static class AutoScrollBehavior
{
    public static readonly DependencyProperty AutoScrollToEndProperty = DependencyProperty.RegisterAttached(
        "AutoScrollToEnd",
        typeof(bool),
        typeof(AutoScrollBehavior),
        new PropertyMetadata(false, OnAutoScrollToEndChanged));

    public static readonly DependencyProperty ScrollTextToEndProperty = DependencyProperty.RegisterAttached(
        "ScrollTextToEnd",
        typeof(string),
        typeof(AutoScrollBehavior),
        new PropertyMetadata(null, OnScrollTextToEndChanged));

    private static readonly DependencyProperty ListScrollStateProperty = DependencyProperty.RegisterAttached(
        "ListScrollState",
        typeof(ListAutoScrollState),
        typeof(AutoScrollBehavior),
        new PropertyMetadata(null));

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

    public static string? GetScrollTextToEnd(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (string?)obj.GetValue(ScrollTextToEndProperty);
    }

    public static void SetScrollTextToEnd(DependencyObject obj, string? value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(ScrollTextToEndProperty, value);
    }

    private static void OnScrollTextToEndChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrollViewer viewer)
        {
            viewer.ScrollToEnd();
        }
    }

    private static void OnAutoScrollToEndChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox listBox)
        {
            return;
        }

        if (listBox.GetValue(ListScrollStateProperty) is ListAutoScrollState existingState)
        {
            existingState.Detach();
            listBox.ClearValue(ListScrollStateProperty);
        }

        if (e.NewValue is true)
        {
            ListAutoScrollState state = new(listBox);
            listBox.SetValue(ListScrollStateProperty, state);
            state.Attach();
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            ScrollViewer? nested = FindScrollViewer(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed class ListAutoScrollState
    {
        private readonly ListBox _listBox;
        private ScrollViewer? _scrollViewer;
        private bool _stickToBottom = true;

        public ListAutoScrollState(ListBox listBox)
        {
            _listBox = listBox;
        }

        public void Attach()
        {
            _listBox.Loaded += OnLoaded;
            _listBox.Unloaded += OnUnloaded;
            if (_listBox.Items is INotifyCollectionChanged notify)
            {
                notify.CollectionChanged += OnCollectionChanged;
            }

            if (_listBox.IsLoaded)
            {
                HookScrollViewer();
                ScrollToLastIfPinned();
            }
        }

        public void Detach()
        {
            _listBox.Loaded -= OnLoaded;
            _listBox.Unloaded -= OnUnloaded;
            if (_listBox.Items is INotifyCollectionChanged notify)
            {
                notify.CollectionChanged -= OnCollectionChanged;
            }

            if (_scrollViewer is not null)
            {
                _scrollViewer.ScrollChanged -= OnScrollChanged;
                _scrollViewer = null;
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            HookScrollViewer();
            ScrollToLastIfPinned();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_scrollViewer is not null)
            {
                _scrollViewer.ScrollChanged -= OnScrollChanged;
                _scrollViewer = null;
            }
        }

        private void HookScrollViewer()
        {
            if (_scrollViewer is not null)
            {
                return;
            }

            _scrollViewer = FindScrollViewer(_listBox);
            if (_scrollViewer is not null)
            {
                _scrollViewer.ScrollChanged += OnScrollChanged;
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_scrollViewer is null)
            {
                return;
            }

            // Only re-evaluate stickiness on user or viewport scrolls (not programmatic ExtentHeight growth).
            if (Math.Abs(e.VerticalChange) > 0.5 || _scrollViewer.ScrollableHeight <= 0)
            {
                _stickToBottom = _scrollViewer.VerticalOffset >= Math.Max(0, _scrollViewer.ScrollableHeight - 28.0);
            }
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                _stickToBottom = true;
                return;
            }

            if (e.Action == NotifyCollectionChangedAction.Add)
            {
                ScrollToLastIfPinned();
            }
        }

        private void ScrollToLastIfPinned()
        {
            if (!_stickToBottom || _listBox.Items.Count == 0)
            {
                return;
            }

            _listBox.ScrollIntoView(_listBox.Items[^1]);
        }
    }
}
