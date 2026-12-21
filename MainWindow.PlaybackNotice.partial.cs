using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        const int WmMove = 0x0003;
        const int WmSize = 0x0005;
        const int WmWindowPosChanged = 0x0047;
        const int WmMoving = 0x0216;
        const int WmEnterSizeMove = 0x0231;
        const int WmExitSizeMove = 0x0232;
        const uint SwpNoSize = 0x0001;
        const uint SwpNoMove = 0x0002;
        const uint SwpNoZOrder = 0x0004;
        const uint SwpNoActivate = 0x0010;
        const uint SwpFrameChanged = 0x0020;
        const int GwlExStyle = -20;
        const int WsExTransparent = 0x00000020;

        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        bool _playbackNoticeLayoutHooked;
        bool _playbackNoticeMoveHooked;
        bool _playbackNoticeFollowRendering;
        HwndSource? _playbackNoticeWindowSource;

        // Hosts the shell's playback health notice above the WinForms video surface.
        internal void InitPlaybackNoticeOverlay()
        {
            if (_playbackNoticeLayoutHooked) return;
            _playbackNoticeLayoutHooked = true;

            _shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainShellViewModel.PlaybackNoticeVisible) ||
                    e.PropertyName == nameof(MainShellViewModel.PlaybackNoticeKind))
                    UpdatePlaybackNoticePopup();
            };
            LocationChanged += (_, __) => RepositionPlaybackNoticePopup();
            SizeChanged += (_, __) => RepositionPlaybackNoticePopup();
            StateChanged += (_, __) => UpdatePlaybackNoticePopup();
            IsVisibleChanged += (_, __) => UpdatePlaybackNoticePopup();
            Activated += (_, __) => UpdatePlaybackNoticePopup();
            Deactivated += (_, __) => HidePlaybackNoticePopup();
            Closed += (_, __) =>
            {
                StopTrackingPlaybackNoticeWithRendering();
                DetachPlaybackNoticeMoveHook();
                HidePlaybackNoticePopup();
            };
            try { PlaybackNoticePopup.PlacementTarget = VideoArea; } catch { }
            if (new WindowInteropHelper(this).Handle != IntPtr.Zero) AttachPlaybackNoticeMoveHook();
            else SourceInitialized += (_, __) => AttachPlaybackNoticeMoveHook();
        }

        void AttachPlaybackNoticeMoveHook()
        {
            if (_playbackNoticeMoveHooked) return;
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                if (handle == IntPtr.Zero) return;
                _playbackNoticeWindowSource = HwndSource.FromHwnd(handle);
                if (_playbackNoticeWindowSource == null) return;
                _playbackNoticeWindowSource.AddHook(PlaybackNoticeWindowProc);
                _playbackNoticeMoveHooked = true;
            }
            catch { }
        }

        void DetachPlaybackNoticeMoveHook()
        {
            try
            {
                if (_playbackNoticeWindowSource != null && _playbackNoticeMoveHooked)
                    _playbackNoticeWindowSource.RemoveHook(PlaybackNoticeWindowProc);
            }
            catch { }
            _playbackNoticeWindowSource = null;
            _playbackNoticeMoveHooked = false;
        }

        /// <summary>
        /// A WPF Popup is a separate native window. Windows does not move it together with its
        /// placement target, and WPF only re-places it on the next layout pass, which is why a
        /// buffering overlay used to lag behind a dragged player or stay at the old position.
        /// Follow the move synchronously: WM_MOVING carries the proposed window rect, and the
        /// rendering pass is used as a safety net while the user is still dragging/resizing.
        /// </summary>
        IntPtr PlaybackNoticeWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            try
            {
                if (msg == WmMoving && PlaybackNoticePopup.IsOpen)
                {
                    var proposed = Marshal.PtrToStructure<NativeRect>(lParam);
                    MovePlaybackNoticePopup(proposed.Left, proposed.Top);
                }
                else if (msg == WmEnterSizeMove)
                {
                    StartTrackingPlaybackNoticeWithRendering();
                }
                else if (msg == WmExitSizeMove)
                {
                    StopTrackingPlaybackNoticeWithRendering();
                    if (PlaybackNoticePopup.IsOpen) MovePlaybackNoticePopup();
                }
                else if ((msg == WmMove || msg == WmSize || msg == WmWindowPosChanged) &&
                         PlaybackNoticePopup.IsOpen)
                {
                    MovePlaybackNoticePopup();
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        void StartTrackingPlaybackNoticeWithRendering()
        {
            if (_playbackNoticeFollowRendering) return;
            _playbackNoticeFollowRendering = true;
            CompositionTarget.Rendering += OnPlaybackNoticeRendering;
        }

        void StopTrackingPlaybackNoticeWithRendering()
        {
            if (!_playbackNoticeFollowRendering) return;
            _playbackNoticeFollowRendering = false;
            CompositionTarget.Rendering -= OnPlaybackNoticeRendering;
        }

        void OnPlaybackNoticeRendering(object? sender, EventArgs e)
        {
            if (PlaybackNoticePopup.IsOpen) MovePlaybackNoticePopup();
        }

        IntPtr GetPlaybackNoticePopupHandle()
        {
            try
            {
                var child = PlaybackNoticePopup.Child;
                if (child == null) return IntPtr.Zero;
                return (PresentationSource.FromVisual(child) as HwndSource)?.Handle ?? IntPtr.Zero;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Moves the popup root natively to the video area's current screen position.
        /// When a proposed move rect is supplied, the delta is applied to the current video
        /// position so the overlay is already at its destination before Windows finishes moving
        /// the player window.
        /// </summary>
        void MovePlaybackNoticePopup(int? proposedWindowLeft = null, int? proposedWindowTop = null)
        {
            try
            {
                if (!PlaybackNoticePopup.IsOpen) return;
                if (!CanShowPlaybackNoticePopup())
                {
                    HidePlaybackNoticePopup();
                    return;
                }
                var popupHandle = GetPlaybackNoticePopupHandle();
                if (popupHandle == IntPtr.Zero) return;
                var origin = VideoArea.PointToScreen(new System.Windows.Point(0, 0));
                double left = origin.X;
                double top = origin.Y;
                if (proposedWindowLeft.HasValue && proposedWindowTop.HasValue)
                {
                    var windowHandle = new WindowInteropHelper(this).Handle;
                    if (windowHandle != IntPtr.Zero && GetWindowRect(windowHandle, out var windowRect))
                    {
                        left += proposedWindowLeft.Value - windowRect.Left;
                        top += proposedWindowTop.Value - windowRect.Top;
                    }
                }
                SetWindowPos(popupHandle, IntPtr.Zero, (int)Math.Round(left), (int)Math.Round(top),
                    0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
            catch { }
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
                ApplyPlaybackNoticeInputMode(PlaybackNoticeInputPolicy.IsClickThrough(_shell.PlaybackNoticeKind));
                MovePlaybackNoticePopup();
            }
            catch { }
        }

        void HidePlaybackNoticePopup()
        {
            try
            {
                if (!PlaybackNoticePopup.IsOpen) return;
                ApplyPlaybackNoticeInputMode(false);
                PlaybackNoticePopup.IsOpen = false;
            }
            catch { }
        }

        /// <summary>
        /// A buffering notice is decoration only. WPF hit testing and the native window style are
        /// both switched to pass-through, otherwise the popup's top-level HWND swallows every
        /// click meant for the video surface and the rest of the player. Failure notices restore
        /// normal hit testing so their retry button remains usable.
        /// </summary>
        void ApplyPlaybackNoticeInputMode(bool clickThrough)
        {
            try
            {
                PlaybackNoticeOverlay.IsHitTestVisible = !clickThrough;
                var popupHandle = GetPlaybackNoticePopupHandle();
                if (popupHandle == IntPtr.Zero) return;
                var style = GetWindowLong(popupHandle, GwlExStyle);
                var wanted = clickThrough ? (style | WsExTransparent) : (style & ~WsExTransparent);
                if (wanted == style) return;
                SetWindowLong(popupHandle, GwlExStyle, wanted);
                SetWindowPos(popupHandle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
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
                // Follow the player natively. Re-anchoring PlacementTarget closes/replaces the
                // popup asynchronously and makes the buffering layer visibly lag behind a drag.
                MovePlaybackNoticePopup();
            }
            catch { }
        }
    }
}
