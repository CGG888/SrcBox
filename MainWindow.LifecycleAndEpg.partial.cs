using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Presentation.View;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient
{
    public partial class MainWindow : Window
    {
        /// <summary>Stops every timer this window owns. A closed window used to keep ticking while the
        /// process stayed alive for another window (e.g. the settings dialog).</summary>
        void StopAllTimers()
        {
            try { _timer?.Stop(); } catch { }
            try { _epgTimer?.Stop(); } catch { }
            try { _minimalToolbarHideTimer?.Stop(); } catch { }
            try { _minimalPointerWatchTimer?.Stop(); } catch { }
        }

        /// <summary>
        /// Player teardown for application exit: stop the timers first, drop the shell's engine reference
        /// and null the interop object. Disposing without nulling left a live object whose handle was
        /// already zero, so late timer ticks and WebRemote callbacks could still call into mpv.
        /// </summary>
        void ShutdownPlaybackForExit()
        {
            // Flush the VOD resume position before the player engine and timers are torn down.
            try { SaveVodProgressOnExit(); } catch { }
            StopAllTimers();
            try { _shell.DetachPlayerEngine(); } catch { }
            try { _mpv?.Dispose(); } catch { }
            _mpv = null;
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // Save the final minute for every close path; the window may still minimise to the tray
            // below, in which case playback keeps running and later writes simply supersede this one.
            try { SaveVodProgressOnExit(); } catch { }
            try { StopBrowseBlocking(); } catch { }
            try
            {
                var closeMode = AppSettings.Current.CloseMode;
                if (!string.IsNullOrEmpty(closeMode))
                {
                    if (closeMode == "exit")
                    {
                        try { ShutdownPlaybackForExit(); } catch { }
                        System.Windows.Application.Current.Shutdown();
                        return;
                    }
                    else if (closeMode == "minimize_to_tray")
                    {
                        e.Cancel = true;
                        try { if (_shell.WindowStateActions.IsFullscreen) ToggleFullscreen(false); } catch { }
                        Hide();
                        return;
                    }
                }

                if (AppSettings.Current.ConfirmOnClose)
                {
                    e.Cancel = true;
                    var title = LibmpvIptvClient.Helpers.Localizer.S("CloseConfirm_Title", "关闭确认");
                    var label = LibmpvIptvClient.Helpers.Localizer.S("CloseConfirm_Label", "选择操作：");
                    var yesLine = LibmpvIptvClient.Helpers.Localizer.S("CloseConfirm_LineYes", "是：退出软件");
                    var noLine = LibmpvIptvClient.Helpers.Localizer.S("CloseConfirm_LineNo", "否：最小化到系统托盘");
                    var msg = label + Environment.NewLine + Environment.NewLine + yesLine + Environment.NewLine + noLine;
                    var (r, remember) = ModernMessageBox.ShowWithRemember(this, msg, title, MessageBoxButton.YesNo);
                    if (r.HasValue && r.Value == true)
                    {
                        if (remember)
                        {
                            AppSettings.Current.CloseMode = "exit";
                            AppSettings.Current.Save();
                        }
                        try { ShutdownPlaybackForExit(); } catch { }
                        System.Windows.Application.Current.Shutdown();
                        return;
                    }
                    else if (r.HasValue && r.Value == false)
                    {
                        if (remember)
                        {
                            AppSettings.Current.CloseMode = "minimize_to_tray";
                            AppSettings.Current.Save();
                        }
                        try { if (_shell.WindowStateActions.IsFullscreen) ToggleFullscreen(false); } catch { }
                        Hide();
                        return;
                    }
                    return;
                }
            }
            catch { }
            base.OnClosing(e);
        }
        [DllImport("dwmapi.dll", PreserveSig = true)]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        internal void EnableDarkTitleBarFromManager() => TryEnableDarkTitleBar();
        void TryEnableDarkTitleBar()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int value = 1;
                DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int));
                DwmSetWindowAttribute(hwnd, 19, ref value, sizeof(int));
            }
            catch { }
        }

        void Timer_Tick(object? sender, EventArgs e)
        {
            _playbackTickManager?.Timer_Tick(sender, e);
        }

        void ListHistory_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            _historyManager?.ListHistory_MouseDoubleClick(sender, e);
        }
        void HistoryDeleteOne_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
        {
            _historyManager?.HistoryDeleteOne_Executed(sender, e);
        }
        void HistoryDeleteOne_CanExecute(object sender, System.Windows.Input.CanExecuteRoutedEventArgs e)
        {
            _historyManager?.HistoryDeleteOne_CanExecute(sender, e);
        }
        void BtnHistoryDelete_Click(object sender, RoutedEventArgs e)
        {
            _historyManager?.BtnHistoryDelete_Click(sender, e);
        }
        void BtnHistoryClear_Click(object sender, RoutedEventArgs e)
        {
            _historyManager?.BtnHistoryClear_Click(sender, e);
        }

        void BtnSpeed_Click(object sender, RoutedEventArgs e)
        {
            _menuManager?.BtnSpeed_Click(sender, e);
        }

        void BtnMute_Click(object sender, RoutedEventArgs e)
        {
            _shell.IsMuted = !_shell.IsMuted;
        }
        void UpdatePlayPauseIcon()
        {
            try
            {
                if (TaskbarItemInfo != null)
                {
                    TaskbarItemInfo.ProgressState = _shell.IsPaused
                        ? System.Windows.Shell.TaskbarItemProgressState.Paused
                        : System.Windows.Shell.TaskbarItemProgressState.Normal;
                }
            }
            catch { }
        }
        internal void UpdatePlayPauseIconFromManager() => UpdatePlayPauseIcon();

        internal void OpenSettings(int tabIndex = 0)
        {
            _settingsManager?.OpenSettings(tabIndex);
        }

        /// <summary>Coordinator used by the title-bar dot and the settings "check updates" action.</summary>
        internal UpdateFlowCoordinator? UpdateCoordinator => _updateCoordinator;

        /// <summary>Called after settings saved a different update channel: clear cached state and re-check.</summary>
        internal void HandleUpdateChannelChanged() => _updateCoordinator?.OnSavedChannelChanged();

        internal void ShowShortcuts()
        {
            var wnd = new ShortcutsWindow { Owner = this };
            wnd.ShowDialog();
        }

        internal Rect GetVideoAreaRect()
        {
            try
            {
                return new Rect(VideoHost.PointToScreen(new System.Windows.Point(0, 0)), new System.Windows.Size(VideoHost.ActualWidth, VideoHost.ActualHeight));
            }
            catch
            {
                return new Rect(Left, Top, ActualWidth, ActualHeight);
            }
        }

        internal void ShowShortcutsDialogIfNeeded()
        {
            if (!AppSettings.Current.SkipShortcutsDialog)
            {
                ShowShortcuts();
            }
        }

        internal void ApplyDecoder(string decoder)
        {
            AppSettings.Current.Decoder = decoder;
            AppSettings.Current.Save();
            try { Diagnostics.Logger.Info($"[Decoder] 设置已更改: {decoder}"); } catch { }
            try
            {
                if (PlayerInterop != null)
                {
                    PlayerInterop.SetSettings(AppSettings.Current);
                    PlayerInterop.SetHwdec(decoder);
                }
            }
            catch { }
            MenuBuilder.RefreshAllDecoderChecks(decoder);
        }

        internal void SetDrawerCollapsed(bool collapsed)
        {
            // Minimal mode shows the playback area only: the drawer can be collapsed but not opened.
            if (!collapsed && !Helpers.PanelWindowLayout.CanOpenPanels(_shell.IsMinimalMode))
            {
                try { if (CbDrawer != null) CbDrawer.IsChecked = false; } catch { }
                return;
            }

            if (_shell.IsDrawerCollapsed == collapsed) return;
            _shell.IsDrawerCollapsed = collapsed;
            // The VOD drawer owns the column while it is open; the channel list waits underneath.
            DrawerPanel.Visibility = (collapsed || IsVodDrawerVisible) ? Visibility.Collapsed : Visibility.Visible;
            ApplyWindowWidthForPanels();
            if (!collapsed)
            {
                try { _shell.ApplyChannelFilter(); } catch { }
                try { ListChannels.Items.Refresh(); } catch { }
                try { ListGroups.Items.Refresh(); } catch { }
            }
        }

        /// <summary>
        /// Sizes the window so the video area keeps <see cref="_baseWindowWidth"/> and the panels are
        /// added on top. The applied width is remembered so a resize handler cannot mistake this for a
        /// user resize -- deriving the base from the current flags after the fact used to add the
        /// drawer width again on every open/close cycle.
        /// </summary>
        void ApplyWindowWidthForPanels()
        {
            // Minimal mode is sized by ApplyMinimalMode (playback area only); toggling a panel there
            // must not widen the window.
            if (_shell.IsMinimalMode) return;

            // Fullscreen keeps the window at screen size; the detached drawer / EPG must not reserve any
            // column space there either, so re-assert the collapsed columns instead of resizing.
            if (_shell.WindowStateActions.IsFullscreen)
            {
                CollapsePanelColumnsForFullscreen();
                return;
            }

            _panelAppliedWidth = Helpers.PanelWindowLayout.WindowWidth(
                _baseWindowWidth,
                _shell.IsDrawerCollapsed,
                _shell.DrawerWidth,
                CbEpg.IsChecked == true,
                IsVodDrawerVisible);
            Width = _panelAppliedWidth;
        }

        /// <summary>
        /// Applies the window width for the current panel state. Used when the panel flag is changed
        /// by code that has no reference to this window (e.g. the app menu), so the window follows the
        /// panel just like the toolbar button does.
        /// </summary>
        internal void ApplyPanelWidthFromManager() => ApplyWindowWidthForPanels();

        /// <summary>
        /// Reopens the channel list / EPG panels exactly as they were when the app was closed and
        /// re-applies the window width, so the playback area keeps its remembered size.
        /// </summary>
        void RestorePanelState()
        {
            try
            {
                var s = AppSettings.Current;
                if (s == null) return;

                // Establish the base width before touching the panel flags: the shell sync re-applies
                // the window width on every IsDrawerCollapsed change, so the base must already be right.
                if (!_geometryRestored)
                {
                    // No remembered size: keep the designed window width as the playback area.
                    _baseWindowWidth = Helpers.PanelWindowLayout.BaseWidthFromWindow(
                        Width, _shell.IsDrawerCollapsed, _shell.DrawerWidth, CbEpg.IsChecked == true, IsVodDrawerVisible);
                }

                var showDrawer = s.ShowChannelList;
                _shell.IsDrawerCollapsed = !showDrawer;
                DrawerPanel.Visibility = showDrawer ? Visibility.Visible : Visibility.Collapsed;

                var showEpg = s.ShowEpgPanel;
                CbEpg.IsChecked = showEpg;
                EpgColumn.Width = new GridLength(showEpg ? Helpers.PanelWindowLayout.EpgWidth : 0);
                EpgPanel.Visibility = showEpg ? Visibility.Visible : Visibility.Collapsed;
                try { _overlayManager.OverlayWpf?.SetEpgVisible(showEpg); } catch { }

                ApplyWindowWidthForPanels();
            }
            catch { }
        }
        void BtnDrawerCollapse_Click(object sender, RoutedEventArgs e)
        {
            try { SetDrawerCollapsed(true); } catch { }
        }

        /// <summary>
        /// Restores the saved main-window geometry (issue #40). Runs from the constructor, before
        /// the window is shown, so WindowStartupLocation=CenterScreen cannot override it.
        /// </summary>
        void RestoreWindowGeometry()
        {
            try
            {
                var s = AppSettings.Current;
                if (s == null || !s.RememberWindowGeometry) return;

                // WindowWidth stores the video area width; the panels are added on top of it, so the
                // playback area always comes back at the size the user chose.
                if (s.WindowWidth is >= 640 and <= 10000)
                {
                    _baseWindowWidth = s.WindowWidth.Value;
                    _geometryRestored = true;
                    ApplyWindowWidthForPanels();
                }

                if (s.WindowHeight is >= 480 and <= 10000) Height = s.WindowHeight.Value;

                if (s.WindowLeft.HasValue && s.WindowTop.HasValue &&
                    IsGeometryVisible(s.WindowLeft.Value, s.WindowTop.Value, Width, Height))
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = s.WindowLeft.Value;
                    Top = s.WindowTop.Value;
                }

                if (s.WindowMaximized) WindowState = WindowState.Maximized;
            }
            catch { }
        }

        /// <summary>True while the restored rectangle still overlaps a screen (monitor unplug guard).</summary>
        static bool IsGeometryVisible(double left, double top, double width, double height)
        {
            try
            {
                var rect = new System.Windows.Rect(left, top, width, height);
                rect.Intersect(new System.Windows.Rect(
                    SystemParameters.VirtualScreenLeft,
                    SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth,
                    SystemParameters.VirtualScreenHeight));
                return rect.Width >= 200 && rect.Height >= 100;
            }
            catch { return false; }
        }

        void SaveWindowGeometry()
        {
            try
            {
                var s = AppSettings.Current;
                if (s == null || !s.RememberWindowGeometry) return;
                // Minimal mode must not overwrite the normal geometry, but its own (user resized) size is
                // a preference too: remember it separately so reopening minimal mode keeps that size.
                if (_shell.IsMinimalMode)
                {
                    RememberMinimalWindowSize();
                    return;
                }

                // Fullscreen takes over the whole screen: persisting that rectangle as the user's window
                // geometry would make the next launch come back screen-sized. Write what the window had
                // before fullscreen was entered instead.
                if (_shell.WindowStateActions.IsFullscreen)
                {
                    var restore = _shell.WindowStateActions.FullscreenRestoreState;
                    if (restore == null) return;
                    if (restore.Width < 200 || restore.Height < 150) return;

                    s.WindowLeft = restore.Left;
                    s.WindowTop = restore.Top;
                    s.WindowWidth = _baseWindowWidth >= 640 ? _baseWindowWidth : Math.Max(640, restore.Width);
                    s.WindowHeight = !double.IsNaN(_baseWindowHeight) && _baseWindowHeight >= 150
                        ? _baseWindowHeight
                        : Math.Max(150, restore.Height - _vodDockExtraHeight);
                    s.WindowMaximized = restore.State == WindowState.Maximized;
                    s.Save();
                    return;
                }

                var bounds = WindowState == WindowState.Normal
                    ? new System.Windows.Rect(Left, Top, Width, Height)
                    : RestoreBounds;
                if (bounds.IsEmpty || bounds.Width < 200 || bounds.Height < 150) return;

                s.WindowLeft = bounds.Left;
                s.WindowTop = bounds.Top;
                // Persist the video area width, not the composite window width: whether a panel
                // happened to be open at exit must not change the next launch.
                s.WindowWidth = _baseWindowWidth >= 640 ? _baseWindowWidth : Math.Max(640, bounds.Width);
                s.WindowHeight = !double.IsNaN(_baseWindowHeight) && _baseWindowHeight >= 150
                    ? _baseWindowHeight
                    : bounds.Height;
                s.WindowMaximized = WindowState == WindowState.Maximized;
                s.Save();
            }
            catch { }
        }

        /// <summary>Stores the current minimal-mode window size (playback area only).</summary>
        void RememberMinimalWindowSize()
        {
            try
            {
                var s = AppSettings.Current;
                if (s == null || !s.RememberWindowGeometry) return;
                var bounds = WindowState == WindowState.Normal
                    ? new System.Windows.Rect(Left, Top, Width, Height)
                    : RestoreBounds;
                if (bounds.IsEmpty || bounds.Width < 200 || bounds.Height < 150) return;
                s.MinimalWindowWidth = bounds.Width;
                s.MinimalWindowHeight = bounds.Height;
                s.Save();
            }
            catch { }
        }

        /// <summary>The picture ratio remembered for a channel, falling back to the last global pick.</summary>
        string AspectRatioForChannel(Channel channel)
        {
            try
            {
                if (_userDataStore == null) return "default";
                var stored = channel == null
                    ? null
                    : _userDataStore.GetAspectRatio(UserDataStore.ComputeChannelKey(channel));
                if (!string.IsNullOrWhiteSpace(stored)) return stored;

                // No per-channel memory (new channel, or the playlist key changed between sessions):
                // keep the ratio the user picked last instead of snapping back to "default".
                var global = _userDataStore.GetGlobalAspectRatio();
                return string.IsNullOrWhiteSpace(global) ? "default" : global;
            }
            catch { return "default"; }
        }

        void OnPlaybackStartingForAspect(Channel channel)
        {
            try { ApplyAspectRatio(AspectRatioForChannel(channel)); } catch { }
        }

        /// <summary>
        /// Applies a picture ratio to every surface that shows it (mpv, app menu, overlays). The
        /// per-channel persistence itself lives in <c>MainShellViewModel.CurrentAspect</c>, so the
        /// existing user-facing ratio callbacks keep working unchanged.
        /// </summary>
        void ApplyAspectRatio(string ratio)
        {
            if (string.IsNullOrWhiteSpace(ratio)) ratio = "default";
            if (!string.Equals(_shell.CurrentAspect, ratio, StringComparison.OrdinalIgnoreCase))
            {
                _shell.CurrentAspect = ratio;
            }
            MenuBuilder.SetCurrentAspectRatio(ratio);
            MenuBuilder.RefreshAllRatioChecks(ratio);
            try { _shell.PlayerEngine?.SetAspectRatio(ratio); } catch { }
            try { _overlayManager.SetOverlayAspectRatio(ratio); } catch { }
        }

        /// <summary>
        /// Keeps the drawer/EPG expansion base in sync when the user resizes the window, so toggling
        /// a panel does not snap back to a stale width.
        /// </summary>
        void OnWindowSizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
        {
            try
            {
                if (WindowState != WindowState.Normal) return;
                if (_shell.WindowStateActions.IsFullscreen || _shell.IsMinimalMode) return;

                TrackUserHeightResize();

                // Ignore the width we applied for the panel layout: only a real user resize may
                // redefine the base (video area) width.
                if (!Helpers.PanelWindowLayout.IsUserResize(Width, _panelAppliedWidth)) return;

                var baseWidth = Helpers.PanelWindowLayout.BaseWidthFromWindow(
                    Width, _shell.IsDrawerCollapsed, _shell.DrawerWidth, CbEpg.IsChecked == true, IsVodDrawerVisible);
                if (baseWidth >= Helpers.PanelWindowLayout.MinBaseWidth) _baseWindowWidth = baseWidth;
            }
            catch { }
        }

        void OnClosed(object? sender, EventArgs e)
        {
            try
            {
                try { CloseRealtimeSubtitle(); } catch { }
                try { SaveVodProgressOnExit(); } catch { }
                try { StopBrowseBlocking(); } catch { }
                SaveWindowGeometry();
                _overlayManager.Close();
                SourceHealthService.Instance.Stop();
                try { _recordingManager?.Close(); } catch { }
                if (_mpv != null)
                {
                    _mpv.Dispose();
                    _mpv = null;
                }
                App.LanguageChanged -= OnLanguageChanged;
                App.ThemeChanged -= OnThemeChanged;
                try { ReminderListWindow.RemindersChanged -= _epgRemindersChangedHandler; } catch { }
                StopAllTimers();
                try
                {
                    if (_minimalToolbarPanel != null && VideoPanel != null)
                    {
                        VideoPanel.Controls.Remove(_minimalToolbarPanel);
                    }
                }
                catch { }
                try { _minimalBtnFullscreen?.Dispose(); } catch { }
                try { _minimalBtnWindow?.Dispose(); } catch { }
                try { _minimalBtnClose?.Dispose(); } catch { }
                try { _minimalToolbarPanel?.Dispose(); } catch { }
                _minimalBtnFullscreen = null;
                _minimalBtnWindow = null;
                _minimalBtnClose = null;
                _minimalToolbarPanel = null;
            }
            catch { }
        }
        void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            if (_mpv == null) return;
            var url = "https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8";
            _mpv.LoadFile(url);
        }

        void TxtSearch_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
        }
        void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            try { _shell.SearchText = ""; } catch { }
        }

        void CbM3uList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isRefreshingM3uList) return;
            if (sender is System.Windows.Controls.ComboBox cb && cb.SelectedItem is M3uSource src)
            {
                if (cb.Name == nameof(CbM3uList))
                    _shell.MenuActions.LoadM3u(src);
            }
        }

        void TxtSearchGroups_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
        }

        void BtnClearSearchGroups_Click(object sender, RoutedEventArgs e)
        {
            try { _shell.SearchText = ""; } catch { }
        }

        void BtnChannelsRefreshGroups_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var selected = AppSettings.Current.SavedSources?.FirstOrDefault(s => s.IsSelected);
                if (selected != null)
                {
                    // Drawer refresh refresh is an explicit user request: bypass the M3U cache TTL,
                    // otherwise an updated playlist looks unchanged for up to M3uCacheTtlHours.
                    _ = _shell.ForceRefreshChannels(selected.Url);
                }
                else
                {
                    _shell.ApplyChannelFilter();
                }
            }
            catch { }
        }

        void ListGroups_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (sender is System.Windows.Controls.ListBox list && list.SelectedItem is LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.ChannelGroupItem item)
            {
                _shell.SelectedGroup = item.Name;
            }
            else
            {
                _shell.SelectedGroup = null;
            }
        }

        private string? _activeGroupForMove;

        private void GroupSelectIndicator_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is System.Windows.Controls.Button btn && btn.Tag is string groupName)
                {
                    _activeGroupForMove = groupName;
                    UpdateGroupSelectionIndicators();
                }
            }
            catch { }
        }

        private void GroupHeader_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            try
            {
                if (sender is System.Windows.Controls.TextBlock tb && tb.DataContext is LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.ChannelGroupItem item)
                {
                    _activeGroupForMove = item.Name;
                    UpdateGroupSelectionIndicators();
                }
            }
            catch { }
        }

        private void GroupExpander_Expanded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is System.Windows.Controls.Expander expander && expander.DataContext is LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.ChannelGroupItem item)
                {
                    _activeGroupForMove = item.Name;
                    UpdateGroupSelectionIndicators();
                }
            }
            catch { }
        }

        private void UpdateGroupSelectionIndicators()
        {
            try
            {
                if (ListGroups?.Items == null) return;
                foreach (var item in ListGroups.Items)
                {
                    if (item is LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.ChannelGroupItem group)
                    {
                        var container = ListGroups.ItemContainerGenerator.ContainerFromItem(item) as System.Windows.Controls.ContentPresenter;
                        if (container != null)
                        {
                            var expander = FindVisualChild<System.Windows.Controls.Expander>(container);
                            if (expander?.Header is System.Windows.Controls.DockPanel dock)
                            {
                                foreach (var child in dock.Children)
                                {
                                    if (child is System.Windows.Controls.Button btn && btn.Tag != null)
                                    {
                                        bool isSelected = btn.Tag.ToString() == _activeGroupForMove;
                                        btn.Foreground = isSelected
                                            ? (System.Windows.Media.Brush)FindResource("AccentBrush")
                                            : (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static T? FindVisualChild<T>(System.Windows.DependencyObject parent) where T : System.Windows.DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T result) return result;
                if (FindVisualChild<T>(child) is T found) return found;
            }
            return null;
        }

        private void BtnMoveGroupUp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var groupName = _activeGroupForMove ?? _shell.ChannelGroups?.FirstOrDefault()?.Name;
                if (!string.IsNullOrEmpty(groupName))
                {
                    MoveGroup(groupName, -1);
                }
            }
            catch { }
        }

        private void BtnMoveGroupDown_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var groupName = _activeGroupForMove ?? _shell.ChannelGroups?.FirstOrDefault()?.Name;
                if (!string.IsNullOrEmpty(groupName))
                {
                    MoveGroup(groupName, 1);
                }
            }
            catch { }
        }

        private void MoveGroup(string groupName, int direction)
        {
            try
            {
                var sourceUrl = _shell.CurrentSourceUrl;
                var bySource = AppSettings.Current.ChannelGroupOrderBySource;
                // Read per-source order (copy to avoid mutating persisted ref directly)
                List<string> order;
                if (!string.IsNullOrEmpty(sourceUrl) && bySource != null
                    && bySource.TryGetValue(sourceUrl, out var perSource) && perSource != null)
                    order = new List<string>(perSource);
                else
                    order = AppSettings.Current.ChannelGroupOrder?.ToList() ?? new List<string>();

                int idx = order.IndexOf(groupName);
                if (idx < 0)
                {
                    order = _shell.ChannelGroups?.Select(g => g.Name).ToList() ?? new List<string>();
                    idx = order.IndexOf(groupName);
                }
                if (idx < 0) return;

                int newIdx = idx + direction;
                if (newIdx < 0 || newIdx >= order.Count) return;

                order.RemoveAt(idx);
                order.Insert(newIdx, groupName);

                // Write back per-source (null source → legacy field, keeps old behavior)
                if (!string.IsNullOrEmpty(sourceUrl))
                {
                    AppSettings.Current.ChannelGroupOrderBySource ??= new Dictionary<string, List<string>>();
                    AppSettings.Current.ChannelGroupOrderBySource[sourceUrl] = order;
                }
                else
                {
                    AppSettings.Current.ChannelGroupOrder = order;
                }
                AppSettings.Current.Save();
                _shell.UpdateGroups();
            }
            catch { }
        }

        void OnPreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            try
            {
                // Clicks on the row's own buttons (favourite star) must not count as a channel click.
                if (IsClickOnInteractiveControl(e.OriginalSource as System.Windows.DependencyObject)) return;

                var clicked = sender is System.Windows.FrameworkElement fe && fe.DataContext is Channel rowCh ? rowCh : null;
                var mode = AppSettings.Current.ChannelSwitchClick;
                var ch = _shell.ChannelInteractionActions.ResolveClickChannel(e.ClickCount, clicked, mode);
                if (ch != null)
                {
                    // Single-click mode: clicking the channel that is already playing must not reload it.
                    if (mode == ChannelSwitchClickMode.SingleClick && ReferenceEquals(ch, _shell.CurrentChannel)) return;
                    // Move the card frame right away: this handler marks the preview mouse-down handled, so the
                    // ListBox never gets to select the clicked row by itself (that is why single click used to
                    // leave the frame behind). The CurrentChannel sync covers the remaining play paths.
                    SyncChannelListSelection(ch);
                    PlayChannel(ch);
                    e.Handled = true;
                }
            }
            catch { }
        }

        /// <summary>True when the click landed on a control inside the row that handles the click itself
        /// (favourite star, editable field): switching the channel then would steal that interaction.</summary>
        static bool IsClickOnInteractiveControl(System.Windows.DependencyObject? source)
        {
            while (source != null)
            {
                if (source is System.Windows.Controls.Primitives.ButtonBase) return true;
                if (source is System.Windows.Controls.Primitives.TextBoxBase) return true;
                if (source is System.Windows.Controls.ComboBox) return true;
                if (source is System.Windows.Controls.Primitives.ScrollBar) return true;
                source = System.Windows.Media.VisualTreeHelper.GetParent(source);
            }
            return false;
        }
        void ToggleFavorite_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe && fe.DataContext is Channel ch)
                {
                    try
                    {
                        _shell.ChannelInteractionActions.ToggleFavorite(
                            ch,
                            c => UserDataStore.ComputeKey(c),
                            (key, favorite) => _userDataStore.SetFavorite(key, favorite));
                    }
                    catch { }
                    _shell.UpdateFavorites();
                }
            }
            catch { }
        }
        void PlayChannel(Channel ch)
        {
            if (_mpv == null || ch == null) return;
            Behaviors.ChannelPreviewBehavior.CloseActivePopupIfAny();
            _shell.ChannelPlaybackActions.PlayChannel(ch, ListEpg.ItemsSource as IEnumerable<EpgProgram>);
        }

        /// <summary>
        /// Mirrors the playing channel into the drawer's channel lists so the selected card frame follows it.
        /// Single-click mode marks the preview mouse-down handled before the ListBox can select the clicked
        /// row, so the frame used to stay on the previously selected channel; double-click selected on its
        /// first click. Syncing on the CurrentChannel change covers both gestures and every other play path.
        /// </summary>
        void SyncChannelListSelection(Channel? channel)
        {
            try
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.BeginInvoke(new Action(() => SyncChannelListSelection(channel)));
                    return;
                }
                ChannelListSelection.Sync(ListChannels, channel);
                ChannelListSelection.Sync(ListFavorites, channel);
            }
            catch { }
        }
        void UpdateEpgDisplay()
        {
            _epgManager?.UpdateEpgDisplay();
        }
        void SyncEpgReminderList()
        {
            _epgManager?.SyncEpgReminderList();
        }
        internal void CbEpg_Click(object sender, RoutedEventArgs e)
        {
            var show = _shell.ViewToggleActions.ResolveEpgVisible(CbEpg.IsChecked);

            // Minimal mode shows the playback area only: the EPG cannot be opened there.
            if (show && !_shell.WindowStateActions.IsFullscreen &&
                !Helpers.PanelWindowLayout.CanOpenPanels(_shell.IsMinimalMode))
            {
                CbEpg.IsChecked = false;
                return;
            }

            if (_shell.WindowStateActions.IsFullscreen && _epgManager == null)
            {
                // Defensive: the manager is created together with the window, so this only guards an
                // init-order regression. The overlay still opens, it just cannot refresh the list.
                if (show) ShowFullscreenEpg();
                else CloseFullscreenEpg();
                return;
            }

            // Windowed mode has to widen the panel column first; in fullscreen the panel lives in its
            // own overlay window. Both cases then go through the manager, which owns the program-list
            // refresh - bypassing it left an EPG opened for the first time while fullscreen with no data.
            if (!_shell.WindowStateActions.IsFullscreen) ApplyWindowWidthForPanels();
            _epgManager?.CbEpg_Click(sender, e);
        }
        void BtnEpgCollapse_Click(object sender, RoutedEventArgs e)
        {
            _epgManager?.BtnEpgCollapse_Click(sender, e);
        }
        private class EpgDateItem
        {
            public DateTime Date { get; set; }
            public string Label { get; set; } = "";
        }

        void RefreshEpgList(Channel ch)
        {
            _epgManager?.RefreshEpgList(ch);
        }
        void RefreshEpgList(Channel ch, DateTime focusTime)
        {
            _epgManager?.RefreshEpgList(ch, focusTime);
        }

        void UpdateEpgDateUI()
        {
            _epgManager?.UpdateEpgDateUI();
        }

        void BtnPrevDay_Click(object sender, RoutedEventArgs e)
        {
            _epgManager?.BtnPrevDay_Click(sender, e);
        }

        void BtnNextDay_Click(object sender, RoutedEventArgs e)
        {
            _epgManager?.BtnNextDay_Click(sender, e);
        }

        void FilterEpgList()
        {
            _epgManager?.FilterEpgList();
        }
        void ListEpg_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            _epgManager?.ListEpg_PreviewMouseLeftButtonDown(sender, e);
        }
        void EpgMenu_Remind_Click(object sender, RoutedEventArgs e)
        {
            _epgManager?.EpgMenu_Remind_Click(sender, e);
        }
        void EpgRemindButton_Click(object sender, RoutedEventArgs e)
        {
            _epgManager?.EpgRemindButton_Click(sender, e);
        }
        public Rect GetVideoScreenRect()
        {
            try
            {
                FrameworkElement anchor = VideoHost ?? (FrameworkElement)this;
                double w = anchor.ActualWidth;
                double h = anchor.ActualHeight;
                if (w < 50 || h < 50)
                {
                    var winTopLeft = this.PointToScreen(new System.Windows.Point(0, 0));
                    var dpiw = VisualTreeHelper.GetDpi(this);
                    double wl = winTopLeft.X / dpiw.DpiScaleX;
                    double wt = winTopLeft.Y / dpiw.DpiScaleY;
                    double ww = this.ActualWidth > 0 ? this.ActualWidth : this.Width;
                    double wh = this.ActualHeight > 0 ? this.ActualHeight : this.Height;
                    return new Rect(wl, wt, ww, wh);
                }
                var topLeft = anchor.PointToScreen(new System.Windows.Point(0, 0));
                var dpi = VisualTreeHelper.GetDpi(this);
                double left = topLeft.X / dpi.DpiScaleX;
                double top = topLeft.Y / dpi.DpiScaleY;
                return new Rect(left, top, w, h);
            }
            catch
            {
                var winTopLeft = this.PointToScreen(new System.Windows.Point(0, 0));
                var dpi = VisualTreeHelper.GetDpi(this);
                double wl = winTopLeft.X / dpi.DpiScaleX;
                double wt = winTopLeft.Y / dpi.DpiScaleY;
                double ww = this.ActualWidth > 0 ? this.ActualWidth : this.Width;
                double wh = this.ActualHeight > 0 ? this.ActualHeight : this.Height;
                return new Rect(wl, wt, ww, wh);
            }
        }

        public void JumpToChannelByIdOrName(string id, string name)
        {
            _shell.ChannelPlaybackActions.JumpToChannelByIdOrName(id, name);
        }

        void AllChannel_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            try
            {
                if (sender is System.Windows.FrameworkElement fe && fe.DataContext is Channel ch)
                {
                    _shell.ChannelPlaybackActions.PlayChannel(ch, ListEpg.ItemsSource as IEnumerable<EpgProgram>);
                }
            }
            catch { }
        }
        List<Source> BuildSourcesForChannel(Channel ch)
        {
            return _shell.SourceLoader.BuildSourcesForChannel(ch, _shell.Channels);
        }
        void BtnRealtimeSubtitle_Click(object sender, RoutedEventArgs e)
        {
            SetRealtimeSubtitleEnabled(BtnRealtimeSubtitle.IsChecked == true);
        }
        void BtnSources_Click(object sender, RoutedEventArgs e)
        {
            _menuManager?.BtnSources_Click(sender, e);
        }
        void BtnRatio_Click(object sender, RoutedEventArgs e)
        {
            _menuManager?.BtnRatio_Click(sender, e);
        }
        void OpenSourceMenuAtButton(System.Windows.Controls.Primitives.ToggleButton target)
        {
            _menuManager?.OpenSourceMenuAtButton(target);
        }
        void OpenSourceMenuAtOverlay()
        {
            _menuManager?.OpenSourceMenuAtOverlay();
        }

        public void HandleScheduledRecordingTrigger(Services.ScheduledRecordingTriggerArgs e)
        {
            try
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[Recording] 收到预约录制触发 reminderId={e.ReminderId} action={e.Action} chId={e.ChannelId} ch={e.ChannelName} program={e.ProgramTitle} start={e.ScheduledStart:yyyy-MM-dd HH:mm:ss} end={e.ScheduledEnd:yyyy-MM-dd HH:mm:ss} recordMode={e.RecordMode ?? ""} durationMin={e.RecordDurationMin}"); } catch { }
                var exactMatch = _shell.Channels.FirstOrDefault(c =>
                    string.Equals(c.Id, e.ChannelId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.Name, e.ChannelName, StringComparison.OrdinalIgnoreCase));

                var channel = exactMatch ?? _shell.Channels.FirstOrDefault(c =>
                    string.Equals(c.TvgId, e.ChannelId, StringComparison.OrdinalIgnoreCase));

                if (channel == null)
                {
                    try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] 预约录制触发暂未处理：未找到频道，保持待重试 reminderId={e.ReminderId} action={e.Action} chId={e.ChannelId} ch={e.ChannelName} program={e.ProgramTitle} channels={_shell.Channels?.Count ?? 0}"); } catch { }
                    return;
                }

                var channelName = (exactMatch != null || !string.IsNullOrEmpty(e.ChannelName))
                    ? channel.Name
                    : e.ChannelName;

                // Use custom duration if set, otherwise use EPG scheduled end time
                var scheduledEnd = e.RecordDurationMin.HasValue
                    ? e.ScheduledStart.AddMinutes(e.RecordDurationMin.Value)
                    : e.ScheduledEnd;
                var info = new Models.ScheduledRecordingInfo
                {
                    ReminderId = e.ReminderId,
                    ChannelId = channel.Id,
                    ChannelName = channelName,
                    ChannelLogo = channel.Logo ?? "",
                    ProgramTitle = e.ProgramTitle,
                    ScheduledStart = e.ScheduledStart,
                    ScheduledEnd = scheduledEnd,
                    ScheduledDurationMin = e.RecordDurationMin ?? (int)(e.ScheduledEnd - e.ScheduledStart).TotalMinutes
                };

                if (e.Action == "record_front")
                {
                    if (!ScheduledRecordingManager.Instance.CanStartFrontRecording())
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] 前台录制触发被拒绝：已有前台录制占用 reminderId={e.ReminderId} ch={channel.Name} program={e.ProgramTitle} reason=front_recording_busy"); } catch { }
                        e.Reject("front_recording_busy");
                        return;
                    }
                    try { LibmpvIptvClient.Diagnostics.Logger.Info($"[Recording] 已接受前台录制触发 reminderId={e.ReminderId} ch={channel.Name} program={e.ProgramTitle} start={e.ScheduledStart:yyyy-MM-dd HH:mm:ss} end={scheduledEnd:yyyy-MM-dd HH:mm:ss} durationMin={e.RecordDurationMin}"); } catch { }
                    ScheduledRecordingManager.Instance.Add(info);
                    var previousPlaybackPath = "";
                    var previousPlaybackUrl = _shell.CurrentUrl ?? "";
                    try { previousPlaybackPath = _shell.PlayerEngine?.GetPropertyString("path") ?? ""; } catch { }
                    JumpToChannelByIdOrName(channel.Id, channel.Name);
                    var samePlaybackRequest = string.Equals(previousPlaybackUrl, _shell.CurrentUrl ?? "", StringComparison.OrdinalIgnoreCase);
                    _recordingManager?.StartScheduledFrontRecording(info, channel, previousPlaybackPath, requirePlaybackPathChange: !samePlaybackRequest);
                    e.Accept();
                }
                else if (e.Action == "record_back")
                {
                    // Independent background recording does a plain HTTP GET without an owner
                    // credential. Protected gateway channels must not bypass authentication.
                    if (GatewayPlaybackPolicy.IsProtectedChannel(channel))
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] 后台录制触发被拒绝：受保护网关频道 reminderId={e.ReminderId} ch={channel.Name} program={e.ProgramTitle} reason=protected_gateway"); } catch { }
                        try { Services.ToastService.ShowSimple(Services.ToastKind.RecordStop, channel.Name, "受保护的 rtp2httpd 网关源不支持后台录制"); } catch { }
                        e.Reject("protected_gateway");
                        return;
                    }
                    if (!ScheduledRecordingManager.Instance.CanStartBackRecording())
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] 后台录制触发被拒绝：并发已达上限 reminderId={e.ReminderId} ch={channel.Name} program={e.ProgramTitle} active={ScheduledRecordingManager.Instance.ActiveBackRecordingCount} max={ScheduledRecordingManager.Instance.MaxBackgroundRecordings} reason=back_recording_limit"); } catch { }
                        e.Reject("back_recording_limit");
                        return;
                    }
                    var source = SelectBestSource(channel.Sources);
                    if (source == null)
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] 后台录制触发被拒绝：没有可用源 reminderId={e.ReminderId} ch={channel.Name} program={e.ProgramTitle} sources={channel.Sources?.Count ?? 0} reason=no_source"); } catch { }
                        e.Reject("no_source");
                        return;
                    }
                    info.FilePath = ResolveScheduledRecordingPath(channel, info);
                    try { LibmpvIptvClient.Diagnostics.Logger.Info($"[Recording] 已接受后台录制触发 reminderId={e.ReminderId} ch={channel.Name} program={e.ProgramTitle} start={e.ScheduledStart:yyyy-MM-dd HH:mm:ss} end={scheduledEnd:yyyy-MM-dd HH:mm:ss} durationMin={e.RecordDurationMin} file={info.FilePath} sourceUrl={source.Url}"); } catch { }
                    ScheduledRecordingManager.Instance.Add(info);
                    var sourceUrl = source.Url;
                    var instance = ScheduledRecordingManager.Instance.StartBackRecording(info, (id, url, duration) =>
                    {
                        return new Services.BackgroundRecordingInstance(id, sourceUrl, info.FilePath!, duration);
                    });
                    if (instance == null)
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] 后台录制启动失败：并发上限或预约时间已过 reminderId={e.ReminderId} ch={channel.Name} program={e.ProgramTitle} file={info.FilePath} reason=back_recording_limit"); } catch { }
                        e.Reject("back_recording_limit");
                    }
                    else
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[Recording] 后台录制实例已启动 id={instance} reminderId={e.ReminderId} ch={channel.Name} file={info.FilePath}"); } catch { }
                        e.Accept();
                    }
                }
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Recording] 预约录制触发处理异常 reminderId={e.ReminderId} action={e.Action} ch={e.ChannelName} program={e.ProgramTitle} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        private string ResolveScheduledRecordingPath(Models.Channel channel, Models.ScheduledRecordingInfo info)
        {
            try
            {
                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var safeChannel = (channel.Name ?? "unknown").Replace(":", "_").Replace("/", "_").Replace("\\", "_");
                var dir = Path.Combine(baseDir, "recordings", safeChannel);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var startStr = info.ScheduledStart.ToString("yyyyMMdd_HHmmss");
                var endStr = info.ScheduledEnd.ToString("yyyyMMdd_HHmmss");
                var safeTitle = (info.ProgramTitle ?? "rec").Replace(":", "_").Replace("/", "_").Replace("\\", "_").Trim();
                var name = $"{startStr}_{endStr}_{safeTitle}.ts";
                return Path.Combine(dir, name).Replace("\\", "/");
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] 解析预约录制路径失败 ch={channel.Name} program={info.ProgramTitle} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                return "";
            }
        }

        private Source? SelectBestSource(System.Collections.Generic.List<Source> sources)
        {
            if (sources == null || sources.Count == 0) return null;
            return sources.OrderByDescending(s => s.Priority)
                          .ThenByDescending(s => (s.Quality?.Height ?? 0) * 100 + (s.Quality?.Bitrate ?? 0))
                          .FirstOrDefault();
        }
    }
}
