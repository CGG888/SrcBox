using System;
using System.Windows;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        bool _playbackNoticeLayoutHooked;

        // Hosts the shell's playback health notice above the WinForms video surface.
        internal void InitPlaybackNoticeOverlay()
        {
            if (_playbackNoticeLayoutHooked) return;
            _playbackNoticeLayoutHooked = true;

            _shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainShellViewModel.PlaybackNoticeVisible))
                    UpdatePlaybackNoticePopup();
            };
            LocationChanged += (_, __) => RepositionPlaybackNoticePopup();
            SizeChanged += (_, __) => RepositionPlaybackNoticePopup();
            StateChanged += (_, __) => UpdatePlaybackNoticePopup();
            IsVisibleChanged += (_, __) => UpdatePlaybackNoticePopup();
            Activated += (_, __) => UpdatePlaybackNoticePopup();
            Deactivated += (_, __) => HidePlaybackNoticePopup();
            Closed += (_, __) => HidePlaybackNoticePopup();
            try { PlaybackNoticePopup.PlacementTarget = VideoArea; } catch { }
        }

        bool CanShowPlaybackNoticePopup()
        {
            if (_isBrowsing || !_shell.PlaybackNoticeVisible) return false;
            if (!IsVisible || WindowState == WindowState.Minimized) return false;
            if (!IsActive) return false;
            if (VideoArea.ActualWidth <= 0 || VideoArea.ActualHeight <= 0) return false;
            return !IsPlaybackNoticeCoveredByOtherApp();
        }

        /// <summary>
        /// The notice lives in a WPF Popup, which is a top-most native window. A buffering or
        /// upstream failure can be detected while another application covers the player, so the
        /// notice must only appear while the player owns the screen area underneath it.
        /// </summary>
        bool IsPlaybackNoticeCoveredByOtherApp()
        {
            try
            {
                var width = VideoArea.ActualWidth;
                var height = VideoArea.ActualHeight;
                if (width <= 0 || height <= 0 || !VideoArea.IsVisible) return false;
                return Helpers.PlayerOverlayGuard.IsAnyPointCoveredByOtherProcess(
                    this,
                    VideoArea.PointToScreen(new System.Windows.Point(width * 0.5, height * 0.5)),
                    VideoArea.PointToScreen(new System.Windows.Point(width * 0.25, height * 0.25)),
                    VideoArea.PointToScreen(new System.Windows.Point(width * 0.75, height * 0.25)),
                    VideoArea.PointToScreen(new System.Windows.Point(width * 0.25, height * 0.75)),
                    VideoArea.PointToScreen(new System.Windows.Point(width * 0.75, height * 0.75)));
            }
            catch
            {
                return false;
            }
        }

        void UpdatePlaybackNoticePopup()
        {
            if (CanShowPlaybackNoticePopup()) ShowPlaybackNoticePopup();
            else HidePlaybackNoticePopup();
        }

        void ShowPlaybackNoticePopup()
        {
            try
            {
                if (!CanShowPlaybackNoticePopup())
                {
                    HidePlaybackNoticePopup();
                    return;
                }
                PlaybackNoticePopup.PlacementTarget = VideoArea;
                PlaybackNoticePopup.Width = VideoArea.ActualWidth;
                PlaybackNoticePopup.Height = VideoArea.ActualHeight;
                if (!PlaybackNoticePopup.IsOpen) PlaybackNoticePopup.IsOpen = true;
            }
            catch { }
        }

        void HidePlaybackNoticePopup()
        {
            try
            {
                if (PlaybackNoticePopup.IsOpen) PlaybackNoticePopup.IsOpen = false;
            }
            catch { }
        }

        void RepositionPlaybackNoticePopup()
        {
            try
            {
                if (!PlaybackNoticePopup.IsOpen) return;
                if (!CanShowPlaybackNoticePopup())
                {
                    HidePlaybackNoticePopup();
                    return;
                }
                // Re-anchor the popup after a window move, resize, or fullscreen transition.
                PlaybackNoticePopup.PlacementTarget = null;
                ShowPlaybackNoticePopup();
            }
            catch { }
        }
    }
}
