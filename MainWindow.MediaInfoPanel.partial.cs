using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        bool _mediaInfoPanelHooked;
        bool _mediaInfoMoveLoopActive;
        bool _mediaInfoPopupMoveScheduled;
        HwndSource? _mediaInfoPopupWindowSource;

        /// <summary>
        /// Hosts the Tab-toggled media info panel in a pass-through WPF Popup above the WinForms
        /// video surface. Mirrors the playback notice hosting: the popup follows the video area
        /// natively, never activates or captures the pointer, and hides during native move/size loops.
        /// </summary>
        internal void InitMediaInfoPanel()
        {
            if (_mediaInfoPanelHooked) return;
            _mediaInfoPanelHooked = true;

            _shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainShellViewModel.MediaInfoPanelVisible))
                    UpdateMediaInfoPopup();
            };
            LocationChanged += (_, __) => { if (!_mediaInfoMoveLoopActive) ScheduleMediaInfoPopupMove(); };
            SizeChanged += (_, __) => { if (!_mediaInfoMoveLoopActive) ScheduleMediaInfoPopupMove(); };
            VideoArea.SizeChanged += (_, __) => { if (!_mediaInfoMoveLoopActive) ScheduleMediaInfoPopupMove(); };
            StateChanged += (_, __) =>
            {
                // Native move/resize loops can be interrupted by maximize/fullscreen toggles.
                _mediaInfoMoveLoopActive = false;
                UpdateMediaInfoPopup();
            };
            IsVisibleChanged += (_, __) => UpdateMediaInfoPopup();
            Activated += (_, __) => UpdateMediaInfoPopup();
            Deactivated += (_, __) => HideMediaInfoPopup();
            Closed += (_, __) =>
            {
                DetachMediaInfoPopupHook();
                HideMediaInfoPopup();
            };
            try { MediaInfoPanelPopup.PlacementTarget = VideoArea; } catch { }
        }

        bool CanShowMediaInfoPopup()
        {
            if (_isBrowsing) return false;
            if (!_shell.MediaInfoPanelVisible) return false;
            if (!IsVisible || WindowState == WindowState.Minimized) return false;
            if (!IsActive) return false;
            if (VideoArea.ActualWidth <= 0 || VideoArea.ActualHeight <= 0) return false;
            return true;
        }

        void UpdateMediaInfoPopup()
        {
            if (CanShowMediaInfoPopup()) ShowMediaInfoPopup();
            else HideMediaInfoPopup();
        }

        void ShowMediaInfoPopup()
        {
            try
            {
                if (_mediaInfoMoveLoopActive) return;
                if (!CanShowMediaInfoPopup())
                {
                    HideMediaInfoPopup();
                    return;
                }
                MediaInfoPanelPopup.PlacementTarget = VideoArea;
                MediaInfoPanelPopup.Width = VideoArea.ActualWidth;
                MediaInfoPanelPopup.Height = VideoArea.ActualHeight;
                if (!MediaInfoPanelPopup.IsOpen) MediaInfoPanelPopup.IsOpen = true;
                ApplyMediaInfoPassThrough();
                MoveMediaInfoPopup();
                // The popup HWND can be created asynchronously on first open; re-assert pass-through.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!MediaInfoPanelPopup.IsOpen) return;
                        ApplyMediaInfoPassThrough();
                        MoveMediaInfoPopup();
                    }
                    catch { }
                }), DispatcherPriority.Loaded);
            }
            catch { }
        }

        void HideMediaInfoPopup()
        {
            try
            {
                if (!MediaInfoPanelPopup.IsOpen) return;
                MediaInfoPanelPopup.IsOpen = false;
            }
            catch { }
        }

        /// <summary>Called from the main WndProc on WM_ENTERSIZEMOVE: hide during the native drag loop.</summary>
        void OnWindowMoveLoopStarted()
        {
            _mediaInfoMoveLoopActive = true;
            HideMediaInfoPopup();
        }

        /// <summary>Called from the main WndProc on WM_EXITSIZEMOVE: restore the panel after the drag.</summary>
        void OnWindowMoveLoopEnded()
        {
            _mediaInfoMoveLoopActive = false;
            Dispatcher.BeginInvoke(new Action(UpdateMediaInfoPopup), DispatcherPriority.Background);
        }

        IntPtr GetMediaInfoPopupHandle()
        {
            try
            {
                var child = MediaInfoPanelPopup.Child;
                if (child == null) return IntPtr.Zero;
                return (PresentationSource.FromVisual(child) as HwndSource)?.Handle ?? IntPtr.Zero;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        void ApplyMediaInfoPassThrough()
        {
            try
            {
                MediaInfoPanelRoot.IsHitTestVisible = false;
                var popupHandle = GetMediaInfoPopupHandle();
                if (popupHandle == IntPtr.Zero) return;
                AttachMediaInfoPopupHook(popupHandle);
                EnforceMediaInfoPassThrough(popupHandle);
            }
            catch { }
        }

        void AttachMediaInfoPopupHook(IntPtr popupHandle)
        {
            try
            {
                var source = HwndSource.FromHwnd(popupHandle);
                if (source == null || ReferenceEquals(source, _mediaInfoPopupWindowSource)) return;
                DetachMediaInfoPopupHook();
                _mediaInfoPopupWindowSource = source;
                source.AddHook(MediaInfoPopupWindowProc);
            }
            catch { }
        }

        void DetachMediaInfoPopupHook()
        {
            try
            {
                if (_mediaInfoPopupWindowSource != null)
                    _mediaInfoPopupWindowSource.RemoveHook(MediaInfoPopupWindowProc);
            }
            catch { }
            _mediaInfoPopupWindowSource = null;
        }

        IntPtr MediaInfoPopupWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmMouseActivate)
            {
                handled = true;
                return new IntPtr(MaNoActivate);
            }
            return IntPtr.Zero;
        }

        void EnforceMediaInfoPassThrough(IntPtr popupHandle)
        {
            try
            {
                var style = GetWindowLong(popupHandle, GwlExStyle);
                var wanted = style | WsExTransparent | WsExNoActivate | WsExToolWindow;
                if (wanted == style) return;
                SetWindowLong(popupHandle, GwlExStyle, wanted);
                SetWindowPos(popupHandle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            catch { }
        }

        void MoveMediaInfoPopup()
        {
            try
            {
                if (!MediaInfoPanelPopup.IsOpen) return;
                if (!CanShowMediaInfoPopup())
                {
                    HideMediaInfoPopup();
                    return;
                }
                var popupHandle = GetMediaInfoPopupHandle();
                if (popupHandle == IntPtr.Zero) return;
                EnforceMediaInfoPassThrough(popupHandle);
                var origin = VideoArea.PointToScreen(new System.Windows.Point(0, 0));
                var corner = VideoArea.PointToScreen(new System.Windows.Point(
                    VideoArea.ActualWidth, VideoArea.ActualHeight));
                int pixelWidth = Math.Max(1, (int)Math.Round(corner.X - origin.X));
                int pixelHeight = Math.Max(1, (int)Math.Round(corner.Y - origin.Y));
                SetWindowPos(popupHandle, IntPtr.Zero,
                    (int)Math.Round(origin.X), (int)Math.Round(origin.Y),
                    pixelWidth, pixelHeight, SwpNoZOrder | SwpNoActivate);
            }
            catch { }
        }

        void ScheduleMediaInfoPopupMove()
        {
            if (_mediaInfoPopupMoveScheduled) return;
            _mediaInfoPopupMoveScheduled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _mediaInfoPopupMoveScheduled = false;
                try
                {
                    if (MediaInfoPanelPopup.IsOpen && !_mediaInfoMoveLoopActive)
                        MoveMediaInfoPopup();
                }
                catch { }
            }), DispatcherPriority.Render);
        }
    }
}
