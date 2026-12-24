using System;
using System.Windows;
using System.Windows.Interop;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient
{
    /// <summary>
    /// Center play button shown over the video while playback is paused. It lives in a small
    /// clickable Popup so it can float above the WinForms video surface without covering the rest
    /// of the video area (right-click menu, drag, double-click fullscreen stay untouched).
    /// </summary>
    public partial class MainWindow
    {
        bool _pausePlayOverlayHooked;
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
                if (PausePlayPopup.IsOpen) PositionPausePlayPopup();
            };
            LocationChanged += (_, _) =>
            {
                if (PausePlayPopup.IsOpen) PositionPausePlayPopup();
            };
            StateChanged += (_, _) => UpdatePausePlayPopup();
            IsVisibleChanged += (_, _) => UpdatePausePlayPopup();
            Activated += (_, _) => UpdatePausePlayPopup();
            Deactivated += (_, _) => UpdatePausePlayPopup();
            Closed += (_, _) =>
            {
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
        }

        bool CanShowPausePlayPopup()
        {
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
                    if (PausePlayPopup.IsOpen) PausePlayPopup.IsOpen = false;
                    return;
                }
                PositionPausePlayPopup();
                if (!PausePlayPopup.IsOpen)
                {
                    PausePlayPopup.IsOpen = true;
                    // The popup HWND can be created asynchronously on the first open; re-assert the
                    // non-activating style after the dispatcher has attached its child window.
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (!PausePlayPopup.IsOpen) return;
                            PositionPausePlayPopup();
                            ApplyPausePlayNoActivate();
                        }
                        catch { }
                    }), System.Windows.Threading.DispatcherPriority.Loaded);
                }
                else
                {
                    ApplyPausePlayNoActivate();
                }
            }
            catch { }
        }

        void PositionPausePlayPopup()
        {
            try
            {
                var child = PausePlayPopup.Child as FrameworkElement;
                var width = child?.ActualWidth ?? BtnCentralPlay.Width;
                var height = child?.ActualHeight ?? BtnCentralPlay.Height;
                if (double.IsNaN(width) || width <= 0) width = BtnCentralPlay.Width;
                if (double.IsNaN(height) || height <= 0) height = BtnCentralPlay.Height;
                PausePlayPopup.HorizontalOffset = Math.Max(0, (VideoArea.ActualWidth - width) / 2);
                PausePlayPopup.VerticalOffset = Math.Max(0, (VideoArea.ActualHeight - height) / 2);
            }
            catch { }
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

        void ApplyPausePlayNoActivate()
        {
            try
            {
                var handle = GetPausePlayPopupHandle();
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
                _shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.TogglePlayPause);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Playback] 中央播放按钮执行失败: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
