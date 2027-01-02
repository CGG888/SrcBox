using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowMenuManager
    {
        private readonly MainWindow _window;
        private readonly MainShellViewModel _shell;
        private readonly MainWindowOverlayManager _overlayManager;

        public MainWindowMenuManager(MainWindow window, MainShellViewModel shell, MainWindowOverlayManager overlayManager)
        {
            _window = window;
            _shell = shell;
            _overlayManager = overlayManager;
        }

        public void BtnAppTitle_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var cm = CreateAppMenu();
                LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 打开应用标题菜单 items={cm.Items.Count}");
                _window.BtnAppTitle.ContextMenu = cm;
                _window.BtnAppTitle.ContextMenu.PlacementTarget = _window.BtnAppTitle;
                _window.BtnAppTitle.ContextMenu.IsOpen = true;
            }
            catch { }
        }

        public ContextMenu CreateAppMenu()
        {
            MenuBuilder.SetSpeedCallback((speed) =>
            {
                if (!MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(_shell.PlaybackMode))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Playback] 菜单切换播放速度被忽略 reason=unsupported_mode mode={_shell.PlaybackMode} speed={speed}");
                    return;
                }
                _shell.PlaybackSpeed = speed;
                MenuBuilder.SetCurrentSpeed(speed);
                MenuBuilder.RefreshAllSpeedChecks(speed);
                if (_overlayManager.OverlayWpf != null)
                {
                    _overlayManager.OverlayWpf.SetSpeed(speed);
                }
                else
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playback] 菜单选择播放速度时浮层未创建，仅更新主窗口 speed={speed}");
                }
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playback] 菜单选择播放速度 speed={speed} mode={_shell.PlaybackMode}");
            });

            MenuBuilder.SetRatioCallback((val) =>
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 菜单切换画面比例 ratio={val} channel={_shell.CurrentChannel?.Name ?? ""} mode={_shell.PlaybackMode}");
                _shell.CurrentAspect = val;
                MenuBuilder.SetCurrentAspectRatio(val);
                MenuBuilder.RefreshAllRatioChecks(val);
                _shell.PlayerEngine?.SetAspectRatio(val);
            });

            MenuBuilder.SetSubtitleCallbacks(
                () => LibmpvIptvClient.Services.SubtitleTrackService.Read(_shell.PlayerEngine),
                id => LibmpvIptvClient.Services.SubtitleTrackService.Select(_shell.PlayerEngine, id));

            MenuBuilder.SetRecToggleCallback((start) =>
            {
                _window.Dispatcher.Invoke(() =>
                {
                    var btn = _window.BtnRecordNow;
                    if (btn != null)
                    {
                        btn.IsChecked = start;
                        btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    }
                });
            });

            MenuBuilder.SetRecListCallback(() =>
            {
                _window.Dispatcher.Invoke(() =>
                {
                    _window.SetDrawerCollapsed(false);
                    _window.DrawerTabs.SelectedIndex = 3;
                });
            });

            MenuBuilder.SetRecSettingsCallback((tabIndex) =>
            {
                _window.Dispatcher.Invoke(() => OpenSettings(tabIndex));
            });

            MenuBuilder.SetSwitchSourceCallback(() =>
            {
                _shell.MenuActions.SwitchSourceCycle(true);
            });

            MenuBuilder.SetQualityCallbacks(
                () => _window.GetVodQualityMenuItems(),
                index => _window.SwitchVodQuality(index));

            MenuBuilder.SetCurrentAspectRatio(_shell.CurrentAspect);
            MenuBuilder.SetCurrentSpeed(_shell.PlaybackSpeed);
            MenuBuilder.SetCurrentDecoder(AppSettings.Current.Decoder);
            MenuBuilder.SetDecoderCallback((decoder) =>
            {
                _window.Dispatcher.Invoke(() =>
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 切换解码器 decoder={decoder}");
                    AppSettings.Current.Decoder = decoder;
                    AppSettings.Current.Save();
                    try { _window.ApplyDecoder(decoder); } catch { }
                });
            });
            MenuBuilder.SetSpeedEnabled(_shell.IsSpeedEnabled);
            return MenuBuilder.BuildMainMenu(
                openFile: () => _shell.MenuActions.OpenFile(),
                openUrl: () => _shell.MenuActions.OpenUrl(),
                addM3uFile: () => _shell.MenuActions.AddM3uFile(),
                addM3uUrl: () => _shell.MenuActions.AddM3uUrl(),
                editM3u: (s) => _shell.MenuActions.EditM3u(s),
                loadM3u: (s) => _shell.MenuActions.LoadM3u(s),
                openSettings: () => _window.Dispatcher.Invoke(() =>
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info("[App] 菜单打开设置 action=open-settings");
                    OpenSettings();
                }),
                exitApp: () => _shell.MenuActions.ExitApp(),
                toggleFcc: (on) => _shell.MenuActions.ToggleFcc(on),
                toggleUdp: (on) => _shell.MenuActions.ToggleUdp(on),
                toggleEpg: (on) => _shell.MenuActions.ToggleEpg(on),
                toggleDrawer: (on) => _shell.MenuActions.ToggleDrawer(on),
                toggleMinimal: (on) => _shell.MenuActions.ToggleMinimalMode(on),
                toggleDeinterlace: (on) => _shell.MenuActions.ToggleDeinterlace(on),
                isEpgChecked: _window.CbEpg.IsChecked == true,
                isDrawerChecked: !_shell.IsDrawerCollapsed,
                isMinimalChecked: _shell.IsMinimalMode,
                minimalMode: _shell.IsMinimalMode,
                refreshChannels: () => {
                    var selected = AppSettings.Current.SavedSources?.FirstOrDefault(s => s.IsSelected);
                    if (selected != null)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 菜单刷新频道 url={selected.Url}");
                        _ = _shell.ForceRefreshChannels(selected.Url);
                    }
                    else
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Warn("[Playlist] 菜单刷新频道跳过 reason=no_selected_source");
                    }
                },
                togglePlayPause: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.TogglePlayPause),
                stopPlayback: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.Stop),
                seekForward: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.SeekForward),
                seekBackward: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.SeekBackward),
                prevChannel: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.PreviousChannel),
                nextChannel: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.NextChannel),
                toggleMute: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.ToggleMute),
                volumeUp: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.VolumeUp),
                volumeDown: () => _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.VolumeDown),
                toggleTopmost: (on) =>
                {
                    _window.Topmost = on;
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 应用菜单切换窗口置顶 topmost={on}");
                },
                openDebug: () => _window.Dispatcher.Invoke(() => _window.OpenDebugWindowFromManager()),
                showShortcuts: () => _window.Dispatcher.Invoke(() =>
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info("[App] 菜单打开快捷键说明 action=show-shortcuts");
                    _window.ShowShortcuts();
                }),
                isTopmostChecked: _window.Topmost,
                clearCloseMode: null,
                openMultiScreen: (count) => _window.Dispatcher.Invoke(() => _window.OpenMultiScreen(count)),
                toggleRealtimeSubtitle: (on) => _window.Dispatcher.Invoke(() => _window.SetRealtimeSubtitleEnabled(on)),
                isRealtimeSubtitleChecked: _window.IsRealtimeSubtitleRunning
            );
        }

        private void OpenSettings(int tabIndex = 0)
        {
            // Delegate back to MainWindow or implement here?
            // OpenSettings logic is complex (dialog creation, callback handling).
            // Better to expose OpenSettings as internal/public in MainWindow or move it to a SettingsManager.
            // For now, let's assume MainWindow has OpenSettings() method that we can call.
            // Since OpenSettings is private in MainWindow, we might need to make it internal.
            // Or use reflection? No.
            // Let's assume we'll make MainWindow.OpenSettings internal.
            _window.OpenSettings(tabIndex);
        }

        public void VideoPanel_MouseClick(object? sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Right)
            {
                _window.Dispatcher.Invoke(() => 
                {
                    try
                    {
                        var cm = CreateAppMenu();
                        LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 打开视频区右键菜单 items={cm.Items.Count}");
                        cm.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                        cm.IsOpen = true;
                    }
                    catch { }
                });
            }
        }

        public void MainWindow_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (IsInsideRecordingsArea(e.OriginalSource as DependencyObject))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug("[App] 右键菜单交给录制区域处理 area=recordings");
                    e.Handled = true;
                    return;
                }
                // The VOD dock/drawer owns its right-click menus (result cards, history, search box
                // and empty areas). Never let the player's menu swallow them.
                if (IsInsideVodArea(e.OriginalSource as DependencyObject))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug("[App] 右键菜单交给点播区域处理 area=vod");
                    e.Handled = true;
                    return;
                }
                var cm = CreateAppMenu();
                LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 打开主窗口右键菜单 items={cm.Items.Count} source=window");
                cm.IsOpen = true;
                e.Handled = true;
            }
            catch
            {
                e.Handled = true;
            }
        }

        private bool IsInsideRecordingsArea(DependencyObject? d)
        {
            try
            {
                while (d != null)
                {
                    if (d is FrameworkElement fe)
                    {
                        var name = fe.Name ?? "";
                        if (string.Equals(name, "ListRecordings", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name, "ListRecordingsGrouped", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name, "TxtRecordingsSearch", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name, "BtnRecordingsRefresh", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    d = VisualTreeHelper.GetParent(d);
                }
            }
            catch { }
            return false;
        }

        private bool IsInsideVodArea(DependencyObject? d)
        {
            try
            {
                while (d != null)
                {
                    if (d is FrameworkElement fe)
                    {
                        if (fe is LibmpvIptvClient.Controls.Vod.VodDockView
                            || fe is LibmpvIptvClient.Controls.Vod.VodDrawerPanel)
                            return true;
                        var name = fe.Name ?? "";
                        if (string.Equals(name, "VodDockHost", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name, "VodDock", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name, "VodDrawer", StringComparison.OrdinalIgnoreCase))
                            return true;
                        d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
                    }
                    else
                    {
                        d = LogicalTreeHelper.GetParent(d)
                            ?? (d is System.Windows.ContentElement ce
                                ? System.Windows.ContentOperations.GetParent(ce)
                                : null);
                    }
                }
            }
            catch { }
            return false;
        }

        public void UpdateSpeedLabelWindow(double speed)
        {
            try
            {
                if (_window.LblSpeedWindow != null)
                {
                    _window.LblSpeedWindow.Text = $"{speed:0.##}x";
                }
            }
            catch { }
        }

        public ContextMenu? BuildSpeedMenu()
        {
            try
            {
                var menu = new ContextMenu();
                var isVod = _shell.PlaybackMode == PlaybackMode.Vod && _shell.VodDock.IsVodPlaying;
                var speedAllowed = MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(_shell.PlaybackMode);
                var speeds = _shell.PlaybackActions.GetSpeedOptions();
                Style? miStyle = null;
                try { miStyle = _window.FindResource(typeof(MenuItem)) as Style; } catch { }

                void ApplySpeed(double speed)
                {
                    if (!speedAllowed) return;
                    _shell.PlaybackSpeed = speed;
                    UpdateSpeedLabelWindow(speed);
                    MenuBuilder.SetCurrentSpeed(speed);
                    MenuBuilder.RefreshAllSpeedChecks(speed);
                    try { _overlayManager.OverlayWpf?.SetSpeed(speed); } catch { }
                }

                MenuItem MakeSpeedItem(PlaybackSpeedOption sp, bool markNormal)
                {
                    var mi = new MenuItem
                    {
                        Header = markNormal && Math.Abs(sp.Speed - 1.0) < 0.001
                            ? sp.Label + "（正常）"
                            : sp.Label,
                        IsCheckable = true,
                        IsChecked = Math.Abs(_shell.PlaybackSpeed - sp.Speed) < 0.001,
                        IsEnabled = speedAllowed,
                    };
                    if (miStyle != null) mi.Style = miStyle;
                    mi.Click += (s, ev) => ApplySpeed(sp.Speed);
                    return mi;
                }

                if (isVod)
                {
                    var entry = _window.GetCurrentVodSkipEntry();
                    var hasMarkers = entry != null && (entry.IntroSeconds > 0 || entry.OutroSeconds > 0);
                    var speedHeader = new MenuItem
                    {
                        Header = ResxLocalizer.Get("Menu_Speed", "播放速度"),
                        InputGestureText = Math.Abs(_shell.PlaybackSpeed - 1.0) < 0.001
                            ? ResxLocalizer.Get("Vod_Speed_Normal", "正常")
                            : $"{_shell.PlaybackSpeed:0.##}x",
                    };
                    if (miStyle != null) speedHeader.Style = miStyle;
                    foreach (var sp in speeds) speedHeader.Items.Add(MakeSpeedItem(sp, true));
                    menu.Items.Add(speedHeader);

                    var skipItem = new MenuItem
                    {
                        Header = ResxLocalizer.Get("Vod_Menu_Skip", "跳过片头片尾"),
                        IsCheckable = true,
                        IsChecked = hasMarkers && entry!.Enabled,
                        InputGestureText = hasMarkers && entry!.Enabled
                            ? ResxLocalizer.Get("Vod_Skip_On", "已开启")
                            : ResxLocalizer.Get("Vod_Skip_Off", "已关闭"),
                    };
                    if (miStyle != null) skipItem.Style = miStyle;
                    skipItem.Click += (s, ev) =>
                    {
                        if (!hasMarkers)
                        {
                            _shell.VodDock.Notify(ResxLocalizer.Get("Vod_Skip_NeedMarker", "请先设置片头或片尾"));
                            return;
                        }
                        _window.ToggleVodSkipEnabled();
                    };
                    menu.Items.Add(skipItem);

                    var canMark = _shell.SeekMaximum > 5 && _shell.CurrentTimePos >= 1 && _shell.CurrentTimePos < _shell.SeekMaximum - 1;
                    var introItem = new MenuItem
                    {
                        Header = ResxLocalizer.Get("Vod_Menu_SetIntro", "设为片头"),
                        InputGestureText = entry != null && entry.IntroSeconds > 0
                            ? MainWindow.FormatVodMarker(entry.IntroSeconds)
                            : "00:00",
                        IsEnabled = canMark,
                    };
                    if (miStyle != null) introItem.Style = miStyle;
                    introItem.Click += (s, ev) => _window.SetVodSkipMarker(true);
                    menu.Items.Add(introItem);

                    var outroItem = new MenuItem
                    {
                        Header = ResxLocalizer.Get("Vod_Menu_SetOutro", "设为片尾"),
                        InputGestureText = entry != null && entry.OutroSeconds > 0
                            ? MainWindow.FormatVodMarker(entry.OutroSeconds)
                            : "00:00",
                        IsEnabled = canMark,
                    };
                    if (miStyle != null) outroItem.Style = miStyle;
                    outroItem.Click += (s, ev) => _window.SetVodSkipMarker(false);
                    menu.Items.Add(outroItem);

                    if (entry != null && entry.IntroSeconds > 0)
                    {
                        var clearIntro = new MenuItem { Header = ResxLocalizer.Get("Vod_Menu_ClearIntro", "清除片头标记") };
                        if (miStyle != null) clearIntro.Style = miStyle;
                        clearIntro.Click += (s, ev) => _window.ClearVodSkipMarker(true);
                        menu.Items.Add(clearIntro);
                    }
                    if (entry != null && entry.OutroSeconds > 0)
                    {
                        var clearOutro = new MenuItem { Header = ResxLocalizer.Get("Vod_Menu_ClearOutro", "清除片尾标记") };
                        if (miStyle != null) clearOutro.Style = miStyle;
                        clearOutro.Click += (s, ev) => _window.ClearVodSkipMarker(false);
                        menu.Items.Add(clearOutro);
                    }
                }
                else
                {
                    foreach (var sp in speeds) menu.Items.Add(MakeSpeedItem(sp, false));
                }

                try
                {
                    var cmStyle = (Style)_window.FindResource(typeof(ContextMenu));
                    if (cmStyle != null) menu.Style = cmStyle;
                }
                catch { }
                menu.Closed += (s, ev) =>
                {
                    if (_window.BtnSpeed is System.Windows.Controls.Primitives.ToggleButton tb)
                        tb.IsChecked = false;
                };
                return menu;
            }
            catch { return null; }
        }

        public void BtnSpeed_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var menu = BuildSpeedMenu();
                if (menu == null) return;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 打开播放速度菜单 mode={_shell.PlaybackMode} speed={_shell.PlaybackSpeed:0.##}");
                _window.BtnSpeed.ContextMenu = menu;
                _window.BtnSpeed.ContextMenu.PlacementTarget = _window.BtnSpeed;
                _window.BtnSpeed.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
                _window.BtnSpeed.ContextMenu.CustomPopupPlacementCallback = (popupSize, targetSize, offset) =>
                    new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(new System.Windows.Point((targetSize.Width - popupSize.Width) / 2, -popupSize.Height - 30), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal) };
                _window.BtnSpeed.ContextMenu.IsOpen = true;
            }
            catch { }
        }

        public void BtnSources_Click(object sender, RoutedEventArgs e)
        {
            OpenSourceMenuAtButton(_window.BtnSources);
            if (_window.BtnSources is System.Windows.Controls.Primitives.ToggleButton tb)
                tb.IsChecked = false;
        }

        public void BtnRatio_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var menu = new ContextMenu();
                foreach (var item in _shell.MenuActions.BuildRatioMenuItems())
                {
                    var mi = new MenuItem();
                    mi.Header = item.Header;
                    mi.IsCheckable = item.IsCheckable;
                    mi.IsChecked = item.IsChecked;
                    mi.Command = item.Command;
                    menu.Items.Add(mi);
                }
                menu.Closed += (s, ev) =>
                {
                    if (_window.BtnRatio is System.Windows.Controls.Primitives.ToggleButton tb)
                        tb.IsChecked = false;
                };
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 打开画面比例菜单 current={_shell.CurrentAspect} items={menu.Items.Count}");
                _window.BtnRatio.ContextMenu = menu;
                _window.BtnRatio.ContextMenu.PlacementTarget = _window.BtnRatio;
                _window.BtnRatio.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
                _window.BtnRatio.ContextMenu.CustomPopupPlacementCallback = (popupSize, targetSize, offset) =>
                    new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(new System.Windows.Point((targetSize.Width - popupSize.Width) / 2, -popupSize.Height - 30), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal) };
                _window.BtnRatio.ContextMenu.IsOpen = true;
            }
            catch { }
        }

        public void OpenSourceMenuAtButton(System.Windows.Controls.Primitives.ToggleButton target)
        {
            try
            {
                var items = _shell.MenuActions.BuildSourceMenuItems();
                if (items.Count == 0)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Source] 打开播放源菜单跳过 reason=no_source entry=button channel={_shell.CurrentChannel?.Name ?? ""}");
                    return;
                }

                var menu = new ContextMenu();
                foreach (var item in items)
                {
                    var mi = new MenuItem();
                    mi.Header = item.Header;
                    mi.IsCheckable = item.IsCheckable;
                    mi.IsChecked = item.IsChecked;
                    mi.Command = item.Command;
                    menu.Items.Add(mi);
                }
                target.ContextMenu = menu;
                target.ContextMenu.PlacementTarget = target;
                target.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
                target.ContextMenu.CustomPopupPlacementCallback = (popupSize, targetSize, offset) =>
                    new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(new System.Windows.Point((targetSize.Width - popupSize.Width) / 2, -popupSize.Height - 30), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal) };
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Source] 打开播放源菜单 sources={items.Count} entry=button channel={_shell.CurrentChannel?.Name ?? ""}");
                target.ContextMenu.IsOpen = true;
            }
            catch { }
        }

        public void OpenSourceMenuAtOverlay()
        {
            try
            {
                if (_overlayManager.OverlayWpf == null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Source] 打开全屏浮层播放源菜单跳过 reason=no_overlay channel={_shell.CurrentChannel?.Name ?? ""}");
                    return;
                }
                var items = _shell.MenuActions.BuildSourceMenuItems();
                if (items.Count == 0)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Source] 打开全屏浮层播放源菜单跳过 reason=no_source entry=overlay channel={_shell.CurrentChannel?.Name ?? ""}");
                    return;
                }

                var menu = new ContextMenu();
                foreach (var item in items)
                {
                    var mi = new MenuItem();
                    mi.Header = item.Header;
                    mi.IsCheckable = item.IsCheckable;
                    mi.IsChecked = item.IsChecked;
                    mi.Command = item.Command;
                    menu.Items.Add(mi);
                }
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Source] 打开全屏浮层播放源菜单 sources={items.Count} entry=overlay channel={_shell.CurrentChannel?.Name ?? ""}");
                _overlayManager.OverlayWpf.OpenSourceContextMenu(menu);
            }
            catch { }
        }
    }
}
