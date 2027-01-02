using System;
using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Architecture.Platform.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient
{
    public partial class MainWindow : Window
    {
        void ToggleFullscreen(bool on)
        {
            var ctx = new LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.FullscreenContext
            {
                MainWindow = this,
                SyncTimeshiftUi = () => { if (on || _shell.IsTimeshiftActive) _overlayManager.SyncTimeshiftUi(); },
                ResetOverlayForOwner = () => {
                    _overlayManager.ResetOverlayForOwner(
                        this,
                        _shell.WindowStateActions.IsFullscreen,
                        () => BtnPlayPause_Click(this, new RoutedEventArgs()),
                        () => BtnStop_Click(this, new RoutedEventArgs()),
                        () => BtnRew_Click(this, new RoutedEventArgs()),
                        () => BtnFwd_Click(this, new RoutedEventArgs()),
                        () => OpenSourceMenuAtOverlay()
                    );
                    if (!on) UpdateIconBrushes();
                },
                ShowFsOverlayNow = _overlayManager.ShowFsOverlayNow,
                TryArrowSeek = (dir) => _shell.ShortcutActions.SeekBySeconds(dir * 10),
                TogglePlayPause = () => BtnPlayPause_Click(this, new RoutedEventArgs()),
                PositionOverlay = () => { _overlayManager.PositionOverlay(); _overlayManager.PositionTopOverlay(); },
                ShowOverlayWithDelay = _overlayManager.ShowOverlayWithDelay,
                // The fullscreen panels stop above the floating bottom navigation bar.
                GetNavigationHeight = () => _overlayManager.BottomBarHeight,
                CollapsePanelColumns = CollapsePanelColumnsForFullscreen,
                RestorePanelColumns = RestorePanelColumnsForWindowed,
                CreateTopOverlay = () =>
                {
                    if (_shell.WindowStateActions.IsFullscreen)
                    {
                        try
                        {
                            if (_shell.WindowStateActions.TopOverlay != null)
                            {
                                _shell.WindowStateActions.TopOverlay.Close();
                                _shell.WindowStateActions.TopOverlay = null;
                            }
                        }
                        catch { }
                        var topOverlay = new TopOverlay();
                        topOverlay.Owner = this;
                        topOverlay.Topmost = Topmost;
                        _shell.WindowStateActions.TopOverlay = topOverlay;
                        LibmpvIptvClient.Diagnostics.Logger.Info("[Overlay] 创建全屏顶部栏");

                        _shell.OverlayBindingActions.BindTopOverlay(topOverlay, new TopOverlayBindingContext(
                            Minimize: () => BtnMin_Click(this, new RoutedEventArgs()),
                            MaximizeRestore: () => ToggleFullscreen(false),
                            CloseWindow: () => _shell.MenuActions.ExitApp(),
                            ExitApp: () => _shell.MenuActions.ExitApp(),
                            FullscreenToggle: () => ToggleFullscreen(false),
                            OpenFile: () => { ToggleFullscreen(false); _shell.MenuActions.OpenFile(); },
                            OpenUrl: () => { ToggleFullscreen(false); _shell.MenuActions.OpenUrl(); },
                            OpenSettings: () => OpenSettings(),
                            AddM3u: () => { ToggleFullscreen(false); _shell.MenuActions.AddM3uUrl(); },
                            AddM3uFile: () => { ToggleFullscreen(false); _shell.MenuActions.AddM3uFile(); },
                            LoadM3u: (src) => _shell.MenuActions.LoadM3u(src),
                            EditM3u: (src) => _shell.MenuActions.EditM3u(src),
                            FccChanged: (val) => _shell.MenuActions.ToggleFcc(val),
                            UdpChanged: (val) => _shell.MenuActions.ToggleUdp(val),
                            EpgToggled: (val) => _shell.MenuActions.ToggleEpg(val),
                            DrawerToggled: (val) => _shell.MenuActions.ToggleDrawer(val),
                            MinimalModeChanged: (val) => _shell.MenuActions.ToggleMinimalMode(val),
                            DeinterlaceChanged: (val) => _shell.MenuActions.ToggleDeinterlace(val),
                            TopmostChanged: (val) =>
                            {
                                Topmost = val;
                                _overlayManager.SyncOverlayWindowTopmost();
                            },
                            IsUdpEnabled: () => AppSettings.Current.EnableUdpOptimization,
                            IsTopmost: () => Topmost,
                            IsEpgVisible: () => CbEpg.IsChecked == true,
                            IsDrawerVisible: () => !_shell.IsDrawerCollapsed,
                            IsMinimalMode: () => _shell.IsMinimalMode,
                            GetCurrentAspectRatio: () => _shell.CurrentAspect,
                            RatioChanged: (val) => {
                                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 全屏顶部栏切换画面比例 ratio={val} channel={_shell.CurrentChannel?.Name ?? ""}");
                                _shell.CurrentAspect = val;
                                LibmpvIptvClient.Helpers.MenuBuilder.SetCurrentAspectRatio(val);
                                LibmpvIptvClient.Helpers.MenuBuilder.RefreshAllRatioChecks(val);
                                _shell.PlayerEngine?.SetAspectRatio(val);
                                _overlayManager.SetOverlayAspectRatio(val);
                            },
                            GetCurrentSpeed: () => _shell.PlaybackSpeed,
                            SpeedChanged: (sp) => {
                                if (!MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(_shell.PlaybackMode))
                                {
                                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Playback] 全屏顶部栏切换播放速度被忽略 reason=unsupported_mode mode={_shell.PlaybackMode} speed={sp}");
                                    return;
                                }
                                _shell.PlaybackSpeed = sp;
                                LibmpvIptvClient.Helpers.MenuBuilder.SetCurrentSpeed(sp);
                                LibmpvIptvClient.Helpers.MenuBuilder.RefreshAllSpeedChecks(sp);
                                try { _overlayManager.OverlayWpf?.SetSpeed(sp); } catch { }
                            },
                            ShortcutKeyPressed: (key, modifiers) => {
                                var action = _shell.ShortcutActions.ResolveAction(key, modifiers);
                                if (action != MainWindowShortcutAction.None)
                                {
                                    _shell.ShortcutActions.ExecuteAction(action);
                                    return true;
                                }
                                return false;
                            },
                            OpenUpdateFlow: () => _updateCoordinator?.OpenFromBadge(),
                            OpenBrowse: OpenBrowse,
                            OpenVod: () => { if (_shell.WindowStateActions.IsFullscreen) ToggleFullscreen(false); OpenVodResourcesFromToolbar(); },
                            OpenMultiScreen: (count) => OpenMultiScreen(count),
                            RealtimeSubtitleToggled: (val) => SetRealtimeSubtitleEnabled(val),
                            IsRealtimeSubtitleVisible: () => _realtimeSubtitleRunning
                        ));
                        try { _shell.WindowStateActions.TopOverlay.SyncWindowVisual(true, WindowState.Maximized, _shell.IsMinimalMode); } catch { }
                        SyncUpdateBadgeToTopOverlay();
                    }
                },
                SyncEpgVisibility = () =>
                {
                    bool isEpgOn = CbEpg.IsChecked == true;
                    if (isEpgOn)
                    {
                        EpgPanel.Visibility = Visibility.Visible;
                        EpgColumn.Width = new GridLength(320);
                    }
                    else
                    {
                        EpgPanel.Visibility = Visibility.Collapsed;
                        EpgColumn.Width = new GridLength(0);
                    }

                    if (!_shell.IsDrawerCollapsed)
                    {
                        DrawerPanel.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        DrawerPanel.Visibility = Visibility.Collapsed;
                    }
                },
                HandleShortcutKey = (key, modifiers) =>
                {
                    var action = _shell.ShortcutActions.ResolveAction(key, modifiers);
                    if (action != MainWindowShortcutAction.None)
                    {
                        _shell.ShortcutActions.ExecuteAction(action);
                        return true;
                    }
                    return false;
                }
            };

            // The playback / overlay timers keep running across the switch: the main window (and with it the
            // player host) is no longer hidden or rebuilt, so there is nothing to pause while fullscreen (I4).
            _shell.WindowStateActions.ToggleFullscreen(on, ctx);
            DispatchWindowFormChanged();
            ApplyOverlayBarsPalette();

            if (on)
            {
                // Panels that were already open before the switch keep showing: hand the drawer / EPG over
                // to their overlay windows once the fullscreen layout has been applied.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_shell.WindowStateActions.IsFullscreen) return;
                    try { if (CbEpg.IsChecked == true) ShowFullscreenEpg(); }
                    catch (Exception ex) { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Overlay] 全屏节目指南浮层打开失败 error={ex.GetType().Name} message={ex.Message}"); }
                    try { if (!_shell.IsDrawerCollapsed) ShowFullscreenDrawer(); }
                    catch (Exception ex) { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Overlay] 全屏频道列表浮层打开失败 error={ex.GetType().Name} message={ex.Message}"); }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }

            if (!on)
            {
                RestoreDrawerEpgLayoutForWindow();
                // Panels may have been toggled while fullscreen (they float there, so no column space
                // was reserved). Re-apply the windowed width so the playback area keeps the size the
                // user chose instead of shrinking into columns opened during fullscreen.
                try
                {
                    if (WindowState == WindowState.Normal) ApplyWindowWidthForPanels();
                }
                catch { }
                try { ApplyWindowHeightForVodPanel(true); } catch { }
                // 延迟刷新，等 layout 与渲染完成后再处理，且只在频道列表可见时刷新：
                // 退出全屏时同步刷新数千条频道会让窗口在恢复尺寸后卡住数百毫秒。
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { ApplyWindowHeightForVodPanel(true); } catch { }
                    if (DrawerPanel.Visibility == Visibility.Visible)
                    {
                        try { _shell.ApplyChannelFilter(); } catch { }
                        try { if (ListChannels != null) ListChannels.Items.Refresh(); } catch { }
                        try { if (ListGroups != null) ListGroups.Items.Refresh(); } catch { }
                    }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        /// <summary>
        /// The floating top / bottom bars always use the dark video-overlay palette, in both themes and in
        /// both layouts (fullscreen and the windowed minimal top bar), so the overlay background looks the
        /// same as dark mode. The windowed normal layout keeps its embedded bars on the active theme.
        /// </summary>
        void ApplyOverlayBarsPalette()
        {
            try { Helpers.FullscreenOverlayTheme.UseDarkPalette(_overlayManager.OverlayWpf, true); } catch { }
            try { Helpers.FullscreenOverlayTheme.UseDarkPalette(_shell.WindowStateActions.TopOverlay, true); } catch { }
        }

        void RestoreDrawerEpgLayoutForWindow()
        {
            if (_shell.WindowStateActions.IsFullscreen) return;
            try
            {
                Grid.SetRow(DrawerPanel, 1);
                Grid.SetColumn(DrawerPanel, 2);
                Grid.SetRowSpan(DrawerPanel, 3);
            }
            catch { }
            try
            {
                Grid.SetRow(EpgPanel, 1);
                Grid.SetColumn(EpgPanel, 0);
                Grid.SetRowSpan(EpgPanel, 3);
            }
            catch { }
        }

        /// <summary>Fullscreen means the video fills the whole window, so the (detached) drawer and EPG must
        /// not keep their columns reserved. The drawer column is data bound, so it is set through
        /// SetCurrentValue to keep the binding alive for the windowed layout.</summary>
        void CollapsePanelColumnsForFullscreen()
        {
            try { EpgColumn.Width = new GridLength(0); } catch { }
            try { DrawerColumn.SetCurrentValue(ColumnDefinition.WidthProperty, new GridLength(0)); } catch { }
        }

        /// <summary>Gives the drawer / EPG columns back to the windowed layout after leaving fullscreen.</summary>
        void RestorePanelColumnsForWindowed()
        {
            try { EpgColumn.Width = new GridLength(CbEpg.IsChecked == true ? 320 : 0); } catch { }
            try { DrawerColumn.SetCurrentValue(ColumnDefinition.WidthProperty, _shell.DrawerGridLength); } catch { }
        }

        void FsPanel_MouseWheel(object? sender, System.Windows.Forms.MouseEventArgs e)
        {
            _fullscreenInputManager?.FsPanel_MouseWheel(sender, e);
        }
        internal void ShowFullscreenDrawer()
        {
            _shell.WindowStateActions.ShowFullscreenDrawer(this, DrawerPanel, _shell.DrawerWidth);
        }
        internal void CloseFullscreenDrawer()
        {
            _shell.WindowStateActions.CloseFullscreenDrawer(this, DrawerPanel);
            if (!_shell.WindowStateActions.IsFullscreen)
            {
                DrawerPanel.ClearValue(UIElement.VisibilityProperty);
            }
        }

        internal void ShowFullscreenEpg()
        {
            _shell.WindowStateActions.ShowFullscreenEpg(this, EpgPanel);
        }

        internal void CloseFullscreenEpg()
        {
            _shell.WindowStateActions.CloseFullscreenEpg(this, EpgPanel);

            bool isEpgOn = CbEpg.IsChecked == true;
            if (isEpgOn)
            {
                EpgPanel.Visibility = Visibility.Visible;
                EpgColumn.Width = new GridLength(320);
            }
            else
            {
                EpgPanel.Visibility = Visibility.Collapsed;
                EpgColumn.Width = new GridLength(0);
            }
            if (!_shell.WindowStateActions.IsFullscreen)
            {
                EpgPanel.ClearValue(UIElement.VisibilityProperty);
            }
        }
        string SanitizeUrl(string input)
        {
            return _shell.SourceLoader.SanitizeUrl(input);
        }
        void ToggleDebugWindow()
        {
            try
            {
                if (_debug != null && _debug.IsVisible)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info("[App] 关闭调试窗口 action=toggle-debug");
                    _debug.Close();
                    return;
                }
                _debug = new DebugWindow();
                _debug.Owner = this;
                // Always-on-top: the VOD/fullscreen player or an external browser player must never
                // hide the debug log while the user is troubleshooting.
                _debug.Topmost = true;
                _debug.Show();
                LibmpvIptvClient.Diagnostics.Logger.Info("[App] 打开调试窗口 action=toggle-debug");
            }
            catch { }
        }
        void BtnDebug_Click(object sender, RoutedEventArgs e) => ToggleDebugWindow();
        internal void OpenDebugWindowFromManager() => BtnDebug_Click(this, new RoutedEventArgs());
        internal LibmpvIptvClient.Architecture.Presentation.View.MainWindowMenuManager? MenuManagerForManager => _menuManager;
        internal void AdjustVolumeByWheelFromManager(int delta) => AdjustVolumeByWheel(delta);
        internal void ShowOverlayWithDelayFromManager() => _overlayManager.ShowOverlayWithDelay();
        internal void ToggleFullscreenFromManager(bool on) => ToggleFullscreen(on);
        /// <summary>Toggles whichever way the window currently is: the video panel double click must leave
        /// fullscreen as well as enter it.</summary>
        internal void ToggleFullscreenSwitchFromManager() => ToggleFullscreen(!_shell.WindowStateActions.IsFullscreen);
        internal MpvInterop? PlayerInterop => _mpv;
        /// <summary>The windowed bar's meter, exposed to <see cref="Architecture.Presentation.View.MainWindowSeekInteractionManager"/>.</summary>
        internal TimeshiftTimeline TimelineWindowedForManager => TimelineWindowed;
        internal LibmpvIptvClient.Architecture.Presentation.View.MainWindowEpgManager? EpgManagerForManager => _epgManager;
        internal DateTime PlayStartTimeForManager { get => _playStartTime; set => _playStartTime = value; }
        internal bool FirstFrameLoggedForManager { get => _firstFrameLogged; set => _firstFrameLogged = value; }
    }
}
