using System;
using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ArchiveAvailableHintTests
    {
        [TestMethod]
        public void WindowStart_ClampsConfiguredHoursToSupportedRange()
        {
            var now = new DateTime(2026, 12, 26, 3, 0, 0);
            Assert.AreEqual(now.AddHours(-1), LibmpvIptvClient.Services.ArchiveAvailableHint.WindowStart(now, 0));
            Assert.AreEqual(now.AddHours(-72), LibmpvIptvClient.Services.ArchiveAvailableHint.WindowStart(now, 72));
            Assert.AreEqual(now.AddHours(-168), LibmpvIptvClient.Services.ArchiveAvailableHint.WindowStart(now, 500));
        }

        [TestMethod]
        public void Build_FormatsWindowStartWithTemplateAndHandlesBadTemplate()
        {
            var start = new DateTime(2026, 12, 23, 15, 4, 0);
            Assert.AreEqual("可回看至 12-23 15:04",
                LibmpvIptvClient.Services.ArchiveAvailableHint.Build(start, "可回看至 {0:MM-dd HH:mm}"));
            Assert.AreEqual("", LibmpvIptvClient.Services.ArchiveAvailableHint.Build(start, ""));
            Assert.AreEqual("", LibmpvIptvClient.Services.ArchiveAvailableHint.Build(start, "{bad"));
        }

        [TestMethod]
        public void Shell_ShowsHintForArchiveModesOnlyWhenGuardIsOn()
        {
            var original = AppSettings.Current;
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var shell = new MainShellViewModel();

                shell.PlaybackMode = PlaybackMode.Replay;
                shell.HandlePlaybackTick(0, 0, true);
                Assert.IsFalse(shell.HasArchiveAvailableHint, "guard off keeps the legacy meter");

                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
                AppSettings.Current.Replay.DurationHours = 72;
                shell.PlaybackMode = PlaybackMode.Live;
                shell.PlaybackMode = PlaybackMode.Replay;
                Assert.IsTrue(shell.HasArchiveAvailableHint);
                var expected = LibmpvIptvClient.Services.ArchiveAvailableHint.WindowStart(DateTime.Now, 72);
                StringAssert.Contains(shell.ArchiveAvailableHint, expected.ToString("MM-dd HH:mm"));

                AppSettings.Current.Timeshift.DurationHours = 6;
                shell.PlaybackMode = PlaybackMode.Live;
                shell.PlaybackMode = PlaybackMode.Timeshift;
                var timeshiftStart = LibmpvIptvClient.Services.ArchiveAvailableHint.WindowStart(DateTime.Now, 6);
                StringAssert.Contains(shell.ArchiveAvailableHint, timeshiftStart.ToString("MM-dd HH:mm"));

                shell.PlaybackMode = PlaybackMode.Live;
                Assert.IsFalse(shell.HasArchiveAvailableHint, "live playback does not show archive range");
            }
            finally { AppSettings.Current = original; }
        }
    }
}
