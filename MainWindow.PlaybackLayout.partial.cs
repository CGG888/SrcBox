using System;
using System.Windows;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Services.Vod;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        // ----- VOD dock below the bottom bar: grow/shrink the window externally so the video keeps its height -----
        double _baseWindowHeight = double.NaN;
        double _panelAppliedHeight = double.NaN;
        double _vodDockExtraHeight;
        internal bool SuppressPanelLayoutPersistence { get; set; }

        // ----- VOD playback auto-collapses the EPG / channel list, then restores the user's layout -----
        bool _vodPanelsAutoCollapsed;
        bool _savedEpgOpenBeforeVod;
        bool _savedDrawerOpenBeforeVod;

        // ----- Video top info overlay auto-hide -----
        readonly DispatcherTimer _videoInfoHideTimer = new DispatcherTimer();
        bool _playbackLayoutInitialized;

        readonly VodSkipStore _vodSkipStore = new VodSkipStore();

        internal void InitPlaybackLayoutHelpers()
        {
            if (_playbackLayoutInitialized) return;
            _playbackLayoutInitialized = true;

            _videoInfoHideTimer.Interval = TimeSpan.FromSeconds(GetConfiguredOverlayHideSeconds());
            _videoInfoHideTimer.Tick += (_, __) =>
            {
                _videoInfoHideTimer.Stop();
                if (!_shell.PlaybackInfoVisible || _shell.IsPaused ||
                    NormalizeOverlayDisplayMode(AppSettings.Current.OverlayDisplay) != OverlayDisplayMode.Timed)
                    return;
                HideVideoInfoOverlay();
            };

            _shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainShellViewModel.PlaybackInfoVisible) ||
                    e.PropertyName == nameof(MainShellViewModel.IsPaused) ||
                    e.PropertyName == nameof(MainShellViewModel.IsMinimalMode) ||
                    e.PropertyName == nameof(MainShellViewModel.PlaybackMode))
                {
                    UpdateVideoInfoOverlayVisibility();
                }
            };

            // Closed clicks on the main window (title bar, EPG, channel list, dock, bottom bar):
            // only the video area/popup may wake the overlay, and a click outside the popup dismisses it.
            PreviewMouseDown += (_, __) => CloseVideoInfoOverlayOnOutsideClick();
            VideoArea.PreviewMouseMove += (_, __) => OnVideoOverlayPointerActivity();
            VideoArea.PreviewMouseDown += (_, __) => CloseVideoInfoOverlayOnOutsideClick();
            try
            {
                // The WinForms video panel receives its own mouse events, so WPF PreviewMouseMove alone
                // does not wake the overlay while the pointer is over the video picture.
                VideoPanel.MouseMove += (_, __) => OnVideoOverlayPointerActivity();
                VideoPanel.MouseDown += (_, __) => CloseVideoInfoOverlayOnOutsideClick();
            }
            catch { }
            VideoArea.SizeChanged += (_, __) =>
            {
                try
                {
                    if (VideoInfoOverlayPopup.IsOpen) VideoInfoOverlayPopup.Width = Math.Max(0, VideoArea.ActualWidth);
                }
                catch { }
            };
            StateChanged += (_, __) =>
            {
                UpdateVideoInfoOverlayVisibility();
                ApplyWindowHeightForVodPanel();
            };
            LocationChanged += (_, __) => HideVideoInfoOverlay();
            SizeChanged += (_, __) => HideVideoInfoOverlay();
            Deactivated += (_, __) => HideVideoInfoOverlay();
            Activated += (_, __) => UpdateVideoInfoOverlayVisibility();
            Closed += (_, __) => HideVideoInfoOverlay();
            try { VideoInfoOverlayPopup.PlacementTarget = VideoArea; } catch { }
            VodDockHost.SizeChanged += (_, __) => ApplyWindowHeightForVodPanel();
            try { _shell.VodDock.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(VodDockViewModel.ShowDock)) ApplyWindowHeightForVodPanel(); }; } catch { }
            ApplyVideoOverlaySettings();
            InitPlaybackNoticeOverlay();
        }

        static OverlayDisplayMode NormalizeOverlayDisplayMode(OverlayDisplayMode mode)
        {
            return mode == OverlayDisplayMode.AlwaysShow || mode == OverlayDisplayMode.AlwaysHide
                ? mode
                : OverlayDisplayMode.Timed;
        }

        static int GetConfiguredOverlayHideSeconds()
        {
            return Math.Clamp(AppSettings.Current?.OverlayHideSeconds ?? 2, 1, 60);
        }

        internal void ApplyVideoOverlaySettings()
        {
            try
            {
                _videoInfoHideTimer.Interval = TimeSpan.FromSeconds(GetConfiguredOverlayHideSeconds());
                Diagnostics.Logger.Debug($"[Overlay] 视频信息浮层设置已应用 mode={NormalizeOverlayDisplayMode(AppSettings.Current?.OverlayDisplay ?? OverlayDisplayMode.Timed)} hideSeconds={GetConfiguredOverlayHideSeconds()}");
                UpdateVideoInfoOverlayVisibility();
            }
            catch { }
        }

        internal void UpdateVideoInfoOverlayVisibility()
        {
            try
            {
                var mode = NormalizeOverlayDisplayMode(AppSettings.Current?.OverlayDisplay ?? OverlayDisplayMode.Timed);
                if (_isBrowsing ||
                    mode == OverlayDisplayMode.AlwaysHide ||
                    !_shell.PlaybackInfoVisible ||
                    _shell.IsMinimalMode ||
                    _shell.WindowStateActions.IsFullscreen ||
                    WindowState == WindowState.Minimized ||
                    !IsVisible ||
                    !IsActive ||
                    IsVideoInfoOverlayCoveredByOtherApp())
                {
                    _videoInfoHideTimer.Stop();
                    HideVideoInfoOverlay();
                    return;
                }

                ShowVideoInfoOverlay();
                if (mode == OverlayDisplayMode.AlwaysShow || _shell.IsPaused)
                {
                    _videoInfoHideTimer.Stop();
                }
                else
                {
                    _videoInfoHideTimer.Stop();
                    _videoInfoHideTimer.Interval = TimeSpan.FromSeconds(GetConfiguredOverlayHideSeconds());
                    _videoInfoHideTimer.Start();
                }
            }
            catch { }
        }

        /// <summary>
        /// The info overlay is hosted in a WPF Popup, whose native window is always top-most.
        /// Only show it while the player itself is the window at the overlay's position.
        /// </summary>
        bool IsVideoInfoOverlayCoveredByOtherApp()
        {
            try
            {
                var width = VideoArea.ActualWidth;
                var height = VideoArea.ActualHeight;
                if (width <= 0 || height <= 0 || !VideoArea.IsVisible) return false;
                return Helpers.PlayerOverlayGuard.IsAnyPointCoveredByOtherProcess(
                    this,
                    VideoArea.PointToScreen(new System.Windows.Point(width * 0.1, 16)),
                    VideoArea.PointToScreen(new System.Windows.Point(width * 0.5, 16)),
                    VideoArea.PointToScreen(new System.Windows.Point(width * 0.9, 16)));
            }
            catch
            {
                return false;
            }
        }

        void ShowVideoInfoOverlay()
        {
            try
            {
                var wasOpen = VideoInfoOverlayPopup.IsOpen;
                VideoInfoOverlayPopup.Width = Math.Max(0, VideoArea.ActualWidth);
                if (!VideoInfoOverlayPopup.IsOpen) VideoInfoOverlayPopup.IsOpen = true;
                if (!wasOpen)
                {
                    Diagnostics.Logger.Debug($"[Overlay] 视频信息浮层显示 mode={NormalizeOverlayDisplayMode(AppSettings.Current?.OverlayDisplay ?? OverlayDisplayMode.Timed)}");
                }
            }
            catch { }
        }

        void HideVideoInfoOverlay()
        {
            try
            {
                if (VideoInfoOverlayPopup.IsOpen)
                {
                    VideoInfoOverlayPopup.IsOpen = false;
                    Diagnostics.Logger.Debug("[Overlay] 视频信息浮层隐藏");
                }
            }
            catch { }
        }

        void OnVideoOverlayPointerActivity()
        {
            if (!_playbackLayoutInitialized) return;
            if (!_shell.PlaybackInfoVisible) return;
            UpdateVideoInfoOverlayVisibility();
        }

        void CloseVideoInfoOverlayOnOutsideClick()
        {
            try
            {
                if (!VideoInfoOverlayPopup.IsOpen) return;
                var mode = NormalizeOverlayDisplayMode(AppSettings.Current?.OverlayDisplay ?? OverlayDisplayMode.Timed);
                if (mode != OverlayDisplayMode.Timed) return;
                if (VideoInfoOverlay.IsMouseOver) return;
                _videoInfoHideTimer.Stop();
                HideVideoInfoOverlay();
            }
            catch { }
        }

        void VideoInfoOverlay_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            OnVideoOverlayPointerActivity();
        }

        void VideoInfoOverlay_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            OnVideoOverlayPointerActivity();
        }

        void BtnInfoBackLive_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_shell.PlaybackMode == PlaybackMode.Vod)
                {
                    Diagnostics.Logger.Info($"[Playback] 信息浮层返回直播 mode=Vod title={_shell.VodDock.NowTitle} action=back-to-live");
                    _shell.VodDock.BackToLiveCommand.Execute(null);
                    return;
                }
                if (_shell.PlaybackMode == PlaybackMode.Timeshift)
                {
                    Diagnostics.Logger.Info($"[Playback] 信息浮层返回直播 mode=Timeshift channel={_shell.CurrentChannel?.Name ?? ""} action=back-to-live");
                    _shell.IsTimeshiftActive = false;
                    return;
                }
                if (_shell.CurrentChannel != null)
                {
                    Diagnostics.Logger.Info($"[Playback] 信息浮层返回直播 mode={_shell.PlaybackMode} channel={_shell.CurrentChannel.Name} action=back-to-live");
                    _shell.ChannelPlaybackActions.PlayChannel(_shell.CurrentChannel);
                }
                else
                {
                    Diagnostics.Logger.Warn($"[Playback] 信息浮层返回直播跳过 reason=no_channel mode={_shell.PlaybackMode}");
                }
            }
            catch { }
        }

        void BtnInfoEpg_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CbEpg.IsChecked = !(CbEpg.IsChecked == true);
                Diagnostics.Logger.Info($"[EPG] 信息浮层切换节目指南 visible={CbEpg.IsChecked == true}");
                CbEpg_Click(CbEpg, new RoutedEventArgs());
            }
            catch { }
        }

        void BtnInfoDrawer_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Diagnostics.Logger.Info($"[Channel] 信息浮层切换频道列表 visible={!_shell.IsDrawerCollapsed}");
                SetDrawerCollapsed(!_shell.IsDrawerCollapsed);
            }
            catch { }
        }

        void BtnVodResources_Click(object sender, RoutedEventArgs e)
        {
            OpenVodResourcesFromToolbar();
        }

        void BtnVodResourcesTop_Click(object sender, RoutedEventArgs e)
        {
            OpenVodResourcesFromToolbar();
        }

        internal void OpenVodResourcesFromToolbar()
        {
            try
            {
                var settings = AppSettings.Current?.Vod;
                if (settings != null && settings.Enabled && settings.HasEnabledSites && !settings.HasLegalConsent)
                {
                    var agreed = LibmpvIptvClient.ModernMessageBox.ShowCustom(
                        this,
                        LibmpvIptvClient.Helpers.ResxLocalizer.Get(
                            "Vod_Consent_Message",
                            "点播仅用于播放你自行配置的合法点播接口。软件不内置任何资源站，也不提供影视资源；请确认你有权访问所添加的资源，并自行承担使用责任。默认在系统浏览器中打开站点播放页，是否继续？"),
                        LibmpvIptvClient.Helpers.ResxLocalizer.Get("Vod_Consent_Title", "点播风险须知"),
                        LibmpvIptvClient.Helpers.ResxLocalizer.Get("Vod_Consent_Agree", "我已了解并继续"),
                        LibmpvIptvClient.Helpers.ResxLocalizer.Get("Vod_Consent_Decline", "取消"),
                        true,
                        true);
                    if (agreed != true) return;

                    settings.LegalConsentVersion = VodSettings.CurrentLegalConsentVersion;
                    AppSettings.Current.Save();
                    Diagnostics.Logger.Info($"[App] 已确认点播风险须知 version={VodSettings.CurrentLegalConsentVersion}");
                    _shell.VodDock.OnSettingsChanged();
                }

                Diagnostics.Logger.Info("[App] 打开点播资源 action=open-vod-sites");
                _shell.VodDock.ResourceCommand.Execute(null);
            }
            catch { }
        }

        // ----- Window height for the VOD dock ------------------------------------------------

        internal void InitWindowHeightForVodPanel()
        {
            _baseWindowHeight = Height;
            _panelAppliedHeight = Height;
            _vodDockExtraHeight = 0;
            ApplyWindowHeightForVodPanel(true);
        }

        void ApplyWindowHeightForVodPanel(bool force = false)
        {
            try
            {
                if (double.IsNaN(_baseWindowHeight)) return;
                if (WindowState != WindowState.Normal) return;
                if (_shell.WindowStateActions.IsFullscreen || _shell.IsMinimalMode) return;

                // Only the bottom dock lives inside VodDockHost; drawer mode keeps it empty, so any
                // visible dock height is added outside the window to keep the video height fixed.
                var extra = Math.Max(0, VodDockHost.ActualHeight);
                if (!force && Math.Abs(extra - _vodDockExtraHeight) < 0.5) return;
                _vodDockExtraHeight = extra;
                _panelAppliedHeight = Math.Max(150, _baseWindowHeight + extra);
                Height = _panelAppliedHeight;
            }
            catch { }
        }

        internal void TrackUserHeightResize()
        {
            if (double.IsNaN(_panelAppliedHeight)) return;
            if (Math.Abs(Height - _panelAppliedHeight) < 0.5) return;
            _baseWindowHeight = Math.Max(150, Height - _vodDockExtraHeight);
            _panelAppliedHeight = Height;
        }

        internal void SaveBaseWindowHeight()
        {
            var s = AppSettings.Current;
            if (s == null) return;
            s.WindowHeight = !double.IsNaN(_baseWindowHeight) && _baseWindowHeight >= 150
                ? _baseWindowHeight
                : s.WindowHeight;
        }

        // ----- VOD side-panel auto-collapse/restore -------------------------------------------

        internal void OnPlaybackModeChangedForLayout(PlaybackMode mode)
        {
            try
            {
                if (mode == PlaybackMode.Vod)
                {
                    if (!_vodPanelsAutoCollapsed)
                    {
                        _savedEpgOpenBeforeVod = CbEpg.IsChecked == true;
                        _savedDrawerOpenBeforeVod = !_shell.IsDrawerCollapsed;
                        _vodPanelsAutoCollapsed = true;
                        Diagnostics.Logger.Info($"[App] 点播播放自动收起侧栏 epg={_savedEpgOpenBeforeVod} drawer={_savedDrawerOpenBeforeVod}");
                    }

                    var prev = SuppressPanelLayoutPersistence;
                    SuppressPanelLayoutPersistence = true;
                    try
                    {
                        if (CbEpg.IsChecked == true)
                        {
                            CbEpg.IsChecked = false;
                            CbEpg_Click(CbEpg, new RoutedEventArgs());
                        }
                        if (!_shell.IsDrawerCollapsed)
                        {
                            SetDrawerCollapsed(true);
                        }
                    }
                    finally { SuppressPanelLayoutPersistence = prev; }
                }
                else if (_vodPanelsAutoCollapsed)
                {
                    _vodPanelsAutoCollapsed = false;
                    Diagnostics.Logger.Info($"[App] 退出点播恢复侧栏 epg={_savedEpgOpenBeforeVod} drawer={_savedDrawerOpenBeforeVod}");
                    var prev = SuppressPanelLayoutPersistence;
                    SuppressPanelLayoutPersistence = true;
                    try
                    {
                        if (_savedEpgOpenBeforeVod && CbEpg.IsChecked != true)
                        {
                            CbEpg.IsChecked = true;
                            CbEpg_Click(CbEpg, new RoutedEventArgs());
                        }
                        if (_savedDrawerOpenBeforeVod && _shell.IsDrawerCollapsed)
                        {
                            SetDrawerCollapsed(false);
                        }
                    }
                    finally { SuppressPanelLayoutPersistence = prev; }
                    _savedEpgOpenBeforeVod = false;
                    _savedDrawerOpenBeforeVod = false;
                }
            }
            catch { }
        }

        // ----- VOD per-series skip markers (menu + playback tick) ----------------------------

        internal VodSkipEntry? GetCurrentVodSkipEntry()
        {
            try
            {
                var title = _shell.VodDock.NowPlayingItem?.Title ?? _shell.VodDock.NowTitle;
                if (string.IsNullOrWhiteSpace(title)) return null;
                return _vodSkipStore.Find(title);
            }
            catch { return null; }
        }

        internal void SetVodSkipMarker(bool intro)
        {
            try
            {
                if (!_shell.VodDock.IsVodPlaying) return;
                var item = _shell.VodDock.NowPlayingItem;
                if (item == null) return;
                var pos = _shell.CurrentTimePos;
                var dur = _shell.SeekMaximum;
                if (dur <= 5 || pos < 1 || pos >= dur - 1) return;
                var marker = (int)Math.Floor(pos);
                var current = _vodSkipStore.Find(item.Title);
                var isNewEntry = current == null || (current.IntroSeconds <= 0 && current.OutroSeconds <= 0);
                var entry = current ?? new VodSkipEntry { Key = VodSkipStore.KeyFor(item.Title), Title = item.Title };
                if (intro)
                {
                    if (entry.OutroSeconds > 0 && marker >= entry.OutroSeconds) return;
                    entry.IntroSeconds = marker;
                }
                else
                {
                    if (entry.IntroSeconds > 0 && marker <= entry.IntroSeconds) return;
                    entry.OutroSeconds = marker;
                }
                var enabled = isNewEntry ? true : entry.Enabled;
                _vodSkipStore.Save(entry.Key, entry.Title, entry.IntroSeconds, entry.OutroSeconds, enabled);
                Diagnostics.Logger.Info($"[Playback] 设置点播{(intro ? "片头" : "片尾")}标记 title={entry.Title} marker={marker}s text={FormatVodMarker(marker)} enabled={enabled}");
                _vodIntroSeekApplied = false;
                _vodEndHandled = false;
                _vodPrevTickPos = -1;
                if (!enabled)
                {
                    _shell.VodDock.Notify(Helpers.ResxLocalizer.Get("Vod_Skip_MarkerSavedHint", "标记已保存，开启「跳过片头片尾」后生效"));
                }
                else
                {
                    var hintFormat = intro
                        ? Helpers.ResxLocalizer.Get("Vod_Skip_IntroSavedFormat", "已设置片头 {0}，跳过已开启")
                        : Helpers.ResxLocalizer.Get("Vod_Skip_OutroSavedFormat", "已设置片尾 {0}，跳过已开启");
                    _shell.VodDock.Notify(string.Format(hintFormat, FormatVodMarker(marker)));
                }
            }
            catch { }
        }

        internal void ClearVodSkipMarker(bool intro)
        {
            try
            {
                var entry = GetCurrentVodSkipEntry();
                if (entry == null) return;
                _vodSkipStore.Save(entry.Key, entry.Title,
                    intro ? 0 : entry.IntroSeconds,
                    intro ? entry.OutroSeconds : 0,
                    entry.Enabled);
                Diagnostics.Logger.Info($"[Playback] 清除点播{(intro ? "片头" : "片尾")}标记 title={entry.Title}");
                _vodIntroSeekApplied = false;
                _vodEndHandled = false;
                _vodPrevTickPos = -1;
            }
            catch { }
        }

        internal bool ToggleVodSkipEnabled()
        {
            try
            {
                var entry = GetCurrentVodSkipEntry();
                if (entry == null || (entry.IntroSeconds <= 0 && entry.OutroSeconds <= 0)) return false;
                var on = !entry.Enabled;
                _vodSkipStore.Save(entry.Key, entry.Title, entry.IntroSeconds, entry.OutroSeconds, on);
                Diagnostics.Logger.Info($"[Playback] 点播跳过片头片尾开关 title={entry.Title} enabled={on}");
                _vodIntroSeekApplied = false;
                _vodEndHandled = false;
                _vodPrevTickPos = -1;
                return on;
            }
            catch { return false; }
        }

        internal static string FormatVodMarker(int seconds)
        {
            if (seconds < 0) seconds = 0;
            var ts = TimeSpan.FromSeconds(seconds);
            return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
        }
    }
}
