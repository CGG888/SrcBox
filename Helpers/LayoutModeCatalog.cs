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
                    TitleBarMargin: new System.Windows.Thickness(18, 10, 18, 0),
                    TitleBarCornerRadius: 18,
                    TitleBarBorderThickness: new System.Windows.Thickness(1),
                    BottomBarMargin: new System.Windows.Thickness(18, 0, 18, 18),
                    BottomBarCornerRadius: 18,
                    BottomBarBorderThickness: new System.Windows.Thickness(1),
                    BottomBarOverlaysVideo: true),
                _ => null
            };
        }
    }

    public readonly record struct LayoutPanelSpec(
        System.Windows.Thickness EpgMargin,
        double EpgCornerRadius,
        System.Windows.Thickness DrawerMargin,
        double DrawerCornerRadius,
        System.Windows.Thickness VodDockMargin);

    public readonly record struct LayoutResponsiveSpec(
        double NavRailWidth,
        System.Windows.Thickness TitleBarMargin,
        System.Windows.Thickness BottomBarMargin,
        double NavRailExpandedWidth = 0);

    public readonly record struct LayoutChromeSpec(
        double TitleBarHeight,
        System.Windows.Thickness TitleBarMargin,
        double TitleBarCornerRadius,
        System.Windows.Thickness TitleBarBorderThickness,
        System.Windows.Thickness BottomBarMargin,
        double BottomBarCornerRadius,
        System.Windows.Thickness BottomBarBorderThickness,
        bool BottomBarOverlaysVideo = false);

    public static class LayoutPanelRules
    {
        /// <summary>
        /// Page/sheet geometry for EPG, channel/recordings drawer and the VOD dock. Classic returns
        /// null so the default panels keep their original zero-margin/zero-radius presentation.
        /// </summary>
        public static LayoutPanelSpec? For(string? mode)
        {
            return LayoutModeCatalog.Normalize(mode) switch
            {
                LayoutModeCatalog.Screenbox => new LayoutPanelSpec(
                    EpgMargin: new System.Windows.Thickness(12, 12, 0, 12),
                    EpgCornerRadius: 16,
                    DrawerMargin: new System.Windows.Thickness(0, 12, 12, 12),
                    DrawerCornerRadius: 16,
                    VodDockMargin: new System.Windows.Thickness(12, 0, 12, 12)),
                LayoutModeCatalog.Cinema => new LayoutPanelSpec(
                    EpgMargin: new System.Windows.Thickness(18),
                    EpgCornerRadius: 24,
                    DrawerMargin: new System.Windows.Thickness(18),
                    DrawerCornerRadius: 24,
                    VodDockMargin: new System.Windows.Thickness(18, 0, 18, 12)),
                _ => null
            };
        }
    }

    public static class LayoutResponsiveRules
    {
        public const double NarrowWidthThreshold = 1000;

        /// <summary>
        /// Window-width dependent chrome metrics for opt-in layouts. Classic returns null so the
        /// default window keeps its original layout at every size.
        /// </summary>
        public static LayoutResponsiveSpec? For(string? mode, double width)
        {
            var narrow = width > 0 && width < NarrowWidthThreshold;
            return LayoutModeCatalog.Normalize(mode) switch
            {
                LayoutModeCatalog.Screenbox => narrow
                    ? new LayoutResponsiveSpec(48, new System.Windows.Thickness(0), new System.Windows.Thickness(8, 0, 8, 8), 220)
                    : new LayoutResponsiveSpec(48, new System.Windows.Thickness(0), new System.Windows.Thickness(12, 0, 12, 10),
                        width > 0 && width < 1100 ? 220 : 288),
                LayoutModeCatalog.Cinema => narrow
                    ? new LayoutResponsiveSpec(0, new System.Windows.Thickness(8, 6, 8, 0), new System.Windows.Thickness(8, 0, 8, 8))
                    : new LayoutResponsiveSpec(0, new System.Windows.Thickness(18, 10, 18, 0), new System.Windows.Thickness(18, 0, 18, 18)),
                _ => null
            };
        }
    }
}
