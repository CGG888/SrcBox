using System;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;

namespace LibmpvIptvClient.Controls.Vod
{
    /// <summary>
    /// Updates arrow buttons that live in dedicated side rails around a horizontal ScrollViewer.
    /// Both arrows are shown together only while the row overflows, and are disabled at the edge
    /// in that direction instead of disappearing, so the rail widths never change while scrolling.
    /// </summary>
    internal static class VodScrollRail
    {
        public static void Update(ScrollViewer? viewport, Button? left, Button? right, double railWidth)
        {
            try
            {
                if (viewport == null || left == null || right == null) return;
                var railsVisible = left.Visibility == Visibility.Visible || right.Visibility == Visibility.Visible;
                // Judge overflow against the row width including the space the rails would take,
                // otherwise the rails could never collapse again once they had been shown.
                var fullWidth = viewport.ViewportWidth + (railsVisible ? railWidth * 2 : 0);
                var overflow = viewport.ExtentWidth > fullWidth + 0.5;
                if (overflow)
                {
                    left.Visibility = Visibility.Visible;
                    right.Visibility = Visibility.Visible;
                    left.IsEnabled = viewport.HorizontalOffset > 0.5;
                    right.IsEnabled = viewport.HorizontalOffset < viewport.ScrollableWidth - 0.5;
                    return;
                }
                left.Visibility = Visibility.Collapsed;
                right.Visibility = Visibility.Collapsed;
                left.IsEnabled = false;
                right.IsEnabled = false;
            }
            catch { }
        }
    }
}
