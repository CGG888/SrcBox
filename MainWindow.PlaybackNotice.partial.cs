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
            return VideoArea.ActualWidth > 0 && VideoArea.ActualHeight > 0;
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
