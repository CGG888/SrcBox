using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient
{
    /// <summary>
    /// Center play button shown over the video while playback is paused. It lives in a small
    /// clickable Popup so it can float above the WinForms video surface without covering the rest
    /// of the video area (right-click menu, drag, double-click fullscreen stay untouched).
    /// Like the playback notice, the Popup is a separate top-level HWND: it is positioned natively
    /// in screen pixels (DPI independent) and kept out of the native move/size loop.
    /// </summary>
    public partial class MainWindow
    {
        const int PausePlayButtonSize = 88;

        [StructLayout(LayoutKind.Sequential)]
        struct PausePlayRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out PausePlayRect rect);

        bool _pausePlayOverlayHooked;
        bool _pausePlayMoveHooked;
        bool _pausePlayMoveLoopActive;
        bool _pausePlayMoveScheduled;
        HwndSource? _pausePlayWindowSource;
        HwndSource? _pausePlayPopupSource;

        void InitPausePlayOverlay()
        {
            if (_pausePlayOverlayHooked) return;
            _pausePlayOverlayHooked = true;
            _shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainShellViewModel.IsPaused)
                    || e.PropertyName == nameof(MainShellViewModel.PlaybackMode)
                    || e.PropertyName == nameof(MainShellViewModel.PlaybackNoticeVisible))
                    UpdatePausePlayPopup();
            };
            VideoArea.SizeChanged += (_, _) =>
            {
                if (!_pausePlayMoveLoopActive && PausePlayPopup.IsOpen) MovePausePlayPopup();
            };
            LocationChanged += (_, _) =>
            {
                if (!_pausePlayMoveLoopActive && PausePlayPopup.IsOpen) MovePausePlayPopup();
            };
            SizeChanged += (_, _) =>
            {
                if (!_pausePlayMoveLoopActive && PausePlayPopup.IsOpen) MovePausePlayPopup();
            };
            StateChanged += (_, _) => UpdatePausePlayPopup();
            IsVisibleChanged += (_, _) => UpdatePausePlayPopup();
            Activated += (_, _) => UpdatePausePlayPopup();
            Deactivated += (_, _) => UpdatePausePlayPopup();
            Closed += (_, _) =>
            {
                DetachPausePlayMoveHook();
                try { PausePlayPopup.IsOpen = false; } catch { }
                try
                {
                    if (_pausePlayPopupSource != null)
                        _pausePlayPopupSource.RemoveHook(PausePlayPopupWindowProc);
                }
                catch { }
                _pausePlayPopupSource = null;
            };
            try { PausePlayPopup.PlacementTarget = VideoArea; } catch { }
            if (new WindowInteropHelper(this).Handle != IntPtr.Zero) AttachPausePlayMoveHook();
            else SourceInitialized += (_, __) => AttachPausePlayMoveHook();
        }

        void AttachPausePlayMoveHook()
        {
            if (_pausePlayMoveHooked) return;
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                if (handle == IntPtr.Zero) return;
                _pausePlayWindowSource = HwndSource.FromHwnd(handle);
                if (_pausePlayWindowSource == null) return;
                _pausePlayWindowSource.AddHook(PausePlayWindowProc);
                _pausePlayMoveHooked = true;
            }
            catch { }
        }

        void DetachPausePlayMoveHook()
        {
            try
            {
                if (_pausePlayWindowSource != null && _pausePlayMoveHooked)
                    _pausePlayWindowSource.RemoveHook(PausePlayWindowProc);
            }
            catch { }
            _pausePlayWindowSource = null;
            _pausePlayMoveHooked = false;
        }

        /// <summary>
        /// Moving a separate top-level popup from inside Windows' modal move/size loop stalls the
        /// loop and keeps the mouse captured after release. Hide the button for the duration of the
        /// drag/resize and restore it once the interactive loop ends.
        /// </summary>
        IntPtr PausePlayWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            try
            {
                if (msg == WmEnterSizeMove)
                {
                    _pausePlayMoveLoopActive = true;
                    PausePlayPopup.IsOpen = false;
                }
                else if (msg == WmExitSizeMove)
                {
                    _pausePlayMoveLoopActive = false;
                    Dispatcher.BeginInvoke(new Action(UpdatePausePlayPopup),
                        System.Windows.Threading.DispatcherPriority.Background);
                }
                else if (msg == WmWindowPosChanged && !_pausePlayMoveLoopActive)
                {
                    if (PausePlayPopup.IsOpen) SchedulePausePlayMove();
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        bool CanShowPausePlayPopup()
        {
            if (_pausePlayMoveLoopActive) return false;
            if (_isBrowsing || !_shell.IsPaused) return false;
            if (_shell.PlaybackMode == PlaybackMode.Stopped) return false;
            if (_shell.PlaybackNoticeVisible) return false;
            if (!IsVisible || WindowState == WindowState.Minimized || !IsActive) return false;
            if (VideoArea.ActualWidth <= 0 || VideoArea.ActualHeight <= 0) return false;
            return true;
        }

        void UpdatePausePlayPopup()
        {
            try
            {
                if (!CanShowPausePlayPopup())
                {
                    if (PausePlayPopup.IsOpen)
                    {
                        PausePlayPopup.IsOpen = false;
                        Diagnostics.Logger.Debug("[Overlay] 暂停中央播放按钮隐藏");
                    }
                    return;
                }
                PausePlayPopup.PlacementTarget = VideoArea;
                PausePlayPopup.HorizontalOffset = 0;
                PausePlayPopup.VerticalOffset = 0;
                if (!PausePlayPopup.IsOpen)
                {
                    PausePlayPopup.IsOpen = true;
                    Diagnostics.Logger.Debug($"[Overlay] 暂停中央播放按钮显示 mode={_shell.PlaybackMode} channel={_shell.CurrentChannel?.Name ?? ""}");
                    MovePausePlayPopup();
                    // The popup HWND can be created asynchronously on the first open; re-assert the
                    // non-activating style and the final position once the child window exists.
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (!PausePlayPopup.IsOpen) return;
                            MovePausePlayPopup();
                            ApplyPausePlayNoActivate();
                        }
                        catch { }
                    }), System.Windows.Threading.DispatcherPriority.Loaded);
                }
                else
                {
                    MovePausePlayPopup();
                    ApplyPausePlayNoActivate();
                }
            }
            catch { }
        }

        /// <summary>
        /// Defers the native popup move out of WM_WINDOWPOSCHANGED so window state transitions
        /// (maximize, fullscreen) are not blocked by synchronous SetWindowPos calls.
        /// </summary>
        void SchedulePausePlayMove()
        {
            if (_pausePlayMoveScheduled) return;
            _pausePlayMoveScheduled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _pausePlayMoveScheduled = false;
                try
                {
                    if (PausePlayPopup.IsOpen && !_pausePlayMoveLoopActive)
                        MovePausePlayPopup();
                }
                catch { }
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        IntPtr GetPausePlayPopupHandle()
        {
            try
            {
                var child = PausePlayPopup.Child;
                if (child == null) return IntPtr.Zero;
                return (PresentationSource.FromVisual(child) as HwndSource)?.Handle ?? IntPtr.Zero;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Centers the popup on the video area using native screen pixels. WPF placement offsets
        /// are applied in device-independent units and drift under per-monitor DPI scaling; moving
        /// the popup HWND directly with the same pixel coordinate space as PointToScreen is exact.
        /// Call this only outside Windows' interactive move/size loop.
        /// </summary>
        void MovePausePlayPopup()
        {
            try
            {
                if (!PausePlayPopup.IsOpen) return;
                if (!CanShowPausePlayPopup())
                {
                    PausePlayPopup.IsOpen = false;
                    return;
                }
                var popupHandle = GetPausePlayPopupHandle();
                if (popupHandle == IntPtr.Zero) return;
                ApplyPausePlayNoActivate(popupHandle);
                var center = VideoArea.PointToScreen(new System.Windows.Point(
                    VideoArea.ActualWidth / 2, VideoArea.ActualHeight / 2));
                int width;
                int height;
                if (GetWindowRect(popupHandle, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top)
                {
                    width = rect.Right - rect.Left;
                    height = rect.Bottom - rect.Top;
                }
                else
                {
                    var dpi = VisualTreeHelper.GetDpi(VideoArea);
                    width = (int)Math.Round(PausePlayButtonSize * dpi.DpiScaleX);
                    height = (int)Math.Round(PausePlayButtonSize * dpi.DpiScaleY);
                }
                var left = (int)Math.Round(center.X - width / 2.0);
                var top = (int)Math.Round(center.Y - height / 2.0);
                SetWindowPos(popupHandle, IntPtr.Zero, left, top, 0, 0,
                    SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
            catch { }
        }

        void ApplyPausePlayNoActivate()
        {
            var handle = GetPausePlayPopupHandle();
            if (handle != IntPtr.Zero) ApplyPausePlayNoActivate(handle);
        }

        void ApplyPausePlayNoActivate(IntPtr handle)
        {
            try
            {
                if (handle == IntPtr.Zero) return;
                if (_pausePlayPopupSource == null)
                {
                    var source = HwndSource.FromHwnd(handle);
                    if (source != null)
                    {
                        _pausePlayPopupSource = source;
                        source.AddHook(PausePlayPopupWindowProc);
                    }
                }
                var style = GetWindowLong(handle, GwlExStyle);
                var wanted = style | WsExNoActivate | WsExToolWindow;
                if (wanted == style) return;
                SetWindowLong(handle, GwlExStyle, wanted);
                SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            catch { }
        }

        IntPtr PausePlayPopupWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmMouseActivate)
            {
                // Clicking the play button must never take foreground activation from the player.
                handled = true;
                return new IntPtr(MaNoActivate);
            }
            return IntPtr.Zero;
        }

        void BtnCentralPlay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Diagnostics.Logger.Info($"[Playback] 点击暂停浮层中央播放按钮 paused={_shell.IsPaused} mode={_shell.PlaybackMode} channel={_shell.CurrentChannel?.Name ?? ""}");
                _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.TogglePlayPause);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Playback] 中央播放按钮执行失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }
    }
}
