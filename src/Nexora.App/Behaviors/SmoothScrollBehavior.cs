using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexora.App.Behaviors;

/// <summary>
/// Attached behavior adding damped smooth mouse-wheel scrolling to a WPF <see cref="ScrollViewer"/>.
/// </summary>
public static class SmoothScrollBehavior
{
    public static readonly DependencyProperty EnableSmoothScrollProperty = DependencyProperty.RegisterAttached(
        "EnableSmoothScroll",
        typeof(bool),
        typeof(SmoothScrollBehavior),
        new PropertyMetadata(false, OnEnableSmoothScrollChanged));

    private static readonly DependencyProperty ScrollStateProperty = DependencyProperty.RegisterAttached(
        "ScrollState",
        typeof(SmoothScrollState),
        typeof(SmoothScrollBehavior),
        new PropertyMetadata(null));

    public static bool GetEnableSmoothScroll(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (bool)obj.GetValue(EnableSmoothScrollProperty);
    }

    public static void SetEnableSmoothScroll(DependencyObject obj, bool value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(EnableSmoothScrollProperty, value);
    }

    private static void OnEnableSmoothScrollChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer)
        {
            return;
        }

        viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
        viewer.Unloaded -= OnViewerUnloaded;

        if (e.NewValue is true)
        {
            viewer.PreviewMouseWheel += OnPreviewMouseWheel;
            viewer.Unloaded += OnViewerUnloaded;
        }
        else if (viewer.GetValue(ScrollStateProperty) is SmoothScrollState state)
        {
            state.Stop();
            viewer.ClearValue(ScrollStateProperty);
        }
    }

    private static void OnViewerUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer viewer && viewer.GetValue(ScrollStateProperty) is SmoothScrollState state)
        {
            state.Stop();
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer || viewer.ScrollableHeight <= 0)
        {
            return;
        }

        e.Handled = true;
        SmoothScrollState state = GetOrCreateState(viewer);
        state.EnqueueDelta(-e.Delta * 0.65);
    }

    private static SmoothScrollState GetOrCreateState(ScrollViewer viewer)
    {
        if (viewer.GetValue(ScrollStateProperty) is SmoothScrollState existing)
        {
            return existing;
        }

        SmoothScrollState created = new(viewer);
        viewer.SetValue(ScrollStateProperty, created);
        return created;
    }

    private sealed class SmoothScrollState
    {
        private readonly ScrollViewer _viewer;
        private double _targetOffset;
        private bool _isRenderingHooked;
        private long _lastTickTimestamp;

        public SmoothScrollState(ScrollViewer viewer)
        {
            _viewer = viewer;
            _targetOffset = viewer.VerticalOffset;
        }

        public void EnqueueDelta(double delta)
        {
            if (!_isRenderingHooked)
            {
                _targetOffset = _viewer.VerticalOffset;
            }

            _targetOffset = Math.Clamp(_targetOffset + delta, 0, _viewer.ScrollableHeight);
            if (!_isRenderingHooked)
            {
                _lastTickTimestamp = Stopwatch.GetTimestamp();
                _isRenderingHooked = true;
                CompositionTarget.Rendering += OnRendering;
            }
        }

        public void Stop()
        {
            if (_isRenderingHooked)
            {
                _isRenderingHooked = false;
                CompositionTarget.Rendering -= OnRendering;
            }
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            double dtSeconds = Math.Clamp(Stopwatch.GetElapsedTime(_lastTickTimestamp, now).TotalSeconds, 0.001, 0.05);
            _lastTickTimestamp = now;

            _targetOffset = Math.Clamp(_targetOffset, 0, _viewer.ScrollableHeight);
            double current = _viewer.VerticalOffset;
            double remaining = _targetOffset - current;
            if (Math.Abs(remaining) < 0.5)
            {
                _viewer.ScrollToVerticalOffset(_targetOffset);
                Stop();
                return;
            }

            // Frame-rate independent exponential smoothing across 60 Hz, 120 Hz, and 144 Hz displays.
            double alpha = 1.0 - Math.Exp(-14.0 * dtSeconds);
            _viewer.ScrollToVerticalOffset(current + (remaining * alpha));
        }
    }
}
