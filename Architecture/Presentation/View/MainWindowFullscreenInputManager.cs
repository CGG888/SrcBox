using System;
using System.Windows;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowFullscreenInputManager
    {
        private readonly MainWindow _window;

        public MainWindowFullscreenInputManager(MainWindow window)
        {
            _window = window;
        }

        public void FsPanel_MouseWheel(object? sender, System.Windows.Forms.MouseEventArgs e)
        {
            _window.AdjustVolumeByWheelFromManager(e.Delta);
            var shell = _window.ShellForManager;
            LibmpvIptvClient.Diagnostics.Logger.Debug(
                $"[Playback] 全屏画面滚轮调节音量 delta={e.Delta} volume={shell.Volume:0.#} muted={shell.IsMuted} mode={shell.PlaybackMode}");
            _window.ShowOverlayWithDelayFromManager();
        }
    }
}
