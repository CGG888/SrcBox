using System.Windows;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        /// <summary>
        /// Applies the opt-in Screenbox / Cinema chrome geometry at startup. Classic returns before
        /// touching any property, so the default window keeps its original XAML/style values.
        /// Only presentation properties (height/margin/corner radius/border) are changed here; no
        /// event handler, binding, command or playback state is touched.
        /// </summary>
        void ApplyLayoutChrome()
        {
            var spec = LayoutModeCatalog.GetChromeSpec(AppSettings.Current?.LayoutMode);
            if (!spec.HasValue) return;

            var s = spec.Value;
            try
            {
                TitleBarBorder.Height = s.TitleBarHeight;
                TitleBarBorder.Margin = s.TitleBarMargin;
                TitleBarBorder.CornerRadius = new CornerRadius(s.TitleBarCornerRadius);
                TitleBarBorder.BorderThickness = s.TitleBarBorderThickness;

                BottomBar.Margin = s.BottomBarMargin;
                BottomBar.CornerRadius = new CornerRadius(s.BottomBarCornerRadius);
                BottomBar.BorderThickness = s.BottomBarBorderThickness;
            }
            catch
            {
                // Chrome is purely cosmetic; a failure must never prevent the window from loading.
            }
        }
    }
}
