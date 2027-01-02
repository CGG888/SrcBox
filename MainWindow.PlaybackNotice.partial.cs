using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        const int WmMouseActivate = 0x0021;
        const int WmWindowPosChanged = 0x0047;
        const int WmEnterSizeMove = 0x0231;
        const int WmExitSizeMove = 0x0232;
        const int MaNoActivate = 3;
        const uint SwpNoSize = 0x0001;
        const uint SwpNoMove = 0x0002;
        const uint SwpNoZOrder = 0x0004;
        const uint SwpNoActivate = 0x0010;
        const uint SwpFrameChanged = 0x0020;
        const int GwlExStyle = -20;
        const int WsExTransparent = 0x00000020;
        const int WsExToolWindow = 0x00000080;
        const int WsExNoActivate = 0x08000000;

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        bool _playbackNoticeLayoutHooked;
        bool _playbackNoticeMoveHooked;
        bool _playbackNoticeMoveLoopActive;
        bool _playbackNoticeMoveScheduled;
        HwndSource? _playbackNoticeWindowSource;
        HwndSource? _playbackNoticePopupWindowSource;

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
            LocationChanged += (_, __) =>
            {
                if (!_playbackNoticeMoveLoopActive) RepositionPlaybackNoticePopup();
            };
            SizeChanged += (_, __) => RepositionPlaybackNoticePopup();
            VideoArea.SizeChanged += (_, __) =>
            {
                // The video area also changes size when the side drawers open/close or after
                // leaving fullscreen; the notice must follow it in every state.
                if (!_playbackNoticeMoveLoopActive) RepositionPlaybackNoticePopup();
            };
            StateChanged += (_, __) =>
            {
                // Native resize/move loops can be interrupted by maximize/fullscreen toggles,
                // which would leave the flag stuck and keep the notice at its old geometry.
                _playbackNoticeMoveLoopActive = false;
                UpdatePlaybackNoticePopup();
            };
            IsVisibleChanged += (_, __) => UpdatePlaybackNoticePopup();
            Activated += (_, __) => UpdatePlaybackNoticePopup();
            Deactivated += (_, __) => HidePlaybackNoticePopup();
            Closed += (_, __) =>
            {
                DetachPlaybackNoticeMoveHook();
                DetachPlaybackNoticePopupHook();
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
        /// A WPF Popup is a separate top-level window. Repositioning it from inside the native
        /// modal move/size loop stalls Windows' move loop: the player stops following the
        /// pointer and keeps mouse capture after release. Keep the transient notice out of that
        /// loop and only refresh it once the interactive drag/resize has finished.
        /// </summary>
        IntPtr PlaybackNoticeWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            try
            {
                if (msg == WmEnterSizeMove)
                {
                    _playbackNoticeMoveLoopActive = true;
                    HidePlaybackNoticePopup();
                }
                else if (msg == WmExitSizeMove)
                {
                    _playbackNoticeMoveLoopActive = false;
                    Dispatcher.BeginInvoke(new Action(UpdatePlaybackNoticePopup),
                        System.Windows.Threading.DispatcherPriority.Background);
                }
                else if (msg == WmWindowPosChanged && !_playbackNoticeMoveLoopActive)
                {
                    if (PlaybackNoticePopup.IsOpen) SchedulePlaybackNoticeMove();
                }
            }
            catch { }
            return IntPtr.Zero;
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
        /// Keeps the popup window exactly the size of the video area. WPF resizes the popup HWND
        /// when its Width/Height change; syncing here on every move covers maximize, fullscreen
        /// exit and drawer toggles, where the popup used to stay at its original windowed size
        /// and clip the poster collage.
        /// </summary>
        void SyncPlaybackNoticeSize()
        {
            var width = VideoArea.ActualWidth;
            var height = VideoArea.ActualHeight;
            if (width <= 0 || height <= 0) return;
            if (double.IsNaN(PlaybackNoticePopup.Width) || Math.Abs(PlaybackNoticePopup.Width - width) > 0.5)
                PlaybackNoticePopup.Width = width;
            if (double.IsNaN(PlaybackNoticePopup.Height) || Math.Abs(PlaybackNoticePopup.Height - height) > 0.5)
                PlaybackNoticePopup.Height = height;
        }

        /// <summary>
        /// Moves the popup root natively to the video area's current screen position.
        /// Call this only outside Windows' interactive move/size loop.
        /// </summary>
        void MovePlaybackNoticePopup()
        {
            try
            {
                if (!PlaybackNoticePopup.IsOpen) return;
                if (!CanShowPlaybackNoticePopup())
                {
                    HidePlaybackNoticePopup();
                    return;
                }
                SyncPlaybackNoticeSize();
                var popupHandle = GetPlaybackNoticePopupHandle();
                if (popupHandle == IntPtr.Zero) return;
                // WPF may re-apply its own window styles on later layout passes. Enforce the
                // non-interactive native window style on every position sync as well.
                EnforcePlaybackNoticePassThrough(popupHandle);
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
                if (_playbackNoticeMoveLoopActive) return;
                if (!CanShowPlaybackNoticePopup())
                {
                    HidePlaybackNoticePopup();
                    return;
                }
                PlaybackNoticePopup.PlacementTarget = VideoArea;
                PlaybackNoticePopup.Width = VideoArea.ActualWidth;
                PlaybackNoticePopup.Height = VideoArea.ActualHeight;
                if (!PlaybackNoticePopup.IsOpen) PlaybackNoticePopup.IsOpen = true;
                ApplyPlaybackNoticePassThrough();
                MovePlaybackNoticePopup();
                // The popup HWND can be created asynchronously on the first open. Re-assert the
                // mode after the dispatcher has finished attaching the child and its native window.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!PlaybackNoticePopup.IsOpen) return;
                        ApplyPlaybackNoticePassThrough();
                        MovePlaybackNoticePopup();
                    }
                    catch { }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
            catch { }
        }

        void HidePlaybackNoticePopup()
        {
            try
            {
                if (!PlaybackNoticePopup.IsOpen) return;
                PlaybackNoticePopup.IsOpen = false;
            }
            catch { }
        }

        /// <summary>
        /// The notice is decoration only, for every <see cref="PlaybackNoticeKind"/>. WPF hit
        /// testing, window activation and native hit testing are all disabled: the top-level
        /// popup must never swallow pointer input, take foreground activation or hold mouse
        /// capture away from the player. Failure notices still draw their retry affordance; the
        /// click reaches the WinForms video surface underneath and is handled there.
        /// </summary>
        void ApplyPlaybackNoticePassThrough()
        {
            try
            {
                PlaybackNoticeOverlay.IsHitTestVisible = false;
                var popupHandle = GetPlaybackNoticePopupHandle();
                if (popupHandle == IntPtr.Zero) return;
                AttachPlaybackNoticePopupHook(popupHandle);
                EnforcePlaybackNoticePassThrough(popupHandle);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn(
                    $"[Playback] 更新缓冲浮层输入模式失败: {ex.GetType().Name}: {ex.Message}");
            }
        }

        void AttachPlaybackNoticePopupHook(IntPtr popupHandle)
        {
            try
            {
                var source = HwndSource.FromHwnd(popupHandle);
                if (source == null || ReferenceEquals(source, _playbackNoticePopupWindowSource)) return;
                DetachPlaybackNoticePopupHook();
                _playbackNoticePopupWindowSource = source;
                source.AddHook(PlaybackNoticePopupWindowProc);
            }
            catch { }
        }

        void DetachPlaybackNoticePopupHook()
        {
            try
            {
                if (_playbackNoticePopupWindowSource != null)
                    _playbackNoticePopupWindowSource.RemoveHook(PlaybackNoticePopupWindowProc);
            }
            catch { }
            _playbackNoticePopupWindowSource = null;
        }

        IntPtr PlaybackNoticePopupWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmMouseActivate)
            {
                // WS_EX_NOACTIVATE already prevents activation; answer explicitly as well so a
                // click that races the style update can never move foreground away from the player.
                handled = true;
                return new IntPtr(MaNoActivate);
            }
            return IntPtr.Zero;
        }

        void EnforcePlaybackNoticePassThrough(IntPtr popupHandle)
        {
            try
            {
                var style = GetWindowLong(popupHandle, GwlExStyle);
                var wanted = style | WsExTransparent | WsExNoActivate | WsExToolWindow;
                if (wanted == style) return;
                SetWindowLong(popupHandle, GwlExStyle, wanted);
                SetWindowPos(popupHandle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
                var verified = GetWindowLong(popupHandle, GwlExStyle);
                LibmpvIptvClient.Diagnostics.Logger.Debug(
                    $"[Overlay] 播放提示浮层直通已启用 hwnd=0x{popupHandle.ToInt64():X} style=0x{verified:X8}");
            }
            catch { }
        }

        /// <summary>
        /// The notice no longer receives pointer input, so a left click on the video surface is
        /// forwarded here by <see cref="VideoPanel_MouseClick"/>. Only actionable failure notices
        /// consume the click; buffering and healthy playback leave the click untouched.
        /// </summary>
        internal bool TryRetryFromPlaybackNotice()
        {
            try
            {
                if (!PlaybackNoticeInputPolicy.ShouldRetryOnSurfaceClick(
                        _shell.PlaybackNoticeVisible, _shell.PlaybackNoticeKind))
                    return false;
                _shell.RetryPlaybackCommand.Execute(null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Coalesces popup repositioning onto a dispatcher turn. Moving a top-level popup with
        /// SetWindowPos synchronously from WM_WINDOWPOSCHANGED / SizeChanged runs during layout and
        /// native window transitions (maximize, fullscreen), which stalls those transitions.
        /// </summary>
        void SchedulePlaybackNoticeMove()
        {
            if (_playbackNoticeMoveScheduled) return;
            _playbackNoticeMoveScheduled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _playbackNoticeMoveScheduled = false;
                try
                {
                    if (PlaybackNoticePopup.IsOpen && !_playbackNoticeMoveLoopActive)
                        MovePlaybackNoticePopup();
                }
                catch { }
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        void RepositionPlaybackNoticePopup()
        {
            try
            {
                if (_playbackNoticeMoveLoopActive) return;
                if (!PlaybackNoticePopup.IsOpen) return;
                if (!CanShowPlaybackNoticePopup())
                {
                    HidePlaybackNoticePopup();
                    return;
                }
                // Follow the player natively. Re-anchoring PlacementTarget closes/replaces the
                // popup asynchronously and makes the buffering layer visibly lag behind a drag.
                SchedulePlaybackNoticeMove();
            }
            catch { }
        }
    }
}
