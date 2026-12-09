using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace WriterWorker.Assistant;

/// <summary>
/// Keeps a scrolling region pinned to its end while the content inside it grows. Applied to the text rather
/// than the viewer because the text is the element whose size actually changes as reasoning streams in.
/// </summary>
public static class AutoScroll
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(AutoScroll),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;

        element.SizeChanged -= OnSizeChanged;

        if (e.NewValue is true)
        {
            element.SizeChanged += OnSizeChanged;
        }
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;

        var viewer = FindAncestor<ScrollViewer>(element);
        if (viewer is null) return;

        // Scrolling during the layout pass would re-enter it, so wait until the frame is finished.
        element.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (element.IsVisible) viewer.ScrollToEnd();
            }),
            DispatcherPriority.Background);
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match) return match;

            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return null;
    }
}
