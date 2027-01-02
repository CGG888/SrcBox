using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Regression guards for the log classification cleanup: playback logs must carry the mode's own
    /// domain tag and the mode's own identity (a VOD log must never name the stale live channel), and
    /// high-frequency UI details must not flood Info.
    /// </summary>
    [TestClass]
    public class LogClassificationTests
    {
        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(LogClassificationTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "LibmpvIptvClient.csproj"))) return dir.FullName;
            }
            return null;
        }

        private static string Source(string relativePath)
        {
            var root = FindRepoRoot();
            if (root == null) return "";
            var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }

        [TestMethod]
        public void PlaybackLogs_UseModeTagAndModeIdentity()
        {
            var tick = Source("Architecture/Presentation/View/MainWindowPlaybackTickManager.cs");
            var shell = Source("Architecture/Presentation/Mvvm/MainWindow/MainShellViewModel.cs");
            if (tick.Length == 0 || shell.Length == 0) return;

            StringAssert.Contains(tick, "_shell.PlaybackLogTag()", "tick logs must use the mode's domain tag");
            StringAssert.Contains(tick, "_shell.PlaybackLogSubject()", "tick logs must use the mode's identity");
            StringAssert.Contains(shell, "PlaybackLogTag()");
            StringAssert.Contains(shell, "PlaybackLogSubject()");
            Assert.IsFalse(shell.Contains("播放已恢复 channel={channel}"),
                "VOD buffering/recovery must not report the stale live channel");
            Assert.IsFalse(tick.Contains("开始加载媒体 channel={_shell.CurrentChannel"),
                "the media-load log must not use the live channel for VOD");
            StringAssert.Contains(shell, "case PlaybackMode.Vod:", "subject has a dedicated VOD branch");
            StringAssert.Contains(shell, "VodDock.NowTitle", "VOD identity comes from the VOD title, not CurrentChannel");
        }

        [TestMethod]
        public void HighFrequencyUiDetails_AreNotLoggedAtInfo()
        {
            var channel = Source("Models/Channel.cs");
            var overlay = Source("Architecture/Presentation/View/MainWindowOverlayManager.cs");
            var notice = Source("MainWindow.PlaybackNotice.partial.cs");
            var epg = Source("Architecture/Presentation/Mvvm/MainWindow/MainWindowEpgActionsViewModel.cs");
            if (channel.Length == 0 || overlay.Length == 0 || notice.Length == 0 || epg.Length == 0) return;

            Assert.IsFalse(channel.Contains("[HealthColor]"), "the health colour getter must not log its own module at Info");
            StringAssert.Contains(channel, "Logger.Debug($\"[Channel] 健康色");
            Assert.IsFalse(overlay.Contains("[Cursor]"), "cursor polling must not log [Cursor]");
            StringAssert.Contains(overlay, "[Overlay] 全屏光标");
            Assert.IsFalse(notice.Contains("[Playback] 浮层直通模式"));
            StringAssert.Contains(notice, "Logger.Debug(");
            Assert.IsFalse(epg.Contains("Unmatched channels"), "the full unmatched channel list must not be logged");
            StringAssert.Contains(epg, "频道匹配汇总");
        }

        [TestMethod]
        public void VideoAreaSwitch_IsTaggedPlaybackNotWebRemote()
        {
            var startup = Source("MainWindow.EventsAndStartup.partial.cs");
            if (startup.Length == 0) return;

            Assert.IsFalse(startup.Contains("[WebRemote] 已切到视频区域"));
            StringAssert.Contains(startup, "[Playback] 已切换到视频显示区域");
            Assert.IsFalse(startup.Contains("Logger.Info(\"[Playback] 已切换到视频显示区域"));
        }

        [TestMethod]
        public void CacheProfileDetail_IsDebugNotInfo()
        {
            var mpv = Source("MpvPlayer.cs");
            if (mpv.Length == 0) return;

            StringAssert.Contains(mpv, "Logger.Debug($\"[Player] 加载缓存策略");
            Assert.IsFalse(mpv.Contains("Logger.Info($\"[Player] 加载缓存策略"));
        }
    }
}
