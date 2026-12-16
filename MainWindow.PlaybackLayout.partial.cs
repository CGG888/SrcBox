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
        bool _videoInfoOverlayHovering;
        bool _playbackLayoutInitialized;

        readonly VodSkipStore _vodSkipStore = new VodSkipStore();

        internal void InitPlaybackLayoutHelpers()
        {
            if (_playbackLayoutInitialized) return;
            _playbackLayoutInitialized = true;

            // Match the existing overlay control bar hide timer (2 seconds).
            _videoInfoHideTimer.Interval = TimeSpan.FromSeconds(2);
            _videoInfoHideTimer.Tick += (_, __) =>
            {
                if (!_shell.PlaybackInfoVisible || _shell.IsPaused || _videoInfoOverlayHovering) return;
                _videoInfoHideTimer.Stop();
                try { VideoInfoOverlay.Visibility = Visibility.Collapsed; } catch { }
            };

            _shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainShellViewModel.PlaybackInfoVisible) ||
                    e.PropertyName == nameof(MainShellViewModel.IsPaused))
                {
                    UpdateVideoInfoOverlayVisibility();
                }
            };

            PreviewMouseMove += (_, __) => OnVideoOverlayPointerActivity();
            PreviewMouseDown += (_, __) => OnVideoOverlayPointerActivity();
            VodDockHost.SizeChanged += (_, __) => ApplyWindowHeightForVodPanel();
            try { _shell.VodDock.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(VodDockViewModel.ShowDock)) ApplyWindowHeightForVodPanel(); }; } catch { }
        }

        internal void UpdateVideoInfoOverlayVisibility()
        {
            try
            {
                if (!_shell.PlaybackInfoVisible)
                {
                    _videoInfoHideTimer.Stop();
                    VideoInfoOverlay.Visibility = Visibility.Collapsed;
                    return;
                }

                VideoInfoOverlay.Visibility = Visibility.Visible;
                if (_shell.IsPaused || _videoInfoOverlayHovering)
                {
                    _videoInfoHideTimer.Stop();
                }
                else
                {
                    _videoInfoHideTimer.Stop();
                    _videoInfoHideTimer.Start();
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

        void VideoInfoOverlay_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _videoInfoOverlayHovering = true;
            _videoInfoHideTimer.Stop();
        }

        void VideoInfoOverlay_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _videoInfoOverlayHovering = false;
            UpdateVideoInfoOverlayVisibility();
        }

        void BtnInfoBackLive_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_shell.PlaybackMode == PlaybackMode.Vod)
                {
                    _shell.VodDock.BackToLiveCommand.Execute(null);
                    return;
                }
                if (_shell.PlaybackMode == PlaybackMode.Timeshift)
                {
                    _shell.IsTimeshiftActive = false;
                    return;
                }
                if (_shell.CurrentChannel != null)
                {
                    _shell.ChannelPlaybackActions.PlayChannel(_shell.CurrentChannel);
                }
            }
            catch { }
        }

        void BtnInfoEpg_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CbEpg.IsChecked = !(CbEpg.IsChecked == true);
                CbEpg_Click(CbEpg, new RoutedEventArgs());
            }
            catch { }
        }

        void BtnInfoDrawer_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CbDrawer_Click(CbDrawer, new RoutedEventArgs());
            }
            catch { }
        }

        void BtnVodResources_Click(object sender, RoutedEventArgs e)
        {
            try
            {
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

                // Drawer mode keeps its compact status bar inside VodDockHost as well, so every
                // visible dock height must be added outside the window to keep the video height fixed.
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
                var entry = _vodSkipStore.Find(item.Title) ?? new VodSkipEntry { Key = VodSkipStore.KeyFor(item.Title), Title = item.Title };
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
                _vodSkipStore.Save(entry.Key, entry.Title, entry.IntroSeconds, entry.OutroSeconds, entry.Enabled);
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
