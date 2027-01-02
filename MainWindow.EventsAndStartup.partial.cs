using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Platform.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient
{
    public partial class MainWindow : Window
    {
        bool _isApplyingMinimalMode;
        bool _isRefreshingM3uList;
        bool _minimalPrevEpgChecked;
        bool _minimalPrevDrawerCollapsed;
        bool _minimalStateCaptured;
        // Normal-layout window height before minimal mode took over, so leaving minimal restores the
        // playback area height instead of keeping the (possibly resized) minimal one.
        double _minimalPrevHeight;
        System.Windows.Forms.Panel? _minimalToolbarPanel;
        System.Windows.Forms.Button? _minimalBtnFullscreen;
        System.Windows.Forms.Button? _minimalBtnWindow;
        System.Windows.Forms.Button? _minimalBtnClose;
        System.Windows.Forms.Timer? _minimalToolbarHideTimer;
        System.Windows.Threading.DispatcherTimer? _minimalPointerWatchTimer;
        System.Drawing.Point _minimalLastCursorPos;
        bool _minimalCursorInitialized;
        bool _minimalToolbarHovering;
        const int WM_NCLBUTTONDOWN = 0xA1;
        const int HTCAPTION = 0x2;
        const int HTLEFT = 10;
        const int HTRIGHT = 11;
        const int HTTOP = 12;
        const int HTTOPLEFT = 13;
        const int HTTOPRIGHT = 14;
        const int HTBOTTOM = 15;
        const int HTBOTTOMLEFT = 16;
        const int HTBOTTOMRIGHT = 17;
        const int HTCLIENT = 1;
        const int WM_NCHITTEST = 0x0084;
        const int WM_KEYDOWN = 0x0100;
        const int WM_SYSKEYDOWN = 0x0104;
        const int VK_TAB = 0x09;
        const int VK_SPACE = 0x20;
        const int MinimalResizeGrip = 8;
        HwndSourceHook? _mainWndHook;

        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                var source = PresentationSource.FromVisual(this) as HwndSource;
                if (source != null)
                {
                    _mainWndHook = MainWindowWndProc;
                    source.AddHook(_mainWndHook);
                }
            }
            catch { }
        }

        IntPtr MainWindowWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // While fullscreen the video host fills the whole window and can swallow Space before WPF sees
            // it, so play/pause is handled at message level (the old fullscreen window did the same).
            if (_shell.WindowStateActions.IsFullscreen
                && (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                && wParam.ToInt32() == VK_SPACE)
            {
                try { _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.TogglePlayPause); } catch { }
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WM_MOVING)
            {
                // Magnetic window edges: snap the proposed move rect to the nearest monitor work-area edge.
                if (TrySnapWindowMove(lParam))
                {
                    handled = true;
                    return new IntPtr(1);
                }
                return IntPtr.Zero;
            }

            if (msg == WmEnterSizeMove)
            {
                OnWindowMoveLoopStarted();
                return IntPtr.Zero;
            }

            if (msg == WmExitSizeMove)
            {
                OnWindowMoveLoopEnded();
                return IntPtr.Zero;
            }

            // Tab toggles the media info panel like PotPlayer. Handled at message level so it also
            // works while the WinForms video surface owns keyboard focus; plain Tab only, so
            // Shift+Tab focus traversal and Ctrl/Alt combinations keep their system behaviour.
            if ((msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                && wParam.ToInt32() == VK_TAB
                && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (Keyboard.FocusedElement is not System.Windows.Controls.TextBox
                    and not System.Windows.Controls.PasswordBox)
                {
                    try { _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.ToggleMediaInfo); } catch { }
                    handled = true;
                    return IntPtr.Zero;
                }
            }

            if (msg != WM_NCHITTEST) return IntPtr.Zero;
            try
            {
                if (_shell.WindowStateActions.IsFullscreen) return IntPtr.Zero;
                if (!_shell.IsMinimalMode) return IntPtr.Zero;
                if (WindowState != WindowState.Normal) return IntPtr.Zero;

                var xy = lParam.ToInt64();
                int x = (short)(xy & 0xFFFF);
                int y = (short)((xy >> 16) & 0xFFFF);
                var pt = PointFromScreen(new System.Windows.Point(x, y));
                int hit = ResolveResizeHitTest((int)pt.X, (int)pt.Y, (int)ActualWidth, (int)ActualHeight);
                if (hit == 0 || hit == HTCLIENT) return IntPtr.Zero;
                handled = true;
                return (IntPtr)hit;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
        {
            base.OnMouseMove(e);
            UpdateMinimalResizeCursor(e.GetPosition(this));
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            DispatchWindowFormChanged();
            PositionMinimalToolbar();
            try
            {
                // 状态改变时同步处理精简顶部：仅在窗口Normal且精简模式下可出现
                if (_shell.WindowStateActions.TopOverlay != null)
                {
                    if (WindowState == WindowState.Minimized || _shell.WindowStateActions.IsFullscreen || !_shell.IsMinimalMode)
                    {
                        try
                        {
                            _shell.WindowStateActions.TopOverlay.Close();
                        }
                        catch { }
                        _shell.WindowStateActions.TopOverlay = null;
                    }
                    else
                    {
                        _overlayManager.PositionTopOverlay();
                    }
                }
            }
            catch { }
        }

        void DispatchWindowFormChanged()
        {
            var form = PlaybackWindowForm.Window;
            if (_shell.WindowStateActions.IsFullscreen)
            {
                form = PlaybackWindowForm.Fullscreen;
            }
            else if (WindowState == WindowState.Maximized)
            {
                form = PlaybackWindowForm.Maximized;
            }
            _shell.DispatchPlaybackEvent(new WindowFormChanged(form));
        }
        void OnLanguageChanged()
        {
            try
            {
                _shell.ApplyChannelFilter();
                try { _recordingManager?.ApplyRecordingsFilter(); } catch { }
                _epgManager?.UpdateEpgDateUI();
                _epgManager?.UpdateEpgDisplay();

                _shell.RefreshPlaybackProjection();
                UpdateMinimalToolbarText();
            }
            catch { }
        }

        /// <summary>
        /// Repaints the guide as soon as programme data lands. Playback starts while the guide is still
        /// downloading, so without this the panel keeps whatever it rendered (placeholders or an empty
        /// list) until the one-minute refresh timer fires.
        /// </summary>
        void OnEpgLoaded()
        {
            try
            {
                _epgManager?.UpdateEpgDisplay();
                _epgManager?.UpdateEpgDateUI();
            }
            catch { }
        }

        void OnThemeChanged()
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!_shell.WindowStateActions.IsFullscreen)
                        {
                            UpdateIconBrushes();
                            _overlayManager?.UpdateOverlayIconBrushes();
                            return;
                        }

                        if (CbEpg.IsChecked == true)
                        {
                            try { CloseFullscreenEpg(); } catch { }
                            try { ShowFullscreenEpg(); } catch { }
                        }

                        if (!_shell.IsDrawerCollapsed)
                        {
                            try { CloseFullscreenDrawer(); } catch { }
                            try { ShowFullscreenDrawer(); } catch { }
                        }

                        try { _epgManager?.UpdateEpgDisplay(); } catch { }
                        try { _shell.ApplyChannelFilter(); } catch { }
                        try { UpdateMinimalToolbarStyle(); } catch { }
                        _overlayManager?.UpdateOverlayIconBrushes();
                    }
                    catch { }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch { }
        }

        void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            try
            {
                var key = LibmpvIptvClient.Helpers.WpfKeyInput.NormalizeKey(e);

                if (_isBrowsing && key == Key.Escape)
                {
                    e.Handled = true;
                    _ = ExitBrowseAsync();
                    return;
                }

                if (_shell.IsMinimalMode && key == Key.Escape)
                {
                    _shell.IsMinimalMode = false;
                    e.Handled = true;
                    return;
                }

                // Fullscreen used to be left through the (now removed) fullscreen window's Escape handling.
                if (_shell.WindowStateActions.IsFullscreen && key == Key.Escape)
                {
                    ToggleFullscreenFromManager(false);
                    e.Handled = true;
                    return;
                }

                // Text inputs (search boxes, url fields) keep their own keys.
                if (e.OriginalSource is System.Windows.Controls.TextBox or System.Windows.Controls.PasswordBox)
                    return;

                var action = _shell.ShortcutActions.ResolveAction(key, e.KeyboardDevice.Modifiers);
                if (action != MainWindowShortcutAction.None)
                {
                    _shell.ShortcutActions.ExecuteAction(action);
                    e.Handled = true;
                }
            }
            catch { }
        }

        void OnDrop(object sender, System.Windows.DragEventArgs e)
        {
            try
            {
                _shell.DragDropActions.OnDrop(e);
            }
            catch { }
        }

        void OnShellPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            _shellSyncManager?.OnShellPropertyChanged(e);
            if (e.PropertyName == nameof(MainShellViewModel.IsMinimalMode))
            {
                ApplyMinimalMode(_shell.IsMinimalMode);
            }
            else if (e.PropertyName == nameof(MainShellViewModel.Volume)
                     || e.PropertyName == nameof(MainShellViewModel.IsMuted))
            {
                // Persist what the user just set; a drag fires dozens of changes, so the write is debounced.
                ScheduleAudioSettingsSave();
            }
            else if (e.PropertyName == nameof(MainShellViewModel.Channels)
                     || e.PropertyName == nameof(MainShellViewModel.FilteredChannels))
            {
                OnBrowseChannelListChanged();
            }
            else if (e.PropertyName == nameof(MainShellViewModel.CurrentChannel))
            {
                // The card frame is driven by ListBoxItem.IsSelected; keep it on the channel that just
                // started playing, including the single-click path that consumes the mouse-down itself.
                SyncChannelListSelection(_shell.CurrentChannel);
            }
        }

        System.Windows.Threading.DispatcherTimer? _audioSettingsSaveTimer;

        void ScheduleAudioSettingsSave()
        {
            if (_audioSettingsSaveTimer == null)
            {
                _audioSettingsSaveTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(600)
                };
                _audioSettingsSaveTimer.Tick += (_, _) =>
                {
                    _audioSettingsSaveTimer!.Stop();
                    try
                    {
                        AppSettings.Current.Volume = Math.Max(0, Math.Min(100, (int)Math.Round(_shell.Volume)));
                        AppSettings.Current.IsMuted = _shell.IsMuted;
                        AppSettings.Current.Save();
                    }
                    catch (Exception ex)
                    {
                        Diagnostics.Logger.Warn($"[Audio] persist failed: {ex.Message}");
                    }
                };
            }
            _audioSettingsSaveTimer.Stop();
            _audioSettingsSaveTimer.Start();
        }

        void OnOverlayVolumeChanged(double v)
        {
            _shell.Volume = v;
        }
        void AdjustVolumeByWheel(int delta)
        {
            if (Math.Abs(Helpers.VolumeWheelMath.StepForDelta(delta)) < 0.0001) return;
            // 静音时滚动，取消静音
            if (_shell.IsMuted)
            {
                _shell.IsMuted = false;
                _overlayManager.OverlayWpf?.SetMuted(false);
            }
            // Proportional to the wheel delta (one standard notch = 5 points), so high-resolution wheels
            // and precision touchpads move the volume smoothly instead of snapping by a full notch.
            _shell.Volume = Helpers.VolumeWheelMath.Next(_shell.Volume, delta);
            // 显示百分比提示
            _overlayManager.OverlayWpf?.ShowVolumeTooltip(_shell.Volume);
        }

        void BtnPin_Click(object sender, RoutedEventArgs e)
        {
            var state = _shell.TitleBarActions.TogglePin(Topmost);
            Topmost = state.Topmost;
            if (sender is System.Windows.Controls.Primitives.ToggleButton tb)
            {
                tb.IsChecked = state.IsChecked;
            }
        }
        void BtnMin_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
        void BtnMax_Click(object sender, RoutedEventArgs e)
        {
            var next = _shell.TitleBarActions.ToggleMaximize(WindowState);
            if (next == WindowState.Maximized) SystemCommands.MaximizeWindow(this);
            else SystemCommands.RestoreWindow(this);
        }
        void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
        void BtnMinimal_Click(object sender, RoutedEventArgs e)
        {
            _shell.IsMinimalMode = !_shell.IsMinimalMode;
        }

        void BtnAppTitle_Click(object sender, RoutedEventArgs e)
        {
            _menuManager?.BtnAppTitle_Click(sender, e);
        }

        void VideoPanel_MouseClick(object? sender, System.Windows.Forms.MouseEventArgs e)
        {
            // The playback notice popup is input-transparent, so clicks land on the video surface.
            // An actionable failure notice uses that click as its retry action.
            if (e.Button == System.Windows.Forms.MouseButtons.Left && TryRetryFromPlaybackNotice())
                return;
            _menuManager?.VideoPanel_MouseClick(sender, e);
        }
        void VideoPanel_MouseDown(object? sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (_shell.WindowStateActions.IsFullscreen)
            {
                // In fullscreen the left click lands on the WinForms video surface, not on the auto-hiding
                // overlay. Show the overlay and forward the click to the EPG timeline under the cursor so
                // the very first click selects its time instead of being swallowed while waking the bar.
                if (e.Button == System.Windows.Forms.MouseButtons.Left)
                {
                    try { _overlayManager?.ForwardFullscreenClickToOverlay(); } catch { }
                }
                return;
            }
            if (e.Button != System.Windows.Forms.MouseButtons.Left) return;
            if (_shell.IsMinimalMode)
            {
                if (BeginWindowResizeFromVideo(e.X, e.Y)) return;
                BeginWindowDragFromVideo();
                return;
            }
            // Normal windowed mode: when the channel list / EPG panels are closed the WinForms
            // video host covers the window's left/right edges, so WindowChrome never sees the
            // edge hit test. Start a resize of the top-level window (not the child video HWND)
            // from here so the whole player frame, controls and video scale together.
            var hit = ResolveVideoWindowResizeHit(e.X, e.Y);
            if (hit != 0)
            {
                BeginWindowResizeFromHitTest(hit);
            }
        }
        void VideoPanel_MouseMoveForMinimal(object? sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (_shell.IsMinimalMode)
            {
                ShowMinimalToolbar();
                return;
            }
            UpdateVideoWindowResizeCursor(e.X, e.Y);
        }

        void MainWindow_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            _menuManager?.MainWindow_MouseRightButtonUp(sender, e);
        }

        void MainPanel_DoubleClick(object? sender, EventArgs e) => _windowedInputManager?.MainPanel_DoubleClick(sender, e);
        void VideoHost_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            _windowedInputManager?.VideoHost_PreviewMouseWheel(sender, e);
        }
        void VideoHost_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_shell.IsMinimalMode) return;
            UpdateMinimalResizeCursor(e.GetPosition(this));
            ShowMinimalToolbar();
        }
        void VideoArea_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            _windowedInputManager?.VideoArea_PreviewMouseWheel(sender, e);
        }
        void VideoArea_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_shell.IsMinimalMode) return;
            UpdateMinimalResizeCursor(e.GetPosition(this));
            ShowMinimalToolbar();
        }
        void VideoArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_shell.IsMinimalMode) return;
            if (_shell.WindowStateActions.IsFullscreen) return;
            if (e.ClickCount != 1) return;
            try
            {
                var pt = e.GetPosition(this);
                if (BeginWindowResizeFromWindowPoint(pt.X, pt.Y))
                {
                    e.Handled = true;
                    return;
                }
            }
            catch { }
            try { DragMove(); } catch { }
        }
        void VideoArea_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleFullscreen(true);
                e.Handled = true;
            }
        }
        void BottomBar_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            _windowedInputManager?.BottomBar_PreviewMouseWheel(sender, e);
        }
        void ListChannels_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            try { ListChannels.Focus(); } catch { }
        }
        void EpgLiveChip_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_shell.CurrentChannel == null) return;
                if (sender is FrameworkElement fe && fe.DataContext is EpgProgram p)
                {
                    if (p.IsLiveSlot)
                    {
                        PlayChannel(_shell.CurrentChannel);
                    }
                }
            }
            catch { }
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                RestorePanelState();
                _baseWindowWidth = Helpers.PanelWindowLayout.BaseWidthFromWindow(
                    Width, _shell.IsDrawerCollapsed, _shell.DrawerWidth, CbEpg.IsChecked == true, IsVodDrawerVisible);

                InitializeAppServices();
                var playerEngine = InitializePlayer();
                InitializeViewModel(playerEngine);

                _overlayManager.Initialize();
                _overlayManager.BuildOverlayWindow(
                    () => BtnPlayPause_Click(this, new RoutedEventArgs()),
                    () => BtnStop_Click(this, new RoutedEventArgs()),
                    () => BtnRew_Click(this, new RoutedEventArgs()),
                    () => BtnFwd_Click(this, new RoutedEventArgs()),
                    () => OpenSourceMenuAtOverlay()
                );

                InitializeBindings();
                InitPlaybackLayoutHelpers();
                InitWindowHeightForVodPanel();
                SyncM3uComboBoxSelection();

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _recordingManager?.Initialize();
                    _startupManager?.StartReminders();
                    InitializeAutoLoad();
                    StartBackgroundUpdateCheck();
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                try { Logger.Error("[App] 初始化失败 " + ex.ToString()); } catch { }
                System.Windows.MessageBox.Show(this, ex.Message, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Err_StartupFailed", "启动失败"), MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
                return;
            }
        }

        void InitializeAppServices()
        {
            _startupManager?.InitializeAppServices();
        }

        void StartBackgroundUpdateCheck()
        {
            _startupManager?.StartBackgroundUpdateCheck();
        }

        void BtnUpdateBadge_Click(object sender, RoutedEventArgs e)
        {
            _shell.UpdateBadge.OpenUpdateFlow();
        }

        /// <summary>
        /// Mirrors the title-bar badge state onto the (auto-hiding) fullscreen overlay window.
        /// </summary>
        void SyncUpdateBadgeToTopOverlay()
        {
            try { _shell.WindowStateActions.TopOverlay?.SetUpdateBadgeVisible(_shell.UpdateBadge.HasNewVersion); } catch { }
        }

        IPlayerEngine InitializePlayer()
        {
            _mpv = new MpvInterop("main");
            _mpv.Create();
            _mpv.SetSettings(AppSettings.Current);
            var hwnd = new WindowInteropHelper(this).Handle;
            var panelHwnd = VideoPanel.Handle;
            _mpv.SetWid(panelHwnd);
            _mpv.Initialize();
            return new MpvPlayerEngineAdapter(_mpv);
        }

        /// <summary>
        /// Builds the EPG-timeline snapshot for the bottom overlay bar: the current programme's window drives the
        /// meter, the channel's schedule becomes the scrollable card strip. Runs on every playback tick, but the
        /// strip signature stays stable until the channel or the schedule itself changes, so the cards do not flicker.
        /// </summary>
        void PushOverlayTimelineState()
        {
            try
            {
                // Both bottom bars host the same timeline control: the fullscreen floating overlay and the
                // in-layout windowed bar. Either may be absent in a given layout, so build the snapshot once
                // and hand it to whichever controls exist (see ApplyTimelineState).
                var channel = _shell.CurrentChannel;
                var epg = _shell.EpgService ?? _epgService;
                if (channel == null || epg == null) { ApplyTimelineState(null); return; }

                var programs = epg.GetPrograms(channel.TvgId, channel.TvgName, channel.Name);
                if (programs == null || programs.Count == 0) { ApplyTimelineState(null); return; }

                bool timeshiftActive = _shell.IsTimeshiftActive;
                var now = DateTime.Now;
                // Playable window: the live timeshift buffer when timeshift is on, otherwise the configured catch-up depth.
                var windowFrom = timeshiftActive
                    ? _shell.TimeshiftMin
                    : now.AddHours(-Math.Max(1, AppSettings.Current.Timeshift.DurationHours));
                var windowTo = timeshiftActive ? _shell.TimeshiftMax : now;
                bool catchupAvailable = !string.IsNullOrEmpty(channel.CatchupSource)
                    || (AppSettings.Current.Timeshift.Enabled && !string.IsNullOrEmpty(AppSettings.Current.Timeshift.UrlFormat));
                // Segment classification inputs: how far back the channel's archive reaches, and the four localized
                // captions the badges and the hover bubble reuse.
                var replayFloor = now.AddHours(-ArchiveWindow.ReplayHours);
                var labels = BuildTimelineSegmentLabels();

                DateTime cursor;
                bool anchored;
                if (timeshiftActive)
                {
                    cursor = _shell.TimeshiftMin.AddSeconds(_shell.TimeshiftCursorSec);
                    anchored = true;
                }
                else if (_shell.PlaybackMode == PlaybackMode.Replay || _shell.PlaybackMode == PlaybackMode.RecordingPlayback)
                {
                    cursor = _shell.GetPlaybackLocalTime() ?? now;
                    anchored = true;
                }
                else
                {
                    // Plain live: the meter keeps the engine's own 0..duration mapping, only the strip follows "now".
                    cursor = now;
                    anchored = false;
                }

                var list = new List<TimelineProgramme>(programs.Count);
                DateTime previousDay = DateTime.MinValue;
                foreach (var p in programs)
                {
                    if (p.End <= p.Start) continue;
                    bool withDate = previousDay == DateTime.MinValue || p.Start.Date != previousDay;
                    list.Add(new TimelineProgramme
                    {
                        Name = p.Title ?? string.Empty,
                        Start = p.Start,
                        End = p.End,
                        TimeText = TimelineStripMetrics.FormatClock(p.Start, withDate),
                        CanPlay = catchupAvailable && p.End > windowFrom && p.Start < windowTo,
                        IsCurrent = cursor >= p.Start && cursor < p.End,
                        IsLive = now >= p.Start && now < p.End
                    });
                    previousDay = p.Start.Date;
                }

                if (list.Count == 0) { ApplyTimelineState(null); return; }

                ApplyTimelineState(new OverlayTimelineState
                {
                    Programmes = list,
                    Cursor = cursor,
                    ProgrammeAnchored = anchored,
                    Now = now,
                    ReplayAvailable = catchupAvailable,
                    ReplayFloor = replayFloor,
                    SegmentLabels = labels,
                    Signature = (channel.TvgId ?? channel.Name ?? string.Empty) + "|" + OverlayTimelineState.BuildSignature(list)
                });
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Overlay] timeline sync failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves the four segment-state captions once per push, so the timeline control (and its hover bubble)
        /// never reaches into the resource dictionaries itself. Missing keys fall back to the built-in zh-CN words.
        /// </summary>
        static TimelineSegmentLabels BuildTimelineSegmentLabels()
        {
            string Pick(string key, string fallback)
            {
                try
                {
                    var value = System.Windows.Application.Current?.TryFindResource(key) as string;
                    return string.IsNullOrEmpty(value) ? fallback : value;
                }
                catch { return fallback; }
            }

            return new TimelineSegmentLabels(
                Pick("EPG_Status_Live", "直播"),
                Pick("EPG_Status_Playback", "回看"),
                Pick("EPG_Status_Timeshift", "时移"),
                Pick("EPG_Status_Scheduled", "预约"))
            {
                Unavailable = Pick("Timeline_SegmentUnavailable", "不可回看"),
            };
        }

        /// <summary>
        /// Fans one timeline snapshot out to every bar that is currently built. The windowed bar decides for
        /// itself whether that snapshot means "EPG timeline" or "keep the standard progress bar" (a channel
        /// without a schedule, or the standard style in Settings). The call is idempotent per state: each control
        /// rebuilds its strip only when the signature changes, so the every-tick push stays cheap.
        /// </summary>
        void ApplyTimelineState(OverlayTimelineState? state)
        {
            // VOD has no channel schedule: its timeline must be the plain meter with the episode duration,
            // never the EPG band (which is built around "now" on the channel's schedule).
            var forceStandard = _shell.PlaybackMode == LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.PlaybackMode.Vod;
            ApplyWindowedTimelineSnapshot(forceStandard ? null : state);
            try { _overlayManager?.OverlayWpf?.SetForceStandardBar(forceStandard); } catch { }
            try { _overlayManager?.OverlayWpf?.SetTimelineState(forceStandard ? null : state); } catch { }
        }

        /// <summary>Per-tick progress for every bar: the standard meter, the EPG band and the fullscreen overlay.</summary>
        void ApplyTimeToBars(double current, double duration)
        {
            try { SeekBarWindowed?.SetTime(current, duration); } catch { }
            try { _overlayManager?.OverlayWpf?.SetTime(current, duration); } catch { }
            try { TimelineWindowed?.SetTime(current, duration); } catch { }
        }

        /// <summary>Timeshift window bounds for the hosted EPG timelines.</summary>
        void ApplyTimeshiftRangeToBars(DateTime min, DateTime max)
        {
            try { _overlayManager?.OverlayWpf?.SetTimeshiftRange(min, max); } catch { }
            try { TimelineWindowed?.SetTimeshiftRange(min, max); } catch { }
        }

        /// <summary>
        /// Timeshift wall-clock labels. Only the fullscreen overlay owns the elapsed/duration labels; the windowed
        /// bar draws the same information from the shell's own bindings, so nothing is pushed to it here.
        /// </summary>
        void ApplyTimeshiftLabelsToBars(DateTime cursor, DateTime now, bool seeking)
        {
            try { _overlayManager?.OverlayWpf?.SetTimeshiftLabels(cursor, now, seeking); } catch { }
        }

        void InitializeViewModel(IPlayerEngine playerEngine)
        {
            _epgService = new EpgService();
            _recordingManager = new LibmpvIptvClient.Architecture.Presentation.View.MainWindowRecordingManager(this, _shell, _epgService);
            _epgManager = new LibmpvIptvClient.Architecture.Presentation.View.MainWindowEpgManager(this, _shell, _overlayManager, _epgService);

            Services.ScheduledRecordingManager.Instance.StopOwnedRecordingRequested += (sender, id) =>
            {
                Dispatcher.BeginInvoke(new Action(() => { try { _recordingManager?.StopOwnedRecording(id); } catch { } }));
            };

            _shell.InitializeServices();
            _shell.SetHttpClient(_http);

            _shell.InjectServices(
                _epgService,
                playerEngine,
                _userDataStore,
                (cur, tot) => ApplyTimeToBars(cur, tot),
                (min, max) => ApplyTimeshiftRangeToBars(min, max),
                (cursor, max, seeking) => ApplyTimeshiftLabelsToBars(cursor, max, seeking),
                () => { try { PushOverlayTimelineState(); } catch { } }
            );

            _shell.Volume = AppSettings.Current.Volume;
            try
            {
                // Restore the last mute choice; the setter pushes it straight into mpv.
                _shell.IsMuted = AppSettings.Current.IsMuted;
                UpdateMuteIcon(_shell.IsMuted);
            }
            catch { }

            // 初始化 Web 遥控器服务
            try
            {
                LibmpvIptvClient.Services.WebRemote.WebRemoteManager.Initialize(
                    _shell, CreateWebVodDesktopHost(), _vodCoordinator, _vodResumeStore, _shell.VodDock.FavoriteStore, _vodSkipStore);
            }
            catch { }
            try { LibmpvIptvClient.Services.WebRemote.WebRemoteManager.SetToggleFullscreenCallback(ToggleFullscreenFromManager); } catch { }

            _shell.ChannelPlaybackActions.RequestEpgRefresh += () => { try { ListEpg.Items.Refresh(); } catch { } };
            _shell.ChannelPlaybackActions.RequestHistoryRefresh += () => { try { ListHistory.ItemsSource = _userDataStore.GetHistory(); } catch { } };
            _shell.ChannelPlaybackActions.RequestEpgReload += (ch, focusTime) =>
            {
                try
                {
                    if (EpgPanel.Visibility != Visibility.Visible) return;
                    if (focusTime.HasValue) _epgManager?.RefreshEpgListWithFocus(ch, focusTime.Value, true);
                    else _epgManager?.RefreshEpgList(ch);
                }
                catch { }
            };
            _shell.ChannelPlaybackActions.RequestVideoShow += () => { try { PlaceholderPanel.Visibility = Visibility.Collapsed; VideoHost.Visibility = Visibility.Visible; Diagnostics.Logger.Debug("[Playback] 已切换到视频显示区域，等待首帧"); } catch (Exception ex) { Diagnostics.Logger.Error($"[Playback] 切换视频显示区域失败: {ex.Message}"); } };

            _shell.RecordingPlaybackActions.RequestEpgRefresh += () => { try { ListEpg.Items.Refresh(); } catch { } };
            _shell.RecordingPlaybackActions.RequestVideoShow += () => { try { PlaceholderPanel.Visibility = Visibility.Collapsed; VideoHost.Visibility = Visibility.Visible; } catch { } };
            _shell.RecordingPlaybackActions.RequestPlayModeChoice = (canNetwork, canLocal) =>
            {
                try
                {
                    var title = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Play_Mode_Title", "播放方式");
                    string desc;
                    if (canLocal && canNetwork)
                        desc = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Play_Mode_Desc_Both", "此录播同时存在网络与本地，请选择播放方式");
                    else if (canNetwork)
                        desc = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Play_Mode_Desc_RemoteOnly", "此录播仅有网络版本");
                    else
                        desc = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_Recordings_Play_Mode_Desc_LocalOnly", "此录播仅有本地版本");
                    var yesLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Btn_Play_Remote", "网络");
                    var noLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Btn_Play_Local", "本地");
                    var choice = LibmpvIptvClient.ModernMessageBox.ShowCustom(this, desc, title, yesLabel, noLabel, canNetwork, canLocal);
                    return System.Threading.Tasks.Task.FromResult(choice);
                }
                catch { return System.Threading.Tasks.Task.FromResult<bool?>(null); }
            };

            _shell.MenuActions.RequestLoadChannels += (url) => { try { _ = _shell.LoadChannels(url); } catch { } };
            _shell.MenuActions.RequestLoadSingleStream += (url) => { try { _shell.LoadSingleStream(url); } catch { } };
            _shell.MenuActions.RequestFccUpdate += (on) => { try { _overlayManager.OverlayWpf?.SetFcc(on); } catch { } };
            _shell.MenuActions.RequestUdpUpdate += (on) => { try { _overlayManager.OverlayWpf?.SetUdp(on); } catch { } };
            _shell.WindowStateActions.RequestChannelNumberOverlay += (number) => { try { _overlayManager.ShowChannelNumber(number); } catch { } };
            _shell.MenuActions.RequestDeinterlaceUpdate += (on) => { try { /* 立即生效已在 ToggleDeinterlace 完成 */ } catch { } };
            _shell.MenuActions.RequestEpgToggle += (on) => { try { CbEpg.IsChecked = on; CbEpg_Click(CbEpg, new RoutedEventArgs()); } catch { } };
            _shell.MenuActions.RequestMinimalToggle += (on) => { try { _shell.IsMinimalMode = on; } catch { } };
            _shell.MenuActions.RequestRefreshM3uList += () => { try { Dispatcher.InvokeAsync(() => { _isRefreshingM3uList = true; CbM3uList.ItemsSource = null; CbM3uList.ItemsSource = AppSettings.Current.SavedSources; var sel = AppSettings.Current.SavedSources?.FirstOrDefault(s => s.IsSelected); CbM3uList.SelectedItem = sel; _isRefreshingM3uList = false; }); } catch { _isRefreshingM3uList = false; } };
            _shell.ShortcutActions.RequestDebugWindow += () => BtnDebug_Click(this, new RoutedEventArgs());
            _shell.ShortcutActions.RequestToggleFullscreen += (on) => ToggleFullscreen(on);
            _shell.ShortcutActions.RequestToggleDrawer += () =>
            {
                CbDrawer.IsChecked = !(CbDrawer.IsChecked == true);
                CbDrawer_Click(CbDrawer, new RoutedEventArgs());
            };
            _shell.ShortcutActions.RequestToggleEpg += () =>
            {
                CbEpg.IsChecked = !(CbEpg.IsChecked == true);
                CbEpg_Click(CbEpg, new RoutedEventArgs());
            };
            _shell.ShortcutActions.RequestToggleRealtimeSubtitle += () =>
            {
                SetRealtimeSubtitleEnabled(!_realtimeSubtitleRunning);
            };
            _shell.ShortcutActions.RequestOpenFile += () => _shell.MenuActions.OpenFile();
            _shell.ShortcutActions.RequestOpenUrl += () => _shell.MenuActions.OpenUrl();
            _shell.ShortcutActions.RequestAddM3uFile += () => _shell.MenuActions.AddM3uFile();
            _shell.ShortcutActions.RequestAddM3uUrl += () => _shell.MenuActions.AddM3uUrl();
            _shell.ShortcutActions.RequestManageM3u += () => { LibmpvIptvClient.Helpers.M3uWindowManager.OpenOrActivate(); };
            _shell.ShortcutActions.RequestRefreshChannels += () => {
                var selected = AppSettings.Current.SavedSources?.FirstOrDefault(s => s.IsSelected);
                // F5 is an explicit refresh: bypass the M3U cache TTL like the app menu does.
                if (selected != null) _ = _shell.ForceRefreshChannels(selected.Url);
            };
            _shell.ShortcutActions.RequestVolumeUp += () => AdjustVolumeByWheel(120);
            _shell.ShortcutActions.RequestVolumeDown += () => AdjustVolumeByWheel(-120);
            _shell.ShortcutActions.RequestToggleMinimalMode += (on) => _shell.MenuActions.ToggleMinimalMode(on);
            _shell.ShortcutActions.RequestOpenSettings += () => OpenSettings();
            // The VOD drawer shares the right-hand panel column with the channel list: opening it hands
            // the slot over and widens the window the same way the channel drawer does, so the video
            // keeps its size; closing it gives the slot back to the channel list when that was open.
            _shell.VodDock.PropertyChanged += OnVodDrawerVisibleChanged;
            // The dock's footer link belongs to the VOD settings section, not the first tab.
            _shell.VodDock.ManageSitesRequested += () => OpenSettings(SettingsWindow.VodTabIndex);
            _shell.VodDock.PlaybackProxySettingsRequested += () => OpenSettings(SettingsWindow.VodTabIndex);
            _shell.ShortcutActions.RequestSearchVod += () => { try { VodDock.FocusSearch(); } catch { } };
            InitVodPlayback();
            _shell.UpdateBadge.RequestOpenUpdateFlow += () => _updateCoordinator?.OpenFromBadge();
            _shell.UpdateBadge.Changed += SyncUpdateBadgeToTopOverlay;
            _shell.ShortcutActions.RequestShowShortcuts += () => ShowShortcuts();
            _shell.ShortcutActions.RequestStartRecording += () => { try { _recordingManager?.ToggleRecordNow(); } catch { } };
            _shell.ShortcutActions.RequestOpenMultiScreen += (count) => OpenMultiScreen(count);

            _timer.Interval = TimeSpan.FromMilliseconds(500);
            _timer.Tick += OnTick;
            _timer.Start();

            if (DrawerColumn != null) _shell.DrawerWidth = DrawerColumn.Width.Value;

            try { VideoHost.Visibility = Visibility.Collapsed; } catch { }
        }

        /// <summary>
        /// Keeps the VOD drawer and the channel list sharing the same right-hand column: opening either one
        /// hands the slot over to it and lets the window widen so the video area keeps its width.
        /// </summary>
        void OnVodDrawerVisibleChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod.VodDockViewModel.DrawerVisible)) return;
            try
            {
                if (IsVodDrawerVisible)
                {
                    _channelDrawerBeforeVod = !_shell.IsDrawerCollapsed;
                    if (_channelDrawerBeforeVod) SetDrawerCollapsed(true);
                    else ApplyWindowWidthForPanels();
                }
                else
                {
                    if (_channelDrawerBeforeVod) SetDrawerCollapsed(false);
                    else ApplyWindowWidthForPanels();
                    _channelDrawerBeforeVod = false;
                }
            }
            catch { }
        }

        void InitializeBindings()
        {            ListChannels.SetBinding(System.Windows.Controls.ItemsControl.ItemsSourceProperty, new System.Windows.Data.Binding("FilteredChannels"));
            ListGroups.SetBinding(System.Windows.Controls.ItemsControl.ItemsSourceProperty, new System.Windows.Data.Binding("ChannelGroups"));
            ListFavorites.SetBinding(System.Windows.Controls.ItemsControl.ItemsSourceProperty, new System.Windows.Data.Binding("Favorites"));
            ListHistory.SetBinding(System.Windows.Controls.ItemsControl.ItemsSourceProperty, new System.Windows.Data.Binding("History"));
            TxtCount.SetBinding(System.Windows.Controls.TextBlock.TextProperty, new System.Windows.Data.Binding("FilterCountText"));
            TxtSearch.SetBinding(System.Windows.Controls.TextBox.TextProperty, new System.Windows.Data.Binding("SearchText") { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged });
            _epgManager?.AttachEpgListInteractions();

            _epgTimer.Interval = TimeSpan.FromMinutes(1);
            _epgTimer.Tick += (s, e) => _epgManager?.UpdateEpgDisplay();
            _epgTimer.Start();
            Logger.Info("[App] 应用启动完成");

            try { _userDataStore.Load(); } catch { }
            LocationChanged += (_, __) => PositionMinimalToolbar();
            SizeChanged += (_, __) => PositionMinimalToolbar();
            try { VideoPanel.Resize += (_, __) => PositionMinimalToolbar(); } catch { }
        }

        void ApplyMinimalMode(bool on)
        {
            if (_isApplyingMinimalMode) return;
            _isApplyingMinimalMode = true;
            try
            {
                if (on)
                {
                    _minimalPrevEpgChecked = CbEpg.IsChecked == true;
                    _minimalPrevDrawerCollapsed = _shell.IsDrawerCollapsed;
                    _minimalPrevHeight = Height;
                    _minimalStateCaptured = true;

                    try
                    {
                        CbEpg.IsChecked = false;
                        CbEpg_Click(CbEpg, new RoutedEventArgs());
                    }
                    catch { }

                    try
                    {
                        _shell.IsDrawerCollapsed = true;
                        if (CbDrawer != null) CbDrawer.IsChecked = false;
                    }
                    catch { }

                    try { DrawerPanel.Visibility = Visibility.Collapsed; } catch { }

                    // Minimal mode shows the playback area only, so the window shrinks to the same
                    // video area width the normal layout uses instead of absorbing the freed panels.
                    // A size the user picked while in minimal mode before is restored as-is.
                    if (!_shell.WindowStateActions.IsFullscreen && WindowState == WindowState.Normal)
                    {
                        try
                        {
                            var saved = AppSettings.Current;
                            var width = saved?.MinimalWindowWidth is >= 200 and <= 10000
                                ? saved.MinimalWindowWidth.Value
                                : Helpers.PanelWindowLayout.MinimalWindowWidth(_baseWindowWidth);
                            var height = saved?.MinimalWindowHeight is >= 150 and <= 10000
                                ? saved.MinimalWindowHeight.Value
                                : Height;
                            Width = width;
                            Height = height;
                        }
                        catch { }
                    }
                    
                    try
                    {
                        if (!_shell.WindowStateActions.IsFullscreen && WindowState != WindowState.Minimized)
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
                            // The windowed minimal top bar floats over the video: keep the dark overlay palette
                            // like fullscreen so its background matches dark mode in both themes.
                            try { Helpers.FullscreenOverlayTheme.UseDarkPalette(topOverlay, true); } catch { }
                            _shell.WindowStateActions.TopOverlay = topOverlay;
                            _shell.OverlayBindingActions.BindTopOverlay(topOverlay, new TopOverlayBindingContext(
                                Minimize: () => BtnMin_Click(this, new RoutedEventArgs()),
                                MaximizeRestore: () => BtnMax_Click(this, new RoutedEventArgs()),
                                CloseWindow: () => Close(),
                                ExitApp: () => _shell.MenuActions.ExitApp(),
                                FullscreenToggle: () => ToggleFullscreen(true),
                                OpenFile: () => _shell.MenuActions.OpenFile(),
                                OpenUrl: () => _shell.MenuActions.OpenUrl(),
                                OpenSettings: () => OpenSettings(),
                                AddM3u: () => _shell.MenuActions.AddM3uUrl(),
                                AddM3uFile: () => _shell.MenuActions.AddM3uFile(),
                                LoadM3u: (src) => _shell.MenuActions.LoadM3u(src),
                                EditM3u: (src) => _shell.MenuActions.EditM3u(src),
                                FccChanged: (val) => _shell.MenuActions.ToggleFcc(val),
                                UdpChanged: (val) => _shell.MenuActions.ToggleUdp(val),
                                EpgToggled: (val) => { CbEpg.IsChecked = val; CbEpg_Click(CbEpg, new RoutedEventArgs()); },
                                DrawerToggled: (visible) => SetDrawerCollapsed(!visible),
                                MinimalModeChanged: (val) => _shell.MenuActions.ToggleMinimalMode(val),
                                DeinterlaceChanged: (val) => _shell.MenuActions.ToggleDeinterlace(val),
                                TopmostChanged: (val) => { Topmost = val; _overlayManager.SyncOverlayWindowTopmost(); },
                                IsUdpEnabled: () => AppSettings.Current.EnableUdpOptimization,
                                IsTopmost: () => Topmost,
                                IsEpgVisible: () => CbEpg.IsChecked == true,
                                IsDrawerVisible: () => !_shell.IsDrawerCollapsed,
                                IsMinimalMode: () => _shell.IsMinimalMode,
                                GetCurrentAspectRatio: () => _shell.CurrentAspect,
                                RatioChanged: (val) => { _shell.CurrentAspect = val; LibmpvIptvClient.Helpers.MenuBuilder.SetCurrentAspectRatio(val); LibmpvIptvClient.Helpers.MenuBuilder.RefreshAllRatioChecks(val); _shell.PlayerEngine?.SetAspectRatio(val); _overlayManager.SetOverlayAspectRatio(val); },
                                GetCurrentSpeed: () => _shell.PlaybackSpeed,
                                SpeedChanged: (sp) => { if (!MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(_shell.PlaybackMode)) return; _shell.PlaybackSpeed = sp; LibmpvIptvClient.Helpers.MenuBuilder.SetCurrentSpeed(sp); LibmpvIptvClient.Helpers.MenuBuilder.RefreshAllSpeedChecks(sp); try { _overlayManager.OverlayWpf?.SetSpeed(sp); } catch { } },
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
                            OpenMultiScreen: (count) => OpenMultiScreen(count),
                            RealtimeSubtitleToggled: (val) => SetRealtimeSubtitleEnabled(val),
                            IsRealtimeSubtitleVisible: () => _realtimeSubtitleRunning
                        ));
                            try { _shell.WindowStateActions.TopOverlay.Height = 28; } catch { }
                            try { _shell.WindowStateActions.TopOverlay.Show(); } catch { }
                            try { _overlayManager.PositionTopOverlay(); } catch { }
                            try { _shell.WindowStateActions.TopOverlay.SyncWindowVisual(false, WindowState, _shell.IsMinimalMode); } catch { }
                            SyncUpdateBadgeToTopOverlay();
                        }
                    }
                    catch { }
                }
                else
                {
                    // The minimal window size is a preference of its own: remember it before the
                    // normal layout replaces it, so reopening minimal keeps the user's size.
                    try { RememberMinimalWindowSize(); } catch { }

                    if (_minimalStateCaptured)
                    {
                        try
                        {
                            CbEpg.IsChecked = _minimalPrevEpgChecked;
                            CbEpg_Click(CbEpg, new RoutedEventArgs());
                        }
                        catch { }

                        try
                        {
                            _shell.IsDrawerCollapsed = _minimalPrevDrawerCollapsed;
                            if (CbDrawer != null) CbDrawer.IsChecked = !_shell.IsDrawerCollapsed;
                        }
                        catch { }
                    }

                    try { DrawerPanel.Visibility = _shell.IsDrawerCollapsed ? Visibility.Collapsed : Visibility.Visible; } catch { }
                    try
                    {
                        if (!_shell.WindowStateActions.IsFullscreen && _shell.WindowStateActions.TopOverlay != null)
                        {
                            _shell.WindowStateActions.TopOverlay.Close();
                            _shell.WindowStateActions.TopOverlay = null;
                        }
                    }
                    catch { }

                    // Restore the normal-layout height captured on entry: a minimal window resized by
                    // the user must not leak its height into the normal playback area.
                    try
                    {
                        if (!_shell.WindowStateActions.IsFullscreen && WindowState == WindowState.Normal &&
                            _minimalPrevHeight is >= 150 and <= 10000)
                        {
                            Height = _minimalPrevHeight;
                        }
                    }
                    catch { }

                    // 恢复窗口宽度：面板状态已还原，按同一套布局重新计算
                    try { ApplyWindowWidthForPanels(); } catch { }
                    try { ApplyWindowHeightForVodPanel(true); } catch { }

                    // 修复 Bug #2：精简模式退出时强制刷新频道列表
                    // 解决 ListBox 虚拟化（Recycling）在 DrawerPanel 隐藏→显示后容器未重新生成的问题
                    try
                    {
                        _shell.ApplyChannelFilter();
                        if (ListChannels != null) ListChannels.Items.Refresh();
                        if (ListGroups != null) ListGroups.Items.Refresh();
                    }
                    catch { }
                }
            }
            finally
            {
                _isApplyingMinimalMode = false;
            }
        }

        void ShowMinimalToolbar()
        {
            if (_shell.WindowStateActions.TopOverlay != null && !_shell.WindowStateActions.IsFullscreen) return;
            if (_shell.WindowStateActions.IsFullscreen) return;
            EnsureMinimalToolbarCreated();
            if (_minimalToolbarPanel == null) return;
            UpdateMinimalToolbarText();
            UpdateMinimalToolbarStyle();
            PositionMinimalToolbar();
            _minimalToolbarPanel.Visible = true;
            try { _minimalToolbarPanel.BringToFront(); } catch { }
            RestartMinimalToolbarHideCountdown();
        }

        void EnsureMinimalToolbarCreated()
        {
            if (_shell.WindowStateActions.TopOverlay != null && !_shell.WindowStateActions.IsFullscreen) return;
            if (_minimalToolbarPanel != null) return;
            try
            {
                var panel = new System.Windows.Forms.Panel
                {
                    Width = 132,
                    Height = 26,
                    Visible = false,
                    BackColor = System.Drawing.Color.FromArgb(230, 16, 16, 16)
                };
                panel.MouseEnter += (_, __) => { _minimalToolbarHovering = true; SetMinimalToolbarHover(true); };
                panel.MouseLeave += (_, __) => { _minimalToolbarHovering = false; SetMinimalToolbarHover(false); };
                panel.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Right;

                var btnFull = new System.Windows.Forms.Button
                {
                    Width = 40,
                    Height = 24,
                    FlatStyle = System.Windows.Forms.FlatStyle.Flat,
                    TabStop = false,
                    UseVisualStyleBackColor = false,
                    TextAlign = System.Drawing.ContentAlignment.MiddleCenter
                };
                btnFull.FlatAppearance.BorderSize = 1;
                btnFull.Left = 0;
                btnFull.Top = 1;
                btnFull.Click += (_, __) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _shell.IsMinimalMode = false;
                    ToggleFullscreen(true);
                }));
                btnFull.MouseEnter += (_, __) => { _minimalToolbarHovering = true; SetMinimalToolbarHover(true); };
                btnFull.MouseLeave += (_, __) => { _minimalToolbarHovering = false; SetMinimalToolbarHover(false); };

                var btnWindow = new System.Windows.Forms.Button
                {
                    Width = 40,
                    Height = 24,
                    FlatStyle = System.Windows.Forms.FlatStyle.Flat,
                    TabStop = false,
                    UseVisualStyleBackColor = false,
                    TextAlign = System.Drawing.ContentAlignment.MiddleCenter,
                    Left = 42,
                    Top = 1
                };
                btnWindow.FlatAppearance.BorderSize = 1;
                btnWindow.Click += (_, __) => Dispatcher.BeginInvoke(new Action(() => _shell.IsMinimalMode = false));
                btnWindow.MouseEnter += (_, __) => { _minimalToolbarHovering = true; SetMinimalToolbarHover(true); };
                btnWindow.MouseLeave += (_, __) => { _minimalToolbarHovering = false; SetMinimalToolbarHover(false); };

                var btnClose = new System.Windows.Forms.Button
                {
                    Width = 40,
                    Height = 24,
                    FlatStyle = System.Windows.Forms.FlatStyle.Flat,
                    TabStop = false,
                    UseVisualStyleBackColor = false,
                    TextAlign = System.Drawing.ContentAlignment.MiddleCenter,
                    Left = 84,
                    Top = 1
                };
                btnClose.FlatAppearance.BorderSize = 1;
                btnClose.Click += (_, __) => Dispatcher.BeginInvoke(new Action(() => BtnClose_Click(this, new RoutedEventArgs())));
                btnClose.MouseEnter += (_, __) => { _minimalToolbarHovering = true; SetMinimalToolbarHover(true); };
                btnClose.MouseLeave += (_, __) => { _minimalToolbarHovering = false; SetMinimalToolbarHover(false); };

                panel.Controls.Add(btnFull);
                panel.Controls.Add(btnWindow);
                panel.Controls.Add(btnClose);

                _minimalToolbarPanel = panel;
                _minimalBtnFullscreen = btnFull;
                _minimalBtnWindow = btnWindow;
                _minimalBtnClose = btnClose;
                try { VideoPanel.Controls.Add(panel); } catch { }
            }
            catch
            {
                _minimalToolbarPanel = null;
                _minimalBtnFullscreen = null;
                _minimalBtnWindow = null;
                _minimalBtnClose = null;
            }
        }

        void HideMinimalToolbar()
        {
            try { _minimalToolbarHideTimer?.Stop(); } catch { }
            try { if (_minimalToolbarPanel != null) _minimalToolbarPanel.Visible = false; } catch { }
        }

        void PositionMinimalToolbar()
        {
            if (_minimalToolbarPanel == null || !_shell.IsMinimalMode) return;
            if (_shell.WindowStateActions.IsFullscreen || VideoPanel == null)
            {
                try { _minimalToolbarPanel.Visible = false; } catch { }
                return;
            }
            try
            {
                var x = Math.Max(8, VideoPanel.Width - _minimalToolbarPanel.Width - 8);
                _minimalToolbarPanel.Left = x;
                _minimalToolbarPanel.Top = 8;
                _minimalToolbarPanel.BringToFront();
            }
            catch { }
        }

        void StartMinimalPointerWatch()
        {
            if (_minimalPointerWatchTimer == null)
            {
                _minimalPointerWatchTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(120)
                };
                _minimalPointerWatchTimer.Tick += (_, __) => PollMinimalPointerMovement();
            }
            _minimalCursorInitialized = false;
            _minimalPointerWatchTimer.Stop();
            _minimalPointerWatchTimer.Start();
        }

        void StopMinimalPointerWatch()
        {
            try { _minimalPointerWatchTimer?.Stop(); } catch { }
            _minimalCursorInitialized = false;
        }

        void PollMinimalPointerMovement()
        {
            if (!_shell.IsMinimalMode) return;
            if (_shell.WindowStateActions.IsFullscreen) return;
            if (!IsVisible) return;
            try
            {
                var pos = System.Windows.Forms.Cursor.Position;
                if (!_minimalCursorInitialized)
                {
                    _minimalLastCursorPos = pos;
                    _minimalCursorInitialized = true;
                    return;
                }
                if (pos == _minimalLastCursorPos) return;
                _minimalLastCursorPos = pos;
                var pt = PointFromScreen(new System.Windows.Point(pos.X, pos.Y));
                if (pt.X < 0 || pt.Y < 0 || pt.X > ActualWidth || pt.Y > ActualHeight) return;
                ShowMinimalToolbar();
            }
            catch { }
        }

        void RestartMinimalToolbarHideCountdown()
        {
            if (_minimalToolbarPanel == null) return;
            if (_minimalToolbarHideTimer == null)
            {
                _minimalToolbarHideTimer = new System.Windows.Forms.Timer
                {
                    Interval = 3000
                };
                _minimalToolbarHideTimer.Tick += (_, __) =>
                {
                    _minimalToolbarHideTimer.Stop();
                    if (_minimalToolbarPanel != null && _shell.IsMinimalMode && !_minimalToolbarHovering)
                    {
                        _minimalToolbarPanel.Visible = false;
                    }
                };
            }
            _minimalToolbarPanel.Visible = true;
            _minimalToolbarHideTimer.Stop();
            _minimalToolbarHideTimer.Start();
        }

        void SetMinimalToolbarHover(bool hover)
        {
            if (_minimalToolbarPanel == null) return;
            if (hover)
            {
                _minimalToolbarPanel.Visible = true;
                try { _minimalToolbarHideTimer?.Stop(); } catch { }
                return;
            }
            RestartMinimalToolbarHideCountdown();
        }

        void UpdateMinimalToolbarText()
        {
            if (_minimalBtnFullscreen != null) _minimalBtnFullscreen.Text = "全";
            if (_minimalBtnWindow != null) _minimalBtnWindow.Text = "窗";
            if (_minimalBtnClose != null) _minimalBtnClose.Text = "关";
        }

        void UpdateMinimalToolbarStyle()
        {
            if (_minimalToolbarPanel == null) return;
            try
            {
                _minimalToolbarPanel.BackColor = System.Drawing.Color.FromArgb(230, 16, 16, 16);
                ApplyMinimalToolbarButtonStyle(_minimalBtnFullscreen);
                ApplyMinimalToolbarButtonStyle(_minimalBtnWindow);
                ApplyMinimalToolbarButtonStyle(_minimalBtnClose);
            }
            catch { }
        }

        void ApplyMinimalToolbarButtonStyle(System.Windows.Forms.Button? btn)
        {
            if (btn == null) return;
            btn.Font = new System.Drawing.Font("Microsoft YaHei UI", 9F, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point);
            btn.BackColor = System.Drawing.Color.FromArgb(255, 36, 36, 36);
            btn.ForeColor = System.Drawing.Color.White;
            btn.FlatAppearance.BorderColor = System.Drawing.Color.FromArgb(255, 255, 255);
            btn.FlatAppearance.MouseOverBackColor = System.Drawing.Color.FromArgb(255, 72, 72, 72);
            btn.FlatAppearance.MouseDownBackColor = System.Drawing.Color.FromArgb(255, 96, 96, 96);
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
        static extern bool GetWindowRectForVideoResize(IntPtr hWnd, out SnapNativeRect lpRect);

        /// <summary>
        /// Maps a point on the WinForms video surface to HTLEFT/HTRIGHT only when the video surface
        /// actually reaches that edge of the top-level window (panels closed). When a side panel is
        /// open the point is inside the window, so normal video clicks are untouched.
        /// </summary>
        int ResolveVideoWindowResizeHit(int panelX, int panelY)
        {
            try
            {
                if (_shell.WindowStateActions.IsFullscreen) return 0;
                if (WindowState != System.Windows.WindowState.Normal) return 0;
                if (VideoPanel == null || !VideoPanel.IsHandleCreated) return 0;
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return 0;
                if (!GetWindowRectForVideoResize(hwnd, out var rect)) return 0;

                var screen = VideoPanel.PointToScreen(new System.Drawing.Point(panelX, panelY));
                var dpiScale = 1.0;
                try
                {
                    var source = PresentationSource.FromVisual(this);
                    if (source?.CompositionTarget != null) dpiScale = source.CompositionTarget.TransformToDevice.M11;
                }
                catch { }
                var grip = Math.Max(1, (int)Math.Round(MinimalResizeGrip * dpiScale));

                if (screen.X <= rect.Left + grip) return HTLEFT;
                if (screen.X >= rect.Right - grip) return HTRIGHT;
                return 0;
            }
            catch
            {
                return 0;
            }
        }

        void UpdateVideoWindowResizeCursor(int panelX, int panelY)
        {
            try
            {
                if (VideoPanel == null) return;
                var hit = ResolveVideoWindowResizeHit(panelX, panelY);
                VideoPanel.Cursor = hit == HTLEFT || hit == HTRIGHT
                    ? System.Windows.Forms.Cursors.SizeWE
                    : System.Windows.Forms.Cursors.Default;
            }
            catch { }
        }

        /// <summary>Starts a native resize of the top-level window using the main window's HWND.</summary>
        void BeginWindowResizeFromHitTest(int hit)
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                ReleaseCapture();
                SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)hit, IntPtr.Zero);
            }
            catch { }
        }

        bool BeginWindowResizeFromVideo(int x, int y)
        {
            if (WindowState != WindowState.Normal) return false;
            if (VideoPanel == null) return false;
            var hit = ResolveResizeHitTest(x, y, VideoPanel.Width, VideoPanel.Height);
            if (hit == 0) return false;
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return false;
                ReleaseCapture();
                SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)hit, IntPtr.Zero);
                return true;
            }
            catch
            {
                return false;
            }
        }

        bool BeginWindowResizeFromWindowPoint(double x, double y)
        {
            if (WindowState != WindowState.Normal) return false;
            var hit = ResolveResizeHitTest((int)x, (int)y, (int)ActualWidth, (int)ActualHeight);
            if (hit == 0) return false;
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return false;
                ReleaseCapture();
                SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)hit, IntPtr.Zero);
                return true;
            }
            catch
            {
                return false;
            }
        }

        int ResolveResizeHitTest(int x, int y, int width, int height)
        {
            bool left = x <= MinimalResizeGrip;
            bool right = x >= Math.Max(0, width - MinimalResizeGrip);
            bool top = y <= MinimalResizeGrip;
            bool bottom = y >= Math.Max(0, height - MinimalResizeGrip);

            if (left && top) return HTTOPLEFT;
            if (right && top) return HTTOPRIGHT;
            if (left && bottom) return HTBOTTOMLEFT;
            if (right && bottom) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            return 0;
        }

        void UpdateMinimalResizeCursor(System.Windows.Point pt)
        {
            if (!_shell.IsMinimalMode || _shell.WindowStateActions.IsFullscreen || WindowState != WindowState.Normal)
            {
                if (Cursor == System.Windows.Input.Cursors.SizeWE || Cursor == System.Windows.Input.Cursors.SizeNS || Cursor == System.Windows.Input.Cursors.SizeNWSE || Cursor == System.Windows.Input.Cursors.SizeNESW) Cursor = null;
                try { if (VideoPanel != null) VideoPanel.Cursor = System.Windows.Forms.Cursors.Default; } catch { }
                return;
            }
            int hit = ResolveResizeHitTest((int)pt.X, (int)pt.Y, (int)ActualWidth, (int)ActualHeight);
            if (hit == HTLEFT || hit == HTRIGHT)
            {
                Cursor = System.Windows.Input.Cursors.SizeWE;
                try { if (VideoPanel != null) VideoPanel.Cursor = System.Windows.Forms.Cursors.SizeWE; } catch { }
                return;
            }
            if (hit == HTTOP || hit == HTBOTTOM)
            {
                Cursor = System.Windows.Input.Cursors.SizeNS;
                try { if (VideoPanel != null) VideoPanel.Cursor = System.Windows.Forms.Cursors.SizeNS; } catch { }
                return;
            }
            if (hit == HTTOPLEFT || hit == HTBOTTOMRIGHT)
            {
                Cursor = System.Windows.Input.Cursors.SizeNWSE;
                try { if (VideoPanel != null) VideoPanel.Cursor = System.Windows.Forms.Cursors.SizeNWSE; } catch { }
                return;
            }
            if (hit == HTTOPRIGHT || hit == HTBOTTOMLEFT)
            {
                Cursor = System.Windows.Input.Cursors.SizeNESW;
                try { if (VideoPanel != null) VideoPanel.Cursor = System.Windows.Forms.Cursors.SizeNESW; } catch { }
                return;
            }
            if (Cursor == System.Windows.Input.Cursors.SizeWE || Cursor == System.Windows.Input.Cursors.SizeNS || Cursor == System.Windows.Input.Cursors.SizeNWSE || Cursor == System.Windows.Input.Cursors.SizeNESW) Cursor = null;
            try { if (VideoPanel != null) VideoPanel.Cursor = System.Windows.Forms.Cursors.Default; } catch { }
        }

        void BeginWindowDragFromVideo()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                ReleaseCapture();
                SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
            catch { }
        }

        void InitializeAutoLoad()
        {
            _startupManager?.InitializeAutoLoad();
        }
    }
}
