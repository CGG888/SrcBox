using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        // Screenbox navigation rail state (runtime only, mirrors the demo's open/closed toggle).
        private bool _screenboxNavOpen = true;
        private Thickness _bottomBarBaseMargin;

        // Cinema floating dock auto-collapse state (visual only; playback state is never touched).
        private bool _cinemaDockCollapsed;
        private DispatcherTimer? _cinemaDockTimer;

        /// <summary>
        /// Screenbox / Cinema are a single combined appearance in the demos (palette + layout).
        /// Resolving through AppearanceProfile keeps legacy half-set settings consistent; Classic
        /// still resolves to Classic, so the default layout is untouched.
        /// </summary>
        static string ResolveLayoutMode()
            => AppearanceProfile.Resolve(AppSettings.Current?.ThemePack, AppSettings.Current?.LayoutMode);

        /// <summary>
        /// Applies the opt-in Screenbox / Cinema chrome geometry at startup. Classic returns before
        /// touching any property, so the default window keeps its original XAML/style values.
        /// Only presentation properties (height/margin/corner radius/border) are changed here; no
        /// event handler, binding, command or playback state is touched.
        /// </summary>
        void ApplyLayoutChrome()
        {
            var mode = ResolveLayoutMode();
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

                _bottomBarBaseMargin = s.BottomBarMargin;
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
                    // Demo Cinema centers the dock and caps its width instead of stretching edge to edge.
                    BottomBar.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                    BottomBar.MaxWidth = 1080;
                    System.Windows.Controls.Panel.SetZIndex(BottomBar, 30);
                }
                else
                {
                    System.Windows.Controls.Grid.SetRow(BottomBar, 2);
                    BottomBar.VerticalAlignment = VerticalAlignment.Stretch;
                    System.Windows.Controls.Panel.SetZIndex(BottomBar, 0);
                }

                // Page / sheet treatment for EPG, channel/recordings drawer and VOD dock (B/C only).
                var panels = LayoutPanelRules.For(mode);
                if (panels.HasValue)
                {
                    var p = panels.Value;
                    EpgPanelShell.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "CardBackgroundBrush");
                    EpgPanelShell.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "DividerBrush");
                    EpgPanelShell.BorderThickness = new Thickness(1);
                    EpgPanelShell.Margin = p.EpgMargin;
                    EpgPanelShell.CornerRadius = new CornerRadius(p.EpgCornerRadius);
                    EpgPanel.Background = System.Windows.Media.Brushes.Transparent;

                    DrawerPanel.BorderThickness = new Thickness(1);
                    DrawerPanel.Margin = p.DrawerMargin;
                    DrawerPanel.CornerRadius = new CornerRadius(p.DrawerCornerRadius);
                    VodDrawer.Margin = p.DrawerMargin;
                    VodDockHost.Margin = p.VodDockMargin;
                }

                // Module-level skin: channel list / EPG / VOD panels follow the selected demo's
                // typography, control heights and shapes. Classic returns above, so untouched.
                ApplyModuleSkin(mode);

                // Screenbox adds a compact left navigation rail; Cinema keeps the stage clean.
                ScreenboxNavRail.Visibility = mode == LayoutModeCatalog.Screenbox ? Visibility.Visible : Visibility.Collapsed;
                BtnScreenboxNavToggle.Visibility = mode == LayoutModeCatalog.Screenbox ? Visibility.Visible : Visibility.Collapsed;
                CinemaRibbonPills.Visibility = mode == LayoutModeCatalog.Cinema ? Visibility.Visible : Visibility.Collapsed;
                if (mode == LayoutModeCatalog.Screenbox) SetScreenboxNavActive(NavBtnBrowse);
                if (mode == LayoutModeCatalog.Cinema) WireCinemaDock();
                ApplyResponsiveChrome(ActualWidth > 0 ? ActualWidth : Width);
            }
            catch
            {
                // Chrome is purely cosmetic; a failure must never prevent the window from loading.
            }
        }

        /// <summary>
        /// Adjusts margins/rail metrics at narrow window sizes for opt-in layouts. Classic is
        /// ignored entirely; no control visibility, content or behaviour is changed.
        /// </summary>
        void ApplyResponsiveChrome(double width)
        {
            var mode = ResolveLayoutMode();
            var responsive = LayoutResponsiveRules.For(mode, width);
            if (!responsive.HasValue) return;
            try
            {
                var r = responsive.Value;
                _bottomBarBaseMargin = r.BottomBarMargin;
                if (TitleBarBorder.Margin != r.TitleBarMargin)
                    TitleBarBorder.Margin = r.TitleBarMargin;

                if (mode == LayoutModeCatalog.Screenbox)
                {
                    // The demo forces icon-only navigation on narrow windows, even if the rail
                    // was left open, so the video stage keeps usable width.
                    var narrow = width > 0 && width < LayoutResponsiveRules.NarrowWidthThreshold;
                    var showLabels = _screenboxNavOpen && !narrow;
                    var railWidth = showLabels && r.NavRailExpandedWidth > 0 ? r.NavRailExpandedWidth : r.NavRailWidth;
                    if (Math.Abs(ScreenboxNavRail.Width - railWidth) > 0.5)
                        ScreenboxNavRail.Width = railWidth;
                    SetScreenboxNavLabelsVisible(showLabels);
                    ApplyScreenboxNavOffset(railWidth + ScreenboxNavRail.Margin.Left);
                }
                else
                {
                    if (BottomBar.Margin != r.BottomBarMargin)
                        BottomBar.Margin = r.BottomBarMargin;
                }
            }
            catch { }
        }

        /// <summary>
        /// Applies the demo module grammar (headers, tabs, chips, inputs, panel insets) to the
        /// existing channel list / EPG / VOD surfaces without changing their behaviour or bindings.
        /// Only runs for Screenbox / Cinema; Classic keeps every original value.
        /// </summary>
        void ApplyModuleSkin(string mode)
        {
            var isScreenbox = mode == LayoutModeCatalog.Screenbox;
            var isCinema = mode == LayoutModeCatalog.Cinema;
            if (!isScreenbox && !isCinema) return;
            try
            {
                // Page / sheet headers: Screenbox h2 20-24px, Cinema sheet-head 24px.
                var titleSize = isScreenbox ? 20 : 24;
                foreach (var title in new[] { TxtDrawerTitle, TxtEpgTitle })
                {
                    if (title == null) continue;
                    title.FontSize = titleSize;
                    title.FontWeight = FontWeights.SemiBold;
                }
                DrawerHeaderPanel.Margin = isScreenbox ? new Thickness(16, 16, 16, 8) : new Thickness(18, 16, 18, 10);
                EpgHeaderPanel.Margin = isScreenbox ? new Thickness(16, 16, 16, 8) : new Thickness(18, 16, 18, 10);
                if (LblEpgChannel != null) LblEpgChannel.FontSize = 12;

                // Tabs: Screenbox chip tabs / Cinema segmented pills.
                var tabStyle = TryFindResource(isScreenbox ? "BcTabItemScreenbox" : "BcTabItemCinema") as Style;
                if (tabStyle != null && DrawerTabs != null)
                {
                    DrawerTabs.ItemContainerStyle = tabStyle;
                    DrawerTabs.Padding = isScreenbox ? new Thickness(12, 8, 12, 0) : new Thickness(16, 8, 16, 0);
                    DrawerTabs.Background = System.Windows.Media.Brushes.Transparent;
                }

                // EPG day chips: 32px chips (Screenbox) / pills (Cinema), selected chip tinted instead
                // of the Classic solid accent block.
                var chipStyle = TryFindResource(isScreenbox ? "BcChipButtonScreenbox" : "BcChipButtonCinema") as Style;
                foreach (var chip in new[] { BtnPrevDay, BtnNextDay })
                {
                    if (chip == null) continue;
                    if (chipStyle != null) chip.Style = chipStyle;
                    chip.Width = double.NaN;
                    chip.MinWidth = 64;
                    chip.Height = 32;
                }
                if (EpgDateChip != null)
                {
                    EpgDateChip.CornerRadius = new CornerRadius(isScreenbox ? 6 : 16);
                    EpgDateChip.BorderThickness = isScreenbox ? new Thickness(0) : new Thickness(1);
                    EpgDateChip.Margin = new Thickness(8, 0, 8, 0);
                    if (isScreenbox) EpgDateChip.SetResourceReference(Border.BackgroundProperty, "AccentSubtleBrush");
                    else EpgDateChip.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
                    if (isScreenbox) EpgDateChip.SetResourceReference(Border.BorderBrushProperty, "Transparent");
                    else EpgDateChip.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
                }
                if (TxtCurrentDate != null)
                {
                    TxtCurrentDate.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                    TxtCurrentDate.FontWeight = FontWeights.SemiBold;
                    TxtCurrentDate.FontSize = 12;
                }

                // Search inputs: 32px height, demo radii (6px Screenbox / 16px Cinema).
                var inputStyle = TryFindResource(isScreenbox ? "BcInputScreenbox" : "BcInputCinema") as Style;
                if (inputStyle != null)
                {
                    foreach (var box in new[] { TxtSearch, TxtSearchGroups, TxtRecordingsSearch })
                    {
                        if (box != null) box.Style = inputStyle;
                    }
                }
                if (CbM3uList != null)
                {
                    CbM3uList.Height = 32;
                    CbM3uList.MinHeight = 32;
                    CbM3uList.FontSize = 12;
                }

                // List insets match the demo page-body horizontal padding.
                if (ListEpg != null) ListEpg.Margin = isScreenbox ? new Thickness(8, 0, 8, 0) : new Thickness(10, 0, 10, 0);
                if (ListChannels != null) ListChannels.Margin = isScreenbox ? new Thickness(4, 0, 4, 0) : new Thickness(6, 0, 6, 0);
                if (DrawerTabs != null) DrawerTabs.Background = System.Windows.Media.Brushes.Transparent;
            }
            catch { }
        }

        /// <summary>
        /// Reserves the rail's width on the video stage and bottom bar so the expanded rail sits
        /// beside the player (like the demo's two-column shell) instead of covering the video.
        /// </summary>
        void ApplyScreenboxNavOffset(double railWidth)
        {
            if (VideoStageHost != null)
            {
                var stageMargin = new Thickness(railWidth, 0, 0, 0);
                if (VideoStageHost.Margin != stageMargin) VideoStageHost.Margin = stageMargin;
            }
            if (BottomBar != null)
            {
                var barMargin = new Thickness(
                    _bottomBarBaseMargin.Left + railWidth,
                    _bottomBarBaseMargin.Top,
                    _bottomBarBaseMargin.Right,
                    _bottomBarBaseMargin.Bottom);
                if (BottomBar.Margin != barMargin) BottomBar.Margin = barMargin;
            }
        }

        void SetScreenboxNavLabelsVisible(bool visible)
        {
            var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            var alignment = visible ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Center;
            foreach (var label in new[] { NavLblBrowse, NavLblEpg, NavLblChannels, NavLblVod, NavLblRecordings, NavLblSettings })
            {
                if (label != null && label.Visibility != visibility) label.Visibility = visibility;
            }
            foreach (var button in GetScreenboxNavButtons())
            {
                if (button != null && button.HorizontalContentAlignment != alignment)
                    button.HorizontalContentAlignment = alignment;
            }
        }

        System.Windows.Controls.Button[] GetScreenboxNavButtons() => new[]
        {
            NavBtnBrowse, NavBtnEpg, NavBtnChannels, NavBtnVod, NavBtnRecordings, NavBtnSettings
        };

        /// <summary>Mirrors the demo's aria-current="page" highlight for the last selected entry.</summary>
        void SetScreenboxNavActive(System.Windows.Controls.Button? active)
        {
            foreach (var button in GetScreenboxNavButtons())
            {
                if (button == null) continue;
                var tag = ReferenceEquals(button, active) ? "active" : null;
                if (!Equals(button.Tag, tag)) button.Tag = tag;
            }
        }

        private void ScreenboxNavToggle_Click(object sender, RoutedEventArgs e)
        {
            _screenboxNavOpen = !_screenboxNavOpen;
            ApplyResponsiveChrome(ActualWidth > 0 ? ActualWidth : Width);
        }

        // Navigation rail handlers reuse the existing entry points; no new business logic.
        private void ScreenboxNavBrowse_Click(object sender, RoutedEventArgs e)
        {
            SetScreenboxNavActive(NavBtnBrowse);
            BtnBrowse_Click(sender, e);
        }

        private void ScreenboxNavEpg_Click(object sender, RoutedEventArgs e)
        {
            SetScreenboxNavActive(NavBtnEpg);
            CbEpg.IsChecked = !(CbEpg.IsChecked == true);
            CbEpg_Click(sender, e);
        }

        private void ScreenboxNavChannels_Click(object sender, RoutedEventArgs e)
        {
            SetScreenboxNavActive(NavBtnChannels);
            CbDrawer.IsChecked = !(CbDrawer.IsChecked == true);
            CbDrawer_Click(sender, e);
        }

        private void ScreenboxNavVod_Click(object sender, RoutedEventArgs e)
        {
            SetScreenboxNavActive(NavBtnVod);
            BtnVodResourcesTop_Click(sender, e);
        }

        private void ScreenboxNavRecordings_Click(object sender, RoutedEventArgs e)
        {
            SetScreenboxNavActive(NavBtnRecordings);
            try
            {
                SetDrawerCollapsed(false);
                DrawerTabs.SelectedIndex = 3;
            }
            catch { }
        }

        private void ScreenboxNavSettings_Click(object sender, RoutedEventArgs e)
        {
            SetScreenboxNavActive(NavBtnSettings);
            OpenSettings();
        }

        // ----- Cinema dock auto-collapse (matches v3-cinema demo: 5s idle while playing) -----

        void WireCinemaDock()
        {
            if (_cinemaDockTimer == null)
            {
                _cinemaDockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _cinemaDockTimer.Tick += (_, _) => CollapseCinemaDock();
            }
            AddHandler(PreviewMouseMoveEvent, new System.Windows.Input.MouseEventHandler((_, _) => NotifyCinemaDockActivity()), true);
            AddHandler(PreviewMouseDownEvent, new System.Windows.Input.MouseButtonEventHandler((_, _) => NotifyCinemaDockActivity()), true);
            try
            {
                _shell.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(Architecture.Presentation.Mvvm.MainWindow.MainShellViewModel.PlaybackMode)
                        || e.PropertyName == nameof(Architecture.Presentation.Mvvm.MainWindow.MainShellViewModel.IsPaused)
                        || e.PropertyName == nameof(Architecture.Presentation.Mvvm.MainWindow.MainShellViewModel.IsMinimalMode))
                    {
                        ExpandCinemaDock();
                    }
                };
                _shell.WindowStateActions.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(Architecture.Presentation.Mvvm.MainWindow.MainWindowWindowStateActionsViewModel.IsFullscreen))
                        ExpandCinemaDock();
                };
            }
            catch { }
            UpdateCinemaDockTimer();
        }

        bool IsCinemaDockPlaybackActive()
        {
            try
            {
                return ResolveLayoutMode() == LayoutModeCatalog.Cinema
                    && !_shell.WindowStateActions.IsFullscreen
                    && !_shell.IsMinimalMode
                    && _shell.PlaybackMode != Architecture.Presentation.Mvvm.MainWindow.PlaybackMode.Stopped
                    && !_shell.IsPaused;
            }
            catch { return false; }
        }

        void NotifyCinemaDockActivity()
        {
            if (ResolveLayoutMode() != LayoutModeCatalog.Cinema) return;
            if (_cinemaDockCollapsed) ExpandCinemaDock();
            else UpdateCinemaDockTimer();
        }

        void UpdateCinemaDockTimer()
        {
            if (_cinemaDockTimer == null) return;
            _cinemaDockTimer.Stop();
            if (IsCinemaDockPlaybackActive()) _cinemaDockTimer.Start();
        }

        void ExpandCinemaDock()
        {
            if (ResolveLayoutMode() != LayoutModeCatalog.Cinema) return;
            if (_cinemaDockCollapsed)
            {
                _cinemaDockCollapsed = false;
                try
                {
                    if (BottomButtonRow != null && BottomButtonRow.Visibility != Visibility.Visible)
                        BottomButtonRow.Visibility = Visibility.Visible;
                    UpdateWindowedBarHeight();
                }
                catch { }
            }
            UpdateCinemaDockTimer();
        }

        void CollapseCinemaDock()
        {
            if (_cinemaDockCollapsed) return;
            if (!IsCinemaDockPlaybackActive()) return;
            // Never hide the controls while the pointer is resting on them.
            if (BottomBar != null && BottomBar.IsMouseOver)
            {
                UpdateCinemaDockTimer();
                return;
            }
            _cinemaDockCollapsed = true;
            try
            {
                if (BottomButtonRow != null) BottomButtonRow.Visibility = Visibility.Collapsed;
                UpdateWindowedBarHeight();
            }
            catch { }
        }
    }
}
