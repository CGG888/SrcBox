using System;

namespace LibmpvIptvClient.Helpers
{
    /// <summary>
    /// Selectable main-window layout shells. Classic is the existing three-pane workbench and the
    /// default; Screenbox/Cinema are opt-in layouts that will be applied on the next start.
    /// </summary>
    public static class LayoutModeCatalog
    {
        public const string Classic = "Classic";
        public const string Screenbox = "Screenbox";
        public const string Cinema = "Cinema";

        public static string Normalize(string? mode)
        {
            var value = (mode ?? string.Empty).Trim();
            if (string.Equals(value, Screenbox, StringComparison.OrdinalIgnoreCase)) return Screenbox;
            if (string.Equals(value, Cinema, StringComparison.OrdinalIgnoreCase)) return Cinema;
            return Classic;
        }

        public static bool IsBcLayout(string? mode) => Normalize(mode) != Classic;

        /// <summary>
        /// Chrome geometry applied for opt-in layouts. Null keeps the original Classic chrome
        /// untouched (no local values are written, so existing styles/triggers keep winning).
        /// </summary>
        public static LayoutChromeSpec? GetChromeSpec(string? mode)
        {
            return Normalize(mode) switch
            {
                Screenbox => new LayoutChromeSpec(
                    TitleBarHeight: 48,
                    TitleBarMargin: new System.Windows.Thickness(0),
                    TitleBarCornerRadius: 0,
                    TitleBarBorderThickness: new System.Windows.Thickness(0, 0, 0, 1),
                    BottomBarMargin: new System.Windows.Thickness(12, 0, 12, 10),
                    BottomBarCornerRadius: 10,
                    BottomBarBorderThickness: new System.Windows.Thickness(1)),
                Cinema => new LayoutChromeSpec(
                    TitleBarHeight: 44,
                    TitleBarMargin: new System.Windows.Thickness(14, 10, 14, 0),
                    TitleBarCornerRadius: 18,
                    TitleBarBorderThickness: new System.Windows.Thickness(1),
                    BottomBarMargin: new System.Windows.Thickness(16, 0, 16, 12),
                    BottomBarCornerRadius: 20,
                    BottomBarBorderThickness: new System.Windows.Thickness(1),
                    BottomBarOverlaysVideo: true),
                _ => null
            };
        }
    }

    public readonly record struct LayoutChromeSpec(
        double TitleBarHeight,
        System.Windows.Thickness TitleBarMargin,
        double TitleBarCornerRadius,
        System.Windows.Thickness TitleBarBorderThickness,
        System.Windows.Thickness BottomBarMargin,
        double BottomBarCornerRadius,
        System.Windows.Thickness BottomBarBorderThickness,
        bool BottomBarOverlaysVideo = false);
}
