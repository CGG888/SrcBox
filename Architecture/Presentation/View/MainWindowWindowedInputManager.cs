using System;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowWindowedInputManager
    {
        private readonly MainWindow _window;

        public MainWindowWindowedInputManager(MainWindow window)
        {
            _window = window;
        }

        public void MainPanel_DoubleClick(object? sender, EventArgs e)
        {
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Overlay] 视频区双击切换全屏 currentFullscreen={_window.ShellForManager.WindowStateActions.IsFullscreen}");
            _window.ToggleFullscreenSwitchFromManager();
        }

        public void VideoHost_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            _window.AdjustVolumeByWheelFromManager(e.Delta);
            LogWheelVolume(e.Delta, "video-host");
            _window.ShowOverlayWithDelayFromManager();
            e.Handled = true;
        }

        public void VideoArea_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            _window.AdjustVolumeByWheelFromManager(e.Delta);
            LogWheelVolume(e.Delta, "video-area");
            _window.ShowOverlayWithDelayFromManager();
            e.Handled = true;
        }

        public void BottomBar_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            // The EPG strip owns the wheel while the pointer is over its programme band; the rest of the
            // bottom bar keeps the existing volume-wheel behaviour.
            if (_window.TimelineWindowedForManager?.HandleWheel(e) == true) return;
            _window.AdjustVolumeByWheelFromManager(e.Delta);
            LogWheelVolume(e.Delta, "bottom-bar");
            _window.ShowOverlayWithDelayFromManager();
            e.Handled = true;
        }

        private void LogWheelVolume(int delta, string source)
        {
            var shell = _window.ShellForManager;
            LibmpvIptvClient.Diagnostics.Logger.Debug(
                $"[Playback] 窗口滚轮调节音量 source={source} delta={delta} volume={shell.Volume:0.#} muted={shell.IsMuted} mode={shell.PlaybackMode}");
        }
    }
}
