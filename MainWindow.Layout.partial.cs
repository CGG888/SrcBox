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
        private System.Windows.Controls.Button? _wallActiveChip;
        private bool _cinemaEpgOpen;
        private bool _screenboxVodPageOpen;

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
                    // Screenbox player page: control bar floats over the bottom of the video stage.
                    System.Windows.Controls.Grid.SetRow(BottomBar, 1);
                    System.Windows.Controls.Grid.SetRowSpan(BottomBar, 1);
                    BottomBar.VerticalAlignment = VerticalAlignment.Bottom;
                    System.Windows.Controls.Panel.SetZIndex(BottomBar, 30);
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
                if (mode == LayoutModeCatalog.Screenbox)
                {
                    // Demo B title bar: hamburger + app name + centred search + window controls only.
                    foreach (var classicButton in new System.Windows.UIElement[] { BtnGatewayDiscovery, BtnBrowse, BtnVodResourcesTop, BtnPin, BtnWinFullscreen, BtnMinimalTop })
                        if (classicButton != null) classicButton.Visibility = Visibility.Collapsed;
                    if (ScreenboxGlobalSearch != null) ScreenboxGlobalSearch.Visibility = Visibility.Visible;
                    if (BtnAppTitle != null) BtnAppTitle.FontSize = 12;
                }
                if (mode == LayoutModeCatalog.Screenbox) SetScreenboxNavActive(NavBtnBrowse);
                if (mode == LayoutModeCatalog.Cinema) WireCinemaDock();
                ApplyResponsiveChrome(ActualWidth > 0 ? ActualWidth : Width);
                if (mode == LayoutModeCatalog.Screenbox && _shell.CurrentChannel == null)
                    ShowScreenboxShellPage("home");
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
            if (ScreenboxChannelWall != null)
            {
                var wallMargin = new Thickness(railWidth, 0, 0, 0);
                if (ScreenboxChannelWall.Margin != wallMargin) ScreenboxChannelWall.Margin = wallMargin;
            }
            if (ScreenboxEpgPage != null)
            {
                var epgMargin = new Thickness(railWidth, 0, 0, 0);
                if (ScreenboxEpgPage.Margin != epgMargin) ScreenboxEpgPage.Margin = epgMargin;
            }
            if (ScreenboxShellBody != null)
            {
                // Demo B: nav is a flush column; pages own their 28px page padding.
                var bodyMargin = new Thickness(railWidth, 0, 0, 0);
                if (ScreenboxShellBody.Margin != bodyMargin) ScreenboxShellBody.Margin = bodyMargin;
            }
        }

        void SetScreenboxNavLabelsVisible(bool visible)
        {
            var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            var alignment = visible ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Center;
            foreach (var label in new[] { NavLblBrowse, NavLblEpg, NavLblChannels, NavLblVod, NavLblRecordings, NavLblFavorites, NavLblHistory, NavLblSettings, NavLblAbout, NavCntChannels, NavCntRecordings })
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
            NavBtnBrowse, NavBtnEpg, NavBtnChannels, NavBtnVod, NavBtnRecordings, NavBtnFavorites, NavBtnHistory, NavBtnSettings, NavBtnAbout
        };

        /// <summary>Mirrors the demo's aria-current="page" highlight for the last selected entry.</summary>
        void SetScreenboxNavActive(System.Windows.Controls.Button? active)
        {
            foreach (var button in GetScreenboxNavButtons())
            {
                if (button == null) continue;
                var isActive = ReferenceEquals(button, active);
                var tag = isActive ? "active" : null;
                if (!Equals(button.Tag, tag)) button.Tag = tag;
                // Demo B: only the icon turns accent; the label keeps the primary text colour.
                if (button.Content is System.Windows.Controls.StackPanel sp && sp.Children.Count > 0
                    && sp.Children[0] is System.Windows.Controls.TextBlock icon)
                {
                    if (isActive) icon.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AccentBrush");
                    else icon.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextPrimaryBrush");
                }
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
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox)
            {
                ShowScreenboxShellPage("home");
                return;
            }
            HideBcModuleOverlays();
            SetScreenboxNavActive(NavBtnBrowse);
            BtnBrowse_Click(sender, e);
        }

        private void ScreenboxNavEpg_Click(object sender, RoutedEventArgs e)
        {
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox)
            {
                ShowScreenboxShellPage("guide");
                return;
            }
            SetScreenboxNavActive(NavBtnEpg);
            if (ResolveLayoutMode() == LayoutModeCatalog.Cinema)
            {
                HideBcModuleOverlays(keepEpg: true);
                ToggleCinemaEpgTimeline();
                return;
            }
            CbEpg.IsChecked = !(CbEpg.IsChecked == true);
            CbEpg_Click(sender, e);
        }

        private void ScreenboxNavChannels_Click(object sender, RoutedEventArgs e)
        {
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox)
            {
                ShowScreenboxShellPage("channels");
                return;
            }
            SetScreenboxNavActive(NavBtnChannels);
            CbDrawer.IsChecked = !(CbDrawer.IsChecked == true);
            CbDrawer_Click(sender, e);
        }

        private void ScreenboxNavVod_Click(object sender, RoutedEventArgs e)
        {
            SetScreenboxNavActive(NavBtnVod);
            var layout = ResolveLayoutMode();
            if (layout == LayoutModeCatalog.Screenbox || layout == LayoutModeCatalog.Cinema)
            {
                HideBcModuleOverlays(keepVod: true);
                ToggleScreenboxVodPage();
                return;
            }
            HideBcModuleOverlays();
            BtnVodResourcesTop_Click(sender, e);
        }

        private void ScreenboxNavRecordings_Click(object sender, RoutedEventArgs e)
        {
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox)
            {
                ShowScreenboxShellPage("recordings");
                return;
            }
            HideBcModuleOverlays();
            SetScreenboxNavActive(NavBtnRecordings);
            try
            {
                SetDrawerCollapsed(false);
                DrawerTabs.SelectedIndex = 3;
            }
            catch { }
        }

        private void ScreenboxNavFavorites_Click(object sender, RoutedEventArgs e)
        {
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox)
                ShowScreenboxShellPage("favorites");
        }

        private void ScreenboxNavHistory_Click(object sender, RoutedEventArgs e)
        {
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox)
                ShowScreenboxShellPage("history");
        }

        private void ScreenboxNavSettings_Click(object sender, RoutedEventArgs e)
        {
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox)
            {
                ShowScreenboxShellPage("settings");
                return;
            }
            HideBcModuleOverlays();
            SetScreenboxNavActive(NavBtnSettings);
            OpenSettings();
        }

        // ----- Screenbox full-page shell (NavigationView pages, demo v2) ---------------------

        void ShowScreenboxShellPage(string page)
        {
            if (ResolveLayoutMode() != LayoutModeCatalog.Screenbox) return;
            try
            {
                // Shell is the only visible B surface: close overlays/drawers that would stack above it.
                HideBcModuleOverlays();
                CloseScreenboxVodPage();
                if (CbEpg.IsChecked == true) { CbEpg.IsChecked = false; CbEpg_Click(CbEpg, new RoutedEventArgs()); }
                if (CbDrawer.IsChecked == true) { CbDrawer.IsChecked = false; CbDrawer_Click(CbDrawer, new RoutedEventArgs()); }

                ScreenboxShell.Visibility = Visibility.Visible;
                if (ScreenboxPlayerTopBar != null) ScreenboxPlayerTopBar.Visibility = Visibility.Collapsed;
                ScreenboxPageHome.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
                ScreenboxPageChannels.Visibility = page == "channels" ? Visibility.Visible : Visibility.Collapsed;
                ScreenboxPageGuide.Visibility = page == "guide" ? Visibility.Visible : Visibility.Collapsed;
                ScreenboxPageFavorites.Visibility = page == "favorites" ? Visibility.Visible : Visibility.Collapsed;
                ScreenboxPageHistory.Visibility = page == "history" ? Visibility.Visible : Visibility.Collapsed;
                ScreenboxPageRecordings.Visibility = page == "recordings" ? Visibility.Visible : Visibility.Collapsed;
                ScreenboxPageSettings.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
                if (ScreenboxPageAbout != null) ScreenboxPageAbout.Visibility = page == "about" ? Visibility.Visible : Visibility.Collapsed;

                var nav = page switch
                {
                    "home" => NavBtnBrowse,
                    "channels" => NavBtnChannels,
                    "guide" => NavBtnEpg,
                    "recordings" => NavBtnRecordings,
                    "favorites" => NavBtnFavorites,
                    "history" => NavBtnHistory,
                    "settings" => NavBtnSettings,
                    "about" => NavBtnAbout,
                    _ => NavBtnBrowse
                };
                SetScreenboxNavActive(nav);

                if (page == "home") RefreshScreenboxHomePage();
                else if (page == "guide") RefreshScreenboxShellEpg();
                else if (page == "channels") { try { _shell.UpdateGroups(); } catch { } }
            }
            catch { }
        }

        void HideScreenboxShell()
        {
            if (ScreenboxShell == null) return;
            if (ScreenboxShell.Visibility != Visibility.Collapsed)
                ScreenboxShell.Visibility = Visibility.Collapsed;
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox && ScreenboxPlayerTopBar != null
                && !_shell.IsMinimalMode && !_shell.WindowStateActions.IsFullscreen)
                ScreenboxPlayerTopBar.Visibility = Visibility.Visible;
        }

        void RefreshScreenboxHomePage()
        {
            try
            {
                var channels = _shell.Channels;
                var hero = _shell.CurrentChannel ?? (channels != null && channels.Count > 0 ? channels[0] : null);
                if (hero == null)
                {
                    ScreenboxHomeTitle.Text = ResxLocalizer.Get("EPG_NoData", "暂无频道");
                    ScreenboxHomeSub.Text = "";
                    ScreenboxHomeNow.Text = "";
                    ScreenboxHomeArt.Text = "";
                    ScreenboxHomePlayBtn.Tag = null;
                    return;
                }
                ScreenboxHomeArt.Text = string.IsNullOrEmpty(hero.Name) ? "" : hero.Name.Substring(0, Math.Min(1, hero.Name.Length));
                try { ImageExtensions.SetRemoteUrl(ScreenboxHomeLogo, hero.Logo ?? ""); } catch { }
                ScreenboxHomeTitle.Text = hero.Name ?? "";
                var group = string.IsNullOrWhiteSpace(hero.Group) ? "" : hero.Group + " · ";
                var prog = string.IsNullOrWhiteSpace(hero.CurrentProgramTitle) ? "" : hero.CurrentProgramTitle;
                ScreenboxHomeSub.Text = (group + prog).Trim(' ', '·');
                ScreenboxHomeNow.Text = ResxLocalizer.Get("EPG_Status_Live", "正在播出") + (prog.Length > 0 ? " · " + prog : "");
                ScreenboxHomePlayBtn.Tag = hero;
                var last = _shell.History != null && _shell.History.Count > 0 ? _shell.History[0] : null;
                ScreenboxHomeLastBtn.IsEnabled = last != null;
            }
            catch { }
        }

        void RefreshScreenboxShellEpg()
        {
            try
            {
                var ch = _shell.CurrentChannel;
                if (ScreenboxGuideSub != null)
                    ScreenboxGuideSub.Text = ch == null
                        ? ResxLocalizer.Get("EPG_NoData", "暂无节目数据")
                        : ch.Name + " · " + ResxLocalizer.Get("EPG_Title", "节目指南");
                if (ch != null) RefreshEpgList(ch);
                if (ScreenboxShellEpgList != null) ScreenboxShellEpgList.ItemsSource = ListEpg?.ItemsSource;
                if (ScreenboxGuideNow != null)
                {
                    var now = DateTime.Now;
                    var current = _shell.CurrentPlayingProgram ?? (ch == null ? null : _epgService?.GetCurrentProgram(ch.TvgId, ch.TvgName, ch.Name));
                    ScreenboxGuideNow.Text = ResxLocalizer.Get("EPG_Status_Live", "正在播出") + " " + now.ToString("HH:mm")
                        + (current != null && !string.IsNullOrEmpty(current.Title) ? " · " + current.Title : "");
                }
            }
            catch { }
        }

        private void ScreenboxHomePlay_Click(object sender, RoutedEventArgs e)
        {
            var ch = ScreenboxHomePlayBtn.Tag as Models.Channel
                     ?? _shell.CurrentChannel
                     ?? (_shell.Channels != null && _shell.Channels.Count > 0 ? _shell.Channels[0] : null);
            if (ch != null) PlayChannel(ch);
        }

        private void ScreenboxHomePlayLast_Click(object sender, RoutedEventArgs e)
        {
            var last = _shell.History != null && _shell.History.Count > 0 ? _shell.History[0] : null;
            if (last == null || _shell.Channels == null) return;
            var ch = _shell.Channels.FirstOrDefault(c => c != null && string.Equals(c.Name, last.Name, StringComparison.OrdinalIgnoreCase));
            if (ch != null) PlayChannel(ch);
        }

        private void ScreenboxHomeHistory_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe && fe.DataContext is Services.HistoryItem item && _shell.Channels != null)
                {
                    var ch = _shell.Channels.FirstOrDefault(c => c != null && string.Equals(c.Name, item.Name, StringComparison.OrdinalIgnoreCase));
                    if (ch != null) PlayChannel(ch);
                }
            }
            catch { }
        }

        private void ScreenboxSettingsPageOpen_Click(object sender, RoutedEventArgs e) => OpenSettings();

        private void ScreenboxSettingsTab_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag as string, out var tab))
                    OpenSettings(tab);
            }
            catch { }
        }

        private void ScreenboxNavAbout_Click(object sender, RoutedEventArgs e)
        {
            if (ResolveLayoutMode() == LayoutModeCatalog.Screenbox)
                ShowScreenboxShellPage("about");
        }

        private void ScreenboxGuidePickChannel_Click(object sender, RoutedEventArgs e)
            => ShowScreenboxShellPage("channels");

        private void ScreenboxGuideToday_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _shell.CurrentEpgDate = DateTime.Today;
                FilterEpgList();
                if (ScreenboxShellEpgList != null) ScreenboxShellEpgList.ItemsSource = ListEpg?.ItemsSource;
            }
            catch { }
        }

        private void ScreenboxSwitchPlaylist_Click(object sender, RoutedEventArgs e)
        {
            try { OpenSettings(4); } catch { }
        }

        private void ScreenboxPlayerBack_Click(object sender, RoutedEventArgs e) => ShowScreenboxShellPage("home");
        private void ScreenboxPlayerGuide_Click(object sender, RoutedEventArgs e) => ShowScreenboxShellPage("guide");
        private void ScreenboxPlayerChannels_Click(object sender, RoutedEventArgs e) => ShowScreenboxShellPage("channels");

        private void ScreenboxShellGroupChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button btn) return;
            var group = btn.CommandParameter as string;
            _shell.SelectedGroup = string.IsNullOrWhiteSpace(group) ? null : group;
            UpdateChipActive(btn, ScreenboxPageChannels);
        }

        static void UpdateChipActive(System.Windows.Controls.Button active, DependencyObject? root)
        {
            if (root == null) return;
            var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is System.Windows.Controls.Button b && b.CommandParameter != null)
                    b.Tag = ReferenceEquals(b, active) ? "active" : null;
                UpdateChipActive(active, child);
            }
        }

        // ----- Screenbox full-page channel card wall -----------------------------------------

        void HideBcModuleOverlays(bool keepEpg = false, bool keepDrawer = false, bool keepVod = false)
        {
            HideScreenboxChannelWall();
            if (!keepEpg)
            {
                HideScreenboxEpgPage();
                HideCinemaEpgTimeline();
            }
            if (!keepVod) CloseScreenboxVodPage();
        }

        // ----- Screenbox full-page EPG guide ------------------------------------------------

        void ToggleScreenboxEpgPage()
        {
            if (ScreenboxEpgPage.Visibility == Visibility.Visible) HideScreenboxEpgPage();
            else ShowScreenboxEpgPage();
        }

        void ShowScreenboxEpgPage()
        {
            if (ResolveLayoutMode() != LayoutModeCatalog.Screenbox) return;
            try
            {
                // Close the Classic EPG panel / drawer so the B page never stacks under them.
                if (CbEpg.IsChecked == true)
                {
                    CbEpg.IsChecked = false;
                    CbEpg_Click(CbEpg, new RoutedEventArgs());
                }
                if (CbDrawer.IsChecked == true)
                {
                    CbDrawer.IsChecked = false;
                    CbDrawer_Click(CbDrawer, new RoutedEventArgs());
                }
                ScreenboxEpgPage.Visibility = Visibility.Visible;
                RefreshScreenboxEpgPage();
            }
            catch { }
        }

        void HideScreenboxEpgPage()
        {
            if (ScreenboxEpgPage == null) return;
            if (ScreenboxEpgPage.Visibility != Visibility.Collapsed)
                ScreenboxEpgPage.Visibility = Visibility.Collapsed;
        }

        void RefreshScreenboxEpgPage()
        {
            try
            {
                var ch = _shell.CurrentChannel;
                if (ScreenboxEpgSub != null)
                    ScreenboxEpgSub.Text = ch == null
                        ? ResxLocalizer.Get("EPG_NoData", "暂无节目数据")
                        : ch.Name + " · " + ResxLocalizer.Get("EPG_Title", "节目指南");
                if (ch != null) RefreshEpgList(ch);
                if (ScreenboxEpgList != null) ScreenboxEpgList.ItemsSource = ListEpg?.ItemsSource;
                if (ScreenboxEpgNowText != null)
                {
                    var now = DateTime.Now;
                    var current = _shell.CurrentPlayingProgram ?? (ch == null ? null : _epgService?.GetCurrentProgram(ch.TvgId, ch.TvgName, ch.Name));
                    ScreenboxEpgNowText.Text = ResxLocalizer.Get("EPG_Status_Live", "正在播出") + " " + now.ToString("HH:mm")
                        + (current != null && !string.IsNullOrEmpty(current.Title) ? " · " + current.Title : "");
                }
            }
            catch { }
        }

        private void ScreenboxEpgPrev_Click(object sender, RoutedEventArgs e)
        {
            BtnPrevDay_Click(sender, e);
            if (ScreenboxEpgList != null) ScreenboxEpgList.ItemsSource = ListEpg?.ItemsSource;
        }

        private void ScreenboxEpgNext_Click(object sender, RoutedEventArgs e)
        {
            BtnNextDay_Click(sender, e);
            if (ScreenboxEpgList != null) ScreenboxEpgList.ItemsSource = ListEpg?.ItemsSource;
        }

        private void ScreenboxEpgClose_Click(object sender, RoutedEventArgs e) => HideScreenboxEpgPage();

        private void ScreenboxEpgList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                var source = e.OriginalSource as DependencyObject;
                while (source != null && source is not System.Windows.Controls.ListBoxItem)
                    source = System.Windows.Media.VisualTreeHelper.GetParent(source);
                if (source is System.Windows.Controls.ListBoxItem item && item.DataContext is Models.EpgProgram prog
                    && prog.IsReplayableSlot && _shell.CurrentChannel != null)
                {
                    _shell.ChannelPlaybackActions.PlayCatchup(_shell.CurrentChannel, prog);
                    e.Handled = true;
                }
            }
            catch { }
        }

        // ----- Screenbox full-page VOD (same page-opening pattern as the channel wall) -------

        void ToggleScreenboxVodPage()
        {
            if (_screenboxVodPageOpen) { CloseScreenboxVodPage(); return; }
            try
            {
                if (!_shell.VodDock.IsExpanded)
                {
                    OpenVodResourcesFromToolbar();
                    if (!_shell.VodDock.IsExpanded) return; // consent declined or entry unavailable
                }
                _screenboxVodPageOpen = true;
                ApplyScreenboxVodPageLayout(true);
            }
            catch { }
        }

        void CloseScreenboxVodPage()
        {
            if (!_screenboxVodPageOpen) return;
            _screenboxVodPageOpen = false;
            try
            {
                ApplyScreenboxVodPageLayout(false);
                if (_shell.VodDock.IsExpanded) _shell.VodDock.CloseDrawerCommand.Execute(null);
            }
            catch { }
        }

        void ApplyScreenboxVodPageLayout(bool page)
        {
            if (page)
            {
                if (CbEpg.IsChecked == true) { CbEpg.IsChecked = false; CbEpg_Click(CbEpg, new RoutedEventArgs()); }
                if (CbDrawer.IsChecked == true) { CbDrawer.IsChecked = false; CbDrawer_Click(CbDrawer, new RoutedEventArgs()); }
                HideScreenboxChannelWall();
                HideScreenboxEpgPage();
                var isCinema = ResolveLayoutMode() == LayoutModeCatalog.Cinema;
                Grid.SetRow(VodDockHost, 1);
                Grid.SetRowSpan(VodDockHost, 3);
                System.Windows.Controls.Panel.SetZIndex(VodDockHost, isCinema ? 34 : 36);
                if (isCinema)
                {
                    VodDockHost.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "CardBackgroundBrush");
                    VodDockHost.Margin = new Thickness(18, 58, 18, 18);
                }
                else
                {
                    VodDockHost.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "AppBackgroundBrush");
                    VodDockHost.Margin = new Thickness((ScreenboxNavRail?.Width ?? 0) + ScreenboxNavRail.Margin.Left + 28, 20, 28, 24);
                }
                VodDock.Height = double.NaN;
                VodDock.VerticalAlignment = VerticalAlignment.Stretch;
                VodDock.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            }
            else
            {
                Grid.SetRow(VodDockHost, 3);
                Grid.SetRowSpan(VodDockHost, 1);
                System.Windows.Controls.Panel.SetZIndex(VodDockHost, 0);
                VodDockHost.ClearValue(System.Windows.Controls.Panel.BackgroundProperty);
                var p = LayoutPanelRules.For(LayoutModeCatalog.Screenbox);
                VodDockHost.Margin = p?.VodDockMargin ?? new Thickness(12, 0, 12, 12);
                VodDock.ClearValue(FrameworkElement.HeightProperty);
                VodDock.VerticalAlignment = VerticalAlignment.Stretch;
            }
        }

        void ToggleScreenboxChannelWall()
        {
            if (ScreenboxChannelWall.Visibility == Visibility.Visible) HideScreenboxChannelWall();
            else ShowScreenboxChannelWall();
        }

        void ShowScreenboxChannelWall()
        {
            if (ResolveLayoutMode() != LayoutModeCatalog.Screenbox) return;
            try
            {
                // The wall shares FilteredChannels with the drawer; close the drawer/EPG so the two
                // channel surfaces never stack on top of each other.
                if (CbEpg.IsChecked == true)
                {
                    CbEpg.IsChecked = false;
                    CbEpg_Click(CbEpg, new RoutedEventArgs());
                }
                if (CbDrawer.IsChecked == true)
                {
                    CbDrawer.IsChecked = false;
                    CbDrawer_Click(CbDrawer, new RoutedEventArgs());
                }
                ScreenboxChannelWall.Visibility = Visibility.Visible;
                SyncChannelListSelection(_shell.CurrentChannel);
            }
            catch { }
        }

        void HideScreenboxChannelWall()
        {
            if (ScreenboxChannelWall == null) return;
            if (ScreenboxChannelWall.Visibility != Visibility.Collapsed)
                ScreenboxChannelWall.Visibility = Visibility.Collapsed;
        }

        private void ScreenboxWallClose_Click(object sender, RoutedEventArgs e) => HideScreenboxChannelWall();

        private void ScreenboxGroupChip_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is not System.Windows.Controls.Button btn) return;
                var group = btn.CommandParameter as string;
                _shell.SelectedGroup = string.IsNullOrWhiteSpace(group) ? null : group;
                if (_wallActiveChip != null) _wallActiveChip.Tag = null;
                btn.Tag = "active";
                _wallActiveChip = btn;
                if (ScreenboxChannelWallList != null) ScreenboxChannelWallList.ScrollIntoView(ScreenboxChannelWallList.Items.Count > 0 ? ScreenboxChannelWallList.Items[0] : null);
            }
            catch { }
        }

        // ----- Cinema horizontal multi-channel EPG timeline ---------------------------------

        void ToggleCinemaEpgTimeline()
        {
            if (_cinemaEpgOpen) HideCinemaEpgTimeline();
            else ShowCinemaEpgTimeline();
        }

        void ShowCinemaEpgTimeline()
        {
            if (ResolveLayoutMode() != LayoutModeCatalog.Cinema) return;
            try
            {
                _cinemaEpgOpen = true;
                CinemaEpgTimelineHost.Visibility = Visibility.Visible;
                if (CbEpg != null) CbEpg.IsChecked = true;
                BuildCinemaEpgTimeline();
            }
            catch { }
        }

        void HideCinemaEpgTimeline()
        {
            if (CinemaEpgTimelineHost == null) return;
            if (!_cinemaEpgOpen && CinemaEpgTimelineHost.Visibility == Visibility.Collapsed) return;
            _cinemaEpgOpen = false;
            CinemaEpgTimelineHost.Visibility = Visibility.Collapsed;
            try { if (CbEpg != null && CbEpg.IsChecked == true) CbEpg.IsChecked = false; } catch { }
        }

        private void CinemaEpgClose_Click(object sender, RoutedEventArgs e) => HideCinemaEpgTimeline();

        void BuildCinemaEpgTimeline()
        {
            if (CinemaEpgGrid == null) return;
            var grid = CinemaEpgGrid;
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();

            var channels = _shell.Channels?.ToList() ?? new System.Collections.Generic.List<Models.Channel>();
            if (CinemaEpgSub != null)
                CinemaEpgSub.Text = string.Format(LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_CountAll", "共 {0} 个频道"), channels.Count);

            const double laneWidth = 116;
            const double pxPerMinute = 3.2; // demo: 30 minutes = 96px
            var now = DateTime.Now;
            var start = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddMinutes(-(now.Minute % 30)).AddHours(-2);
            var end = start.AddHours(6);
            var totalMinutes = (end - start).TotalMinutes;
            var trackWidth = totalMinutes * pxPerMinute;

            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(laneWidth) });
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(trackWidth) });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(34) });

            // Ruler ticks every 30 minutes (demo .ruler .tick).
            for (var t = 0; t <= totalMinutes; t += 30)
            {
                var tick = new System.Windows.Controls.TextBlock
                {
                    Text = start.AddMinutes(t).ToString("HH:mm"),
                    FontSize = 11,
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                    Margin = new Thickness(t * pxPerMinute + 8, 8, 0, 0)
                };
                System.Windows.Controls.Grid.SetRow(tick, 0);
                System.Windows.Controls.Grid.SetColumn(tick, 1);
                tick.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                grid.Children.Add(tick);
            }

            var rowIndex = 1;
            foreach (var channel in channels)
            {
                if (channel == null) continue;
                grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(58) });
                var row = rowIndex++;

                // Sticky-looking channel lane label.
                var lane = new System.Windows.Controls.Border
                {
                    BorderBrush = (System.Windows.Media.Brush)FindResource("DividerBrush"),
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Background = System.Windows.Media.Brushes.Transparent
                };
                var laneContent = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 6, 0)
                };
                var mark = new System.Windows.Controls.Border
                {
                    Width = 30,
                    Height = 24,
                    CornerRadius = new CornerRadius(6),
                    Background = (System.Windows.Media.Brush)FindResource("ButtonHoverBackgroundBrush"),
                    Margin = new Thickness(0, 0, 8, 0)
                };
                var markText = new System.Windows.Controls.TextBlock
                {
                    Text = string.IsNullOrEmpty(channel.Name) ? "" : channel.Name.Substring(0, Math.Min(1, channel.Name.Length)),
                    FontSize = 10,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                mark.Child = markText;
                var name = new System.Windows.Controls.TextBlock
                {
                    Text = channel.Name ?? "",
                    FontSize = 12,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 58
                };
                laneContent.Children.Add(mark);
                laneContent.Children.Add(name);
                lane.Child = laneContent;
                System.Windows.Controls.Grid.SetRow(lane, row);
                System.Windows.Controls.Grid.SetColumn(lane, 0);
                grid.Children.Add(lane);

                var track = new System.Windows.Controls.Canvas
                {
                    Background = System.Windows.Media.Brushes.Transparent,
                    ClipToBounds = true
                };
                System.Windows.Controls.Grid.SetRow(track, row);
                System.Windows.Controls.Grid.SetColumn(track, 1);
                grid.Children.Add(track);

                var rowLine = new System.Windows.Controls.Border
                {
                    BorderBrush = (System.Windows.Media.Brush)FindResource("DividerBrush"),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    IsHitTestVisible = false
                };
                System.Windows.Controls.Grid.SetRow(rowLine, row);
                System.Windows.Controls.Grid.SetColumn(rowLine, 0);
                System.Windows.Controls.Grid.SetColumnSpan(rowLine, 2);
                grid.Children.Add(rowLine);

                System.Collections.Generic.List<Models.EpgProgram> programs;
                try { programs = _epgService?.GetPrograms(channel.TvgId, channel.TvgName, channel.Name) ?? new System.Collections.Generic.List<Models.EpgProgram>(); }
                catch { programs = new System.Collections.Generic.List<Models.EpgProgram>(); }
                foreach (var prog in programs)
                {
                    if (prog == null || prog.End <= start || prog.Start >= end) continue;
                    var from = prog.Start < start ? start : prog.Start;
                    var to = prog.End > end ? end : prog.End;
                    var left = (from - start).TotalMinutes * pxPerMinute;
                    var width = Math.Max(28, (to - from).TotalMinutes * pxPerMinute - 6);
                    var isLive = prog.TimeState == Models.EpgProgramTimeState.Live;
                    var block = new System.Windows.Controls.Button
                    {
                        Width = width,
                        Height = 46,
                        Padding = new Thickness(8, 4, 8, 4),
                        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                        VerticalContentAlignment = VerticalAlignment.Center,
                        Background = (System.Windows.Media.Brush)FindResource(isLive ? "AccentSubtleBrush" : "CardBackgroundBrush"),
                        BorderBrush = (System.Windows.Media.Brush)FindResource(isLive ? "AccentBrush" : "DividerBrush"),
                        BorderThickness = new Thickness(1),
                        Cursor = System.Windows.Input.Cursors.Hand,
                        ToolTip = prog.Title
                    };
                    block.Template = BuildTimelineBlockTemplate();
                    var content = new System.Windows.Controls.StackPanel();
                    content.Children.Add(new System.Windows.Controls.TextBlock
                    {
                        Text = prog.Title ?? "",
                        FontSize = 12,
                        Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    content.Children.Add(new System.Windows.Controls.TextBlock
                    {
                        Text = prog.Start.ToString("HH:mm") + "-" + prog.End.ToString("HH:mm"),
                        FontSize = 10,
                        FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                        Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    block.Content = content;
                    var capturedChannel = channel;
                    var capturedProgram = prog;
                    block.Click += (_, _) => OnCinemaEpgBlockClick(capturedChannel, capturedProgram);
                    System.Windows.Controls.Canvas.SetLeft(block, left);
                    System.Windows.Controls.Canvas.SetTop(block, 6);
                    track.Children.Add(block);
                }
            }

            // Live "now" line across every lane (demo .nowline).
            var nowLine = new System.Windows.Controls.Border
            {
                Width = 2,
                Background = (System.Windows.Media.Brush)FindResource("StatusLiveBrush"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                IsHitTestVisible = false,
                Margin = new Thickness((now - start).TotalMinutes * pxPerMinute, 0, 0, 0)
            };
            System.Windows.Controls.Grid.SetRow(nowLine, 0);
            System.Windows.Controls.Grid.SetRowSpan(nowLine, grid.RowDefinitions.Count);
            System.Windows.Controls.Grid.SetColumn(nowLine, 1);
            grid.Children.Add(nowLine);
        }

        static System.Windows.Controls.ControlTemplate BuildTimelineBlockTemplate()
        {
            var template = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Button));
            var border = new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.Border));
            border.Name = "Bd";
            border.SetValue(System.Windows.Controls.Border.BackgroundProperty, new System.Windows.TemplateBindingExtension(System.Windows.Controls.Control.BackgroundProperty));
            border.SetValue(System.Windows.Controls.Border.BorderBrushProperty, new System.Windows.TemplateBindingExtension(System.Windows.Controls.Border.BorderBrushProperty));
            border.SetValue(System.Windows.Controls.Border.BorderThicknessProperty, new System.Windows.TemplateBindingExtension(System.Windows.Controls.Border.BorderThicknessProperty));
            border.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new System.Windows.CornerRadius(6));
            border.SetValue(System.Windows.FrameworkElement.MarginProperty, new Thickness(0));
            var presenter = new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.ContentPresenter));
            presenter.SetValue(System.Windows.Controls.ContentPresenter.ContentProperty, new System.Windows.TemplateBindingExtension(System.Windows.Controls.ContentControl.ContentProperty));
            presenter.SetValue(System.Windows.FrameworkElement.MarginProperty, new System.Windows.TemplateBindingExtension(System.Windows.Controls.Control.PaddingProperty));
            presenter.SetValue(System.Windows.FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Left);
            presenter.SetValue(System.Windows.FrameworkElement.VerticalAlignmentProperty, System.Windows.VerticalAlignment.Center);
            border.AppendChild(presenter);
            template.VisualTree = border;
            return template;
        }

        void OnCinemaEpgBlockClick(Models.Channel channel, Models.EpgProgram program)
        {
            try
            {
                if (channel == null || program == null) return;
                if (program.TimeState == Models.EpgProgramTimeState.Replayable && _shell.CurrentChannel != null)
                {
                    _shell.ChannelPlaybackActions.PlayCatchup(_shell.CurrentChannel, program);
                    return;
                }
                PlayChannel(channel);
            }
            catch { }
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
