using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class WindowEdgeSnapTests
    {
        static readonly SnapRect Work = new(0, 0, 1920, 1040);

        [TestMethod]
        public void NearLeftOrTopEdge_SnapsFlushAndKeepsSize()
        {
            var proposed = new SnapRect(9, 11, 809, 461);
            var snapped = WindowEdgeSnap.Snap(proposed, Work, 14);

            Assert.AreEqual(0, snapped.Left);
            Assert.AreEqual(0, snapped.Top);
            Assert.AreEqual(800, snapped.Width, "window width is preserved");
            Assert.AreEqual(450, snapped.Height, "window height is preserved");
        }

        [TestMethod]
        public void NearRightOrBottomEdge_SnapsFlushAndKeepsSize()
        {
            var proposed = new SnapRect(1115, 585, 1915, 1035);
            var snapped = WindowEdgeSnap.Snap(proposed, Work, 14);

            Assert.AreEqual(1920, snapped.Right);
            Assert.AreEqual(1040, snapped.Bottom);
            Assert.AreEqual(800, snapped.Width);
            Assert.AreEqual(450, snapped.Height);
        }

        [TestMethod]
        public void Corner_SnapsBothAxesAtOnce()
        {
            var proposed = new SnapRect(1112, 8, 1912, 458);
            var snapped = WindowEdgeSnap.Snap(proposed, Work, 14);

            Assert.AreEqual(1920, snapped.Right);
            Assert.AreEqual(0, snapped.Top);
            Assert.AreEqual(800, snapped.Width);
            Assert.AreEqual(450, snapped.Height);
        }

        [TestMethod]
        public void FarFromEdges_IsUnchanged()
        {
            var proposed = new SnapRect(300, 200, 1100, 650);
            Assert.AreEqual(proposed, WindowEdgeSnap.Snap(proposed, Work, 14));
        }

        [TestMethod]
        public void ThresholdOutsideRange_DoesNotSnap()
        {
            var proposed = new SnapRect(15, 200, 815, 650);
            Assert.AreEqual(proposed, WindowEdgeSnap.Snap(proposed, Work, 14));
        }

        [TestMethod]
        public void Threshold_ScalesWithDpi()
        {
            Assert.AreEqual(14, WindowEdgeSnap.ThresholdPixels(1.0));
            Assert.AreEqual(21, WindowEdgeSnap.ThresholdPixels(1.5));
            Assert.AreEqual(28, WindowEdgeSnap.ThresholdPixels(2.0));
            Assert.AreEqual(14, WindowEdgeSnap.ThresholdPixels(0));
        }

        [TestMethod]
        public void InvalidWorkArea_IsUnchanged()
        {
            var proposed = new SnapRect(5, 5, 805, 455);
            Assert.AreEqual(proposed, WindowEdgeSnap.Snap(proposed, new SnapRect(0, 0, 0, 0), 14));
        }
    }

    [TestClass]
    public class MediaInfoPanelTests
    {
        [TestMethod]
        public void Tab_ResolvesToToggleMediaInfo_OnlyWithoutModifiers()
        {
            var shell = new MainShellViewModel();
            var vm = shell.ShortcutActions;

            Assert.AreEqual(MainWindowShortcutAction.ToggleMediaInfo, vm.ResolveAction(Key.Tab, ModifierKeys.None));
            Assert.AreEqual(MainWindowShortcutAction.None, vm.ResolveAction(Key.Tab, ModifierKeys.Shift));
            Assert.AreEqual(MainWindowShortcutAction.None, vm.ResolveAction(Key.Tab, ModifierKeys.Control));
            Assert.AreEqual(MainWindowShortcutAction.None, vm.ResolveAction(Key.Tab, ModifierKeys.Alt));

            // Existing shortcuts keep resolving exactly as before.
            Assert.AreEqual(MainWindowShortcutAction.TogglePlayPause, vm.ResolveAction(Key.Space, ModifierKeys.None));
            Assert.AreEqual(MainWindowShortcutAction.NextChannel, vm.ResolveAction(Key.Down, ModifierKeys.None));
            Assert.AreEqual(MainWindowShortcutAction.ToggleEpg, vm.ResolveAction(Key.E, ModifierKeys.None));
            Assert.AreEqual(MainWindowShortcutAction.ToggleRealtimeSubtitle, vm.ResolveAction(Key.T, ModifierKeys.Control | ModifierKeys.Shift));
        }

        [TestMethod]
        public void Tab_TogglesPanelAndShowsVideoAudioDetails()
        {
            var shell = new MainShellViewModel();
            var engine = new FakePlayerEngine();
            engine.Properties["width"] = 1920.0;
            engine.Properties["height"] = 1080.0;
            engine.Properties["video-codec"] = "hevc (Main 10)";
            engine.Properties["estimated-vf-fps"] = 50.0;
            engine.Properties["video-params/bitrate"] = 12500.0;
            engine.Properties["video-params/pixelformat"] = "yuv420p10le";
            engine.Properties["hwdec-current"] = "d3d11va";
            engine.Properties["audio-codec"] = "aac (LC)";
            engine.Properties["audio-params/channel-count"] = 2.0;
            engine.Properties["audio-params/samplerate"] = 48000.0;
            engine.Properties["audio-bitrate"] = 192000.0;
            engine.Properties["current-tracks/audio/lang"] = "zh";
            engine.Properties["file-format"] = "mpegts";
            engine.Properties["duration"] = 3725.0;
            shell.InjectServices(new EpgService(), engine, new UserDataStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srcbox-media-" + System.Guid.NewGuid().ToString("N"))));
            shell.CurrentChannel = new Channel { Id = "cctv1", TvgId = "cctv1", Name = "CCTV1", Tag = new Source { Id = "s", Url = "http://upstream.test/live.m3u8" } };
            shell.PlaybackMode = PlaybackMode.Live;

            shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.ToggleMediaInfo);
            Assert.IsTrue(shell.MediaInfoPanelVisible);
            Assert.AreEqual("CCTV1", shell.MediaInfo.PanelTitle);

            string Value(ObservableCollection<MediaInfoRow> rows, string label)
                => rows.FirstOrDefault(r => r.Label == label)?.Value;

            Assert.AreEqual("hevc (Main 10)", Value(shell.MediaInfo.VideoRows, "编码"));
            Assert.AreEqual("1920 × 1080", Value(shell.MediaInfo.VideoRows, "分辨率"));
            Assert.AreEqual("50 fps", Value(shell.MediaInfo.VideoRows, "帧率"));
            Assert.AreEqual("12.5 Mbps", Value(shell.MediaInfo.VideoRows, "码率"));
            Assert.AreEqual("yuv420p10le", Value(shell.MediaInfo.VideoRows, "像素格式"));
            Assert.AreEqual("D3D11VA", Value(shell.MediaInfo.VideoRows, "硬件解码"));

            Assert.AreEqual("aac (LC)", Value(shell.MediaInfo.AudioRows, "编码"));
            Assert.AreEqual("2 声道 (立体声)", Value(shell.MediaInfo.AudioRows, "声道"));
            Assert.AreEqual("48 kHz", Value(shell.MediaInfo.AudioRows, "采样率"));
            Assert.AreEqual("192 kbps", Value(shell.MediaInfo.AudioRows, "码率"));
            Assert.AreEqual("zh", Value(shell.MediaInfo.AudioRows, "音轨"));

            Assert.AreEqual("mpegts", Value(shell.MediaInfo.OtherRows, "封装格式"));
            Assert.AreEqual("1:02:05", Value(shell.MediaInfo.OtherRows, "时长"));

            // Pressing Tab again hides the panel.
            shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.ToggleMediaInfo);
            Assert.IsFalse(shell.MediaInfoPanelVisible);
        }

        [TestMethod]
        public void VodPanel_ShowsMediaTitleInsteadOfStaleLiveChannel()
        {
            var shell = new MainShellViewModel();
            var engine = new FakePlayerEngine();
            shell.InjectServices(new EpgService(), engine, new UserDataStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srcbox-vod-" + System.Guid.NewGuid().ToString("N"))));
            // The last live channel is still referenced while VOD is playing.
            shell.CurrentChannel = new Channel { Id = "cctv1", TvgId = "cctv1", Name = "CCTV1", Tag = new Source { Id = "s", Url = "http://upstream.test/live.m3u8" } };
            shell.PlaybackMode = PlaybackMode.Vod;
            shell.VodDock.SetNowPlaying(new VodItem { SiteId = "s1", SiteName = "站点A", VodId = "v1", Title = "测试影片" }, 3, "站点A");
            shell.RefreshPlaybackInfo();

            shell.ToggleMediaInfoPanel();

            Assert.AreEqual("测试影片", shell.MediaInfo.PanelTitle, "VOD shows the media title, not the stale live channel");
            StringAssert.Contains(shell.MediaInfo.PanelSubtitle, "第 3 集");
            Assert.AreEqual("点播", shell.MediaInfo.OtherRows.FirstOrDefault(r => r.Label == "播放模式")?.Value);
        }

        [TestMethod]
        public void Stop_HidesMediaInfoPanel()
        {
            var shell = new MainShellViewModel();
            shell.ShortcutActions.ExecuteAction(MainWindowShortcutAction.ToggleMediaInfo);
            Assert.IsTrue(shell.MediaInfoPanelVisible);

            shell.DispatchPlaybackEvent(new StopPlayback(false));
            Assert.IsFalse(shell.MediaInfoPanelVisible);
        }

        [TestMethod]
        public void Formatting_HandlesMissingAndCommonValues()
        {
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatVideoBitrate(null, null));
            Assert.AreEqual("850 kbps", MainWindowMediaInfoViewModel.FormatVideoBitrate(null, 850_000));
            Assert.AreEqual("1.5 Mbps", MainWindowMediaInfoViewModel.FormatVideoBitrate(null, 1_500_000));
            Assert.AreEqual("12 Mbps", MainWindowMediaInfoViewModel.FormatVideoBitrate(12000, null));
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatAudioBitrate(null));
            Assert.AreEqual("128 kbps", MainWindowMediaInfoViewModel.FormatAudioBitrate(128_000));
            Assert.AreEqual("44.1 kHz", MainWindowMediaInfoViewModel.FormatSampleRate(44100));
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatSampleRate(0));
            Assert.AreEqual("软件", MainWindowMediaInfoViewModel.FormatHwDecode(null, null));
            Assert.AreEqual("软件", MainWindowMediaInfoViewModel.FormatHwDecode("no", "auto"));
            Assert.AreEqual("NVDEC", MainWindowMediaInfoViewModel.FormatHwDecode("nvdec", "auto"));
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatDuration(null));
            Assert.AreEqual("0:42", MainWindowMediaInfoViewModel.FormatDuration(42));
            Assert.AreEqual("2:03:04", MainWindowMediaInfoViewModel.FormatDuration(7384));
            Assert.AreEqual("-", MainWindowMediaInfoViewModel.FormatChannels(null));
            Assert.AreEqual("6 声道", MainWindowMediaInfoViewModel.FormatChannels(6));
        }
    }
}
