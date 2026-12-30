using System;

namespace LibmpvIptvClient.Helpers
{
    /// <summary>Window rectangle in physical screen pixels (matches the native WM_MOVING rect).</summary>
    public readonly record struct SnapRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    /// <summary>
    /// Pure magnetic-edge snapping for the main window. While the user drags the window, a proposed
    /// rect that comes within the threshold of a monitor work-area edge is pulled flush against that
    /// edge (corners snap on both axes at once). The window size is never changed.
    /// </summary>
    public static class WindowEdgeSnap
    {
        /// <summary>Snap distance in device-independent pixels.</summary>
        public const int DefaultThresholdDip = 14;

        public static int ThresholdPixels(double dpiScale, int dip = DefaultThresholdDip)
        {
            if (double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale <= 0) dpiScale = 1.0;
            return Math.Max(1, (int)Math.Round(dip * dpiScale));
        }

        /// <summary>
        /// Returns the proposed rect snapped to the nearest work-area edge within thresholdPx.
        /// Left/right and top/bottom are evaluated independently so a corner snaps on both axes.
        /// </summary>
        public static SnapRect Snap(SnapRect proposed, SnapRect workArea, int thresholdPx)
        {
            if (workArea.Width <= 0 || workArea.Height <= 0) return proposed;
            if (thresholdPx < 1) thresholdPx = 1;

            var width = proposed.Width;
            var height = proposed.Height;
            var left = proposed.Left;
            var top = proposed.Top;
            var right = proposed.Right;
            var bottom = proposed.Bottom;

            if (Math.Abs(left - workArea.Left) <= thresholdPx)
            {
                left = workArea.Left;
                right = left + width;
            }
            else if (Math.Abs(right - workArea.Right) <= thresholdPx)
            {
                right = workArea.Right;
                left = right - width;
            }

            if (Math.Abs(top - workArea.Top) <= thresholdPx)
            {
                top = workArea.Top;
                bottom = top + height;
            }
            else if (Math.Abs(bottom - workArea.Bottom) <= thresholdPx)
            {
                bottom = workArea.Bottom;
                top = bottom - height;
            }

            return new SnapRect(left, top, right, bottom);
        }
    }
}
