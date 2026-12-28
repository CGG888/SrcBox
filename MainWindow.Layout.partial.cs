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
            var mode = LayoutModeCatalog.Normalize(AppSettings.Current?.LayoutMode);
            var spec = LayoutModeCatalog.GetChromeSpec(mode);
            if (!spec.HasValue) return;

            SizeChanged += (_, e) => ApplyResponsiveChrome(e.NewSize.Width);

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

                // Cinema floats the control dock over the video stage instead of reserving a
                // separate bottom row; Screenbox keeps the docked bottom bar.
                if (s.BottomBarOverlaysVideo)
                {
                    System.Windows.Controls.Grid.SetRow(BottomBar, 1);
                    System.Windows.Controls.Grid.SetRowSpan(BottomBar, 1);
                    BottomBar.VerticalAlignment = VerticalAlignment.Bottom;
                    System.Windows.Controls.Panel.SetZIndex(BottomBar, 30);
                }
                else
                {
                    System.Windows.Controls.Grid.SetRow(BottomBar, 2);
                    BottomBar.VerticalAlignment = VerticalAlignment.Stretch;
                    System.Windows.Controls.Panel.SetZIndex(BottomBar, 0);
                }

                // Page / sheet treatment for EPG and channel/recordings panels (B/C only).
                EpgPanelShell.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "CardBackgroundBrush");
                EpgPanelShell.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "DividerBrush");
                EpgPanelShell.BorderThickness = new Thickness(1);
                EpgPanel.Background = System.Windows.Media.Brushes.Transparent;
                DrawerPanel.BorderThickness = new Thickness(1);
                if (mode == LayoutModeCatalog.Screenbox)
                {
                    EpgPanelShell.Margin = new Thickness(12, 12, 0, 12);
                    EpgPanelShell.CornerRadius = new CornerRadius(16);
                    DrawerPanel.Margin = new Thickness(0, 12, 12, 12);
                    DrawerPanel.CornerRadius = new CornerRadius(16);
                }
                else
                {
                    EpgPanelShell.Margin = new Thickness(16, 16, 16, 16);
                    EpgPanelShell.CornerRadius = new CornerRadius(20);
                    DrawerPanel.Margin = new Thickness(16, 16, 16, 16);
                    DrawerPanel.CornerRadius = new CornerRadius(20);
                }

                // Screenbox adds a compact left navigation rail; Cinema keeps the stage clean.
                ScreenboxNavRail.Visibility = mode == LayoutModeCatalog.Screenbox ? Visibility.Visible : Visibility.Collapsed;
                CinemaRibbonPills.Visibility = mode == LayoutModeCatalog.Cinema ? Visibility.Visible : Visibility.Collapsed;
                ApplyResponsiveChrome(ActualWidth > 0 ? ActualWidth : Width);
            }
            catch
            {
                // Chrome is purely cosmetic; a failure must never prevent the window from loading.
            }
        }

        /// <summary>
        /// Adjusts only margins/rail width at narrow window sizes for opt-in layouts. Classic is
        /// ignored entirely; no control visibility, content or behaviour is changed.
        /// </summary>
        void ApplyResponsiveChrome(double width)
        {
            var responsive = LayoutResponsiveRules.For(AppSettings.Current?.LayoutMode, width);
            if (!responsive.HasValue) return;
            try
            {
                var r = responsive.Value;
                if (r.NavRailWidth > 0 && Math.Abs(ScreenboxNavRail.Width - r.NavRailWidth) > 0.5)
                    ScreenboxNavRail.Width = r.NavRailWidth;
                TitleBarBorder.Margin = r.TitleBarMargin;
                BottomBar.Margin = r.BottomBarMargin;
            }
            catch { }
        }

        // Navigation rail handlers reuse the existing entry points; no new business logic.
        private void ScreenboxNavBrowse_Click(object sender, RoutedEventArgs e)
            => BtnBrowse_Click(sender, e);

        private void ScreenboxNavEpg_Click(object sender, RoutedEventArgs e)
        {
            CbEpg.IsChecked = !(CbEpg.IsChecked == true);
            CbEpg_Click(sender, e);
        }

        private void ScreenboxNavChannels_Click(object sender, RoutedEventArgs e)
        {
            CbDrawer.IsChecked = !(CbDrawer.IsChecked == true);
            CbDrawer_Click(sender, e);
        }

        private void ScreenboxNavVod_Click(object sender, RoutedEventArgs e)
            => BtnVodResourcesTop_Click(sender, e);

        private void ScreenboxNavRecordings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SetDrawerCollapsed(false);
                DrawerTabs.SelectedIndex = 3;
            }
            catch { }
        }

        private void ScreenboxNavSettings_Click(object sender, RoutedEventArgs e)
            => OpenSettings();
    }
}
