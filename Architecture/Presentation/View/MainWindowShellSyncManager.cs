using System;
using System.ComponentModel;
using System.Windows;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Services;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowShellSyncManager
    {
        private readonly MainWindow _window;
        private readonly MainShellViewModel _shell;
        private readonly MainWindowOverlayManager _overlayManager;
        private System.Windows.Threading.DispatcherTimer? _volumeLogTimer;
        private System.Windows.Threading.DispatcherTimer? _searchLogTimer;

        public MainWindowShellSyncManager(MainWindow window, MainShellViewModel shell, MainWindowOverlayManager overlayManager)
        {
            _window = window;
            _shell = shell;
            _overlayManager = overlayManager;
        }

        public void OnShellPropertyChanged(PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainShellViewModel.SeekValue))
            {
                if (_shell.IsSeeking)
                {
                    if (_shell.IsTimeshiftActive)
                    {
                        var t = _shell.TimeshiftMin.AddSeconds(Math.Max(0, _shell.SeekValue));
                        _shell.ElapsedTimeText = t.ToString("yyyy-MM-dd HH:mm:ss");
                    }
                    else
                    {
                        var ts = TimeSpan.FromSeconds(Math.Max(0, _shell.SeekValue));
                        _shell.ElapsedTimeText = ts.Hours > 0 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
                    }
                }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.Volume))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playback] 音量变更 volume={_shell.Volume:0.#} muted={_shell.IsMuted} mode={_shell.PlaybackMode}");
                ScheduleVolumeInfoLog();
                try { _overlayManager.OverlayWpf?.SetVolume(_shell.Volume); } catch { }
                // The windowed bottom bar hosts the same timeline control, so it mirrors the shell too.
                try { _window.SetWindowedTimelineVolume(_shell.Volume); } catch { }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.IsMuted))
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 静音状态变更 muted={_shell.IsMuted} volume={_shell.Volume:0.#} mode={_shell.PlaybackMode} channel={_shell.CurrentChannel?.Name ?? ""}");
                try { _overlayManager.OverlayWpf?.SetMuted(_shell.IsMuted); } catch { }
                try { _window.UpdateMuteIcon(_shell.IsMuted); } catch { }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.IsDrawerCollapsed))
            {
                var collapsed = _shell.IsDrawerCollapsed;
                // The VOD drawer shares this column; opening the channel list takes the slot back no
                // matter which path flipped the flag (toolbar button, app menu, shortcut).
                if (!collapsed && _shell.VodDock.DrawerVisible)
                {
                    try { _shell.VodDock.IsExpanded = false; } catch { }
                }
                try { _overlayManager.OverlayWpf?.SetDrawerVisible(!collapsed); } catch { }
                try { _window.CbDrawer.IsChecked = !collapsed; } catch { }

                // Keep the window sized for the panel state whatever changed the flag (button, menu,
                // shortcut, fullscreen drawer). ApplyWindowWidthForPanels is idempotent and ignores
                // minimal mode, so this only fixes the menu/fullscreen paths that used to leave the
                // window width untouched.
                try { _window.ApplyPanelWidthFromManager(); } catch { }

                // Remember the layout so the next launch opens the same panels. Minimal mode
                // collapses the drawer only for the duration of that mode, so it is not persisted.
                if (!_shell.IsMinimalMode && !_window.SuppressPanelLayoutPersistence)
                {
                    try
                    {
                        AppSettings.Current.ShowChannelList = !collapsed;
                        AppSettings.Current.Save();
                    }
                    catch { }
                }
                if (collapsed)
                {
                    if (_shell.WindowStateActions.FullscreenDrawer != null) _shell.WindowStateActions.FullscreenDrawer.Visibility = Visibility.Collapsed;
                }
                else
                {
                    if (_shell.WindowStateActions.FullscreenDrawer != null) _shell.WindowStateActions.FullscreenDrawer.Visibility = Visibility.Visible;
                    if (_shell.WindowStateActions.IsFullscreen && _shell.WindowStateActions.FullscreenDrawer == null) _window.ShowFullscreenDrawer();
                }
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Channel] 频道列表折叠状态变更 collapsed={collapsed} fullscreen={_shell.WindowStateActions.IsFullscreen} minimal={_shell.IsMinimalMode}");
            }
            else if (e.PropertyName == nameof(MainShellViewModel.IsMinimalMode))
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[App] 精简模式切换 enabled={_shell.IsMinimalMode} windowState={_window.WindowState}");
            }
            else if (e.PropertyName == nameof(MainShellViewModel.SelectedGroup))
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Channel] 切换频道分组 group={_shell.SelectedGroup ?? "*"} search={_shell.SearchText}");
            }
            else if (e.PropertyName == nameof(MainShellViewModel.SearchText))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Channel] 频道搜索输入 keyword=\"{_shell.SearchText}\"");
                ScheduleSearchInfoLog();
            }
            else if (e.PropertyName == nameof(MainShellViewModel.IsTimeshiftActive))
            {
                var on = _shell.IsTimeshiftActive;
                try { _overlayManager.OverlayWpf?.SetTimeshift(on); } catch { }
                try { _window.SetWindowedTimelineTimeshift(on); } catch { }
                if (!on) _shell.ClearRecordingPlayingIndicator();
                if (!on)
                {
                    try
                    {
                        var timePos = _window.PlayerInterop?.GetTimePos();
                        var duration = _window.PlayerInterop?.GetDuration();
                        _shell.HandlePlaybackTick(timePos, duration, false);
                    }
                    catch { }
                }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.IsSpeedEnabled))
            {
                try { _overlayManager.OverlayWpf?.SetSpeedEnabled(_shell.IsSpeedEnabled); } catch { }
                try { MenuBuilder.SetSpeedEnabled(_shell.IsSpeedEnabled); } catch { }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.PlaybackMode))
            {
                _window.OnPlaybackModeChangedForLayout(_shell.PlaybackMode);
                if (_shell.PlaybackMode == PlaybackMode.Stopped) return;
                if (_shell.PlaybackMode == PlaybackMode.RecordingPlayback &&
                    _shell.PlaybackFocusTime == null &&
                    _shell.CurrentPlayingProgram == null)
                {
                    return;
                }
                _window.UpdatePlayPauseIconFromManager();
                try
                {
                    if (_window.EpgPanel.Visibility == Visibility.Visible && _shell.CurrentChannel != null)
                    {
                        var playbackLocal = _shell.GetPlaybackLocalTime();
                        var programStart = _shell.CurrentPlayingProgram?.Start;
                        var focus = _shell.PlaybackMode switch
                        {
                            PlaybackMode.Timeshift => _shell.PlaybackFocusTime ?? playbackLocal ?? programStart ?? _shell.CurrentEpgDate,
                            PlaybackMode.Replay => _shell.PlaybackFocusTime ?? programStart ?? playbackLocal ?? _shell.CurrentEpgDate,
                            PlaybackMode.RecordingPlayback => _shell.PlaybackFocusTime ?? programStart ?? playbackLocal ?? _shell.CurrentEpgDate,
                            _ => DateTime.Now
                        };
                        if (focus == default) focus = DateTime.Now;
                        _window.EpgManagerForManager?.ResetAutoScrollSuppression();
                        _window.EpgManagerForManager?.RefreshEpgListWithFocus(_shell.CurrentChannel, focus, true, true);
                    }
                }
                catch { }
                _shell.RefreshPlaybackInfo();
            }
            else if (e.PropertyName == nameof(MainShellViewModel.PlaybackWindowForm))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Overlay] 播放窗口形态变更 form={_shell.PlaybackWindowForm}");
                try
                {
                    if (_window.EpgPanel.Visibility == Visibility.Visible && _shell.CurrentChannel != null)
                    {
                        var focus = _shell.PlaybackFocusTime ?? DateTime.Now;
                        _window.EpgManagerForManager?.RefreshEpgListWithFocus(_shell.CurrentChannel, focus, true, true);
                    }
                }
                catch { }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.IsPaused))
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 暂停状态变更 paused={_shell.IsPaused} mode={_shell.PlaybackMode} channel={_shell.CurrentChannel?.Name ?? ""} position={_shell.CurrentTimePos:0.#}s");
                _window.UpdatePlayPauseIconFromManager();
                _window.UpdateVideoInfoOverlayVisibility();
            }
            else if (e.PropertyName == nameof(MainShellViewModel.PlayPauseSymbol))
            {
                try { _overlayManager.OverlayWpf?.SetPlaySymbol(_shell.PlayPauseSymbol); } catch { }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.PlaybackSpeed))
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playback] 播放速度变更 speed={_shell.PlaybackSpeed:0.##} mode={_shell.PlaybackMode} channel={_shell.CurrentChannel?.Name ?? ""}");
                try { _overlayManager.OverlayWpf?.SetSpeed(_shell.PlaybackSpeed); } catch { }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.PlaybackStatusText) || e.PropertyName == nameof(MainShellViewModel.PlaybackStatusBrush))
            {
                try { _overlayManager.OverlayWpf?.SetPlaybackStatus(_shell.PlaybackStatusText, _shell.PlaybackStatusBrush); } catch { }
            }
            if (e.PropertyName == nameof(MainShellViewModel.PlaybackMode))
            {
                RefreshTrayTooltip();
                if (_shell.PlaybackMode != PlaybackMode.Stopped)
                {
                    _window.UpdatePlayPauseIconFromManager();
                }
            }
            else if (e.PropertyName == nameof(MainShellViewModel.CurrentChannel)
                || e.PropertyName == nameof(MainShellViewModel.CurrentPlayingProgram)
                || e.PropertyName == nameof(MainShellViewModel.PlaybackFocusTime)
                || e.PropertyName == nameof(MainShellViewModel.IsTimeshiftActive))
            {
                RefreshTrayTooltip();
                _shell.RefreshPlaybackInfo();
            }
        }

        /// <summary>
        /// Volume changes arrive once per slider drag frame, so the user-visible result is logged once the
        /// burst settles instead of flooding Info. Every intermediate value is still written at Debug.
        /// </summary>
        private void ScheduleVolumeInfoLog()
        {
            try
            {
                if (_volumeLogTimer == null)
                {
                    _volumeLogTimer = new System.Windows.Threading.DispatcherTimer(
                        System.Windows.Threading.DispatcherPriority.Background, _window.Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(350)
                    };
                    _volumeLogTimer.Tick += (_, _) =>
                    {
                        _volumeLogTimer?.Stop();
                        LibmpvIptvClient.Diagnostics.Logger.Info(
                            $"[Playback] 音量调整完成 volume={_shell.Volume:0.#} muted={_shell.IsMuted} mode={_shell.PlaybackMode} channel={_shell.CurrentChannel?.Name ?? ""}");
                    };
                }
                _volumeLogTimer.Stop();
                _volumeLogTimer.Start();
            }
            catch { }
        }

        /// <summary>One search keystroke refilters the list; the settled keyword and result count are logged once.</summary>
        private void ScheduleSearchInfoLog()
        {
            try
            {
                if (_searchLogTimer == null)
                {
                    _searchLogTimer = new System.Windows.Threading.DispatcherTimer(
                        System.Windows.Threading.DispatcherPriority.Background, _window.Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(350)
                    };
                    _searchLogTimer.Tick += (_, _) =>
                    {
                        _searchLogTimer?.Stop();
                        LibmpvIptvClient.Diagnostics.Logger.Info(
                            $"[Channel] 频道搜索完成 keyword=\"{_shell.SearchText}\" group={_shell.SelectedGroup ?? "*"} results={_shell.FilteredChannels?.Count ?? 0} total={_shell.Channels?.Count ?? 0}");
                    };
                }
                _searchLogTimer.Stop();
                _searchLogTimer.Start();
            }
            catch { }
        }

        private void RefreshTrayTooltip()
        {
            try
            {
                var channel = _shell.CurrentChannel?.Name;
                var program = _shell.CurrentPlayingProgram?.Title;
                var start = _shell.CurrentPlayingProgram?.Start;
                var end = _shell.CurrentPlayingProgram?.End;

                if (string.IsNullOrWhiteSpace(program) && _shell.PlaybackFocusTime.HasValue)
                {
                    var t = _shell.PlaybackFocusTime.Value;
                    program = _shell.CurrentChannel != null
                        ? _shell.EpgService?.GetProgramAt(_shell.CurrentChannel.TvgId, t, _shell.CurrentChannel.Name)?.Title
                        : null;
                }

                if ((!start.HasValue || !end.HasValue) && _shell.PlaybackFocusTime.HasValue && _shell.CurrentChannel != null)
                {
                    var hit = _shell.EpgService?.GetProgramAt(_shell.CurrentChannel.TvgId, _shell.PlaybackFocusTime.Value, _shell.CurrentChannel.Name);
                    if (hit != null)
                    {
                        start = hit.Start;
                        end = hit.End;
                        if (string.IsNullOrWhiteSpace(program)) program = hit.Title;
                    }
                }

                var baseText = string.IsNullOrWhiteSpace(channel) ? "SrcBox" : channel!;
                if (!string.IsNullOrWhiteSpace(program))
                {
                    baseText = $"{baseText} | {program}";
                }
                if (start.HasValue && end.HasValue)
                {
                    baseText = $"{baseText} | {start.Value:HH:mm}-{end.Value:HH:mm}";
                }
                var statusText = ResolvePlaybackStatusText();
                if (!string.IsNullOrWhiteSpace(statusText))
                {
                    baseText = $"{statusText} | {baseText}";
                }
                NotificationService.Instance.SetTrayTooltip(baseText);
            }
            catch { }
        }

        private string ResolvePlaybackStatusText()
        {
            return _shell.PlaybackMode switch
            {
                PlaybackMode.Live => ResxLocalizer.Get("EPG_Status_Live", "直播"),
                PlaybackMode.Replay => ResxLocalizer.Get("EPG_Status_Playback", "回放"),
                PlaybackMode.Timeshift => ResxLocalizer.Get("EPG_Status_Timeshift", "时移"),
                PlaybackMode.RecordingPlayback => ResxLocalizer.Get("EPG_Status_Record", "录播"),
                _ => ""
            };
        }
    }
}
