using System;
using System.IO;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodPlaybackLayoutTests
    {
        [TestMethod]
        public void SkipStore_StoresMarkersPerSeriesAndPersists()
        {
            var path = Path.Combine(Path.GetTempPath(), "srcbox-vod-skip-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new VodSkipStore(path);
                var keyA = VodSkipStore.KeyFor("漫长的季节");
                store.Save(keyA, "漫长的季节", 420, 2400, true);
                store.Save(VodSkipStore.KeyFor("繁花"), "繁花", 180, 0, false);

                var reloaded = new VodSkipStore(path);
                var a = reloaded.Find("漫长的季节");
                Assert.IsNotNull(a);
                Assert.AreEqual(420, a!.IntroSeconds);
                Assert.AreEqual(2400, a.OutroSeconds);
                Assert.IsTrue(a.Enabled);
                var b = reloaded.Find("繁花");
                Assert.IsNotNull(b);
                Assert.AreEqual(180, b!.IntroSeconds);
                Assert.IsFalse(b.Enabled);
                Assert.IsNull(reloaded.Find("不存在的剧"));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [TestMethod]
        public void SkipStore_InvalidMarkersAreSanitizedAndClearRemovesEntry()
        {
            var path = Path.Combine(Path.GetTempPath(), "srcbox-vod-skip-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new VodSkipStore(path);
                var key = VodSkipStore.KeyFor("繁花");
                store.Save(key, "繁花", 300, 200, true);
                var entry = store.Find("繁花");
                Assert.IsNotNull(entry);
                Assert.AreEqual(0, entry!.OutroSeconds, "an outro before the intro is discarded");

                store.Save(key, "繁花", 0, 0, true);
                Assert.IsNull(store.Find("繁花"), "clearing both markers removes the series entry");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [TestMethod]
        public void SpeedResolve_IncludesVodButLeavesLiveDisabled()
        {
            var sync = new MainWindowPlaybackSpeedOverlaySyncActionsViewModel();
            Assert.IsTrue(MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(PlaybackMode.Replay));
            Assert.IsTrue(MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(PlaybackMode.Timeshift));
            Assert.IsTrue(MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(PlaybackMode.RecordingPlayback));
            Assert.IsTrue(MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(PlaybackMode.Vod));
            Assert.IsFalse(MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(PlaybackMode.Live));
            Assert.IsFalse(MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(PlaybackMode.Stopped));
            Assert.IsFalse(sync.ResolveEnabled(PlaybackMode.Live, false, true, false, false),
                "live must stay disabled even while a program is playing");
            Assert.IsFalse(sync.ResolveEnabled(PlaybackMode.Stopped, false, true, true, true));
            Assert.IsTrue(sync.ResolveEnabled(PlaybackMode.Replay, false, true, false, false));
            Assert.IsFalse(sync.ResolveEnabled(PlaybackMode.Replay, false, false, false, false));
            Assert.IsTrue(sync.ResolveEnabled(PlaybackMode.Timeshift, true, false, false, false));
            Assert.IsFalse(sync.ResolveEnabled(PlaybackMode.Timeshift, false, true, false, false));
            Assert.IsTrue(sync.ResolveEnabled(PlaybackMode.RecordingPlayback, false, false, true, false));
            Assert.IsTrue(sync.ResolveEnabled(PlaybackMode.Vod, false, false, false, isVodPlaying: true));
            Assert.IsFalse(sync.ResolveEnabled(PlaybackMode.Vod, false, false, false, false));
        }

        [TestMethod]
        public void Shell_EnablesSpeedForVodTimeshiftReplayButNotLive()
        {
            var shell = new MainShellViewModel();
            shell.DispatchPlaybackEvent(new StartReplayPlayback("", null, ""));
            Assert.AreEqual(PlaybackMode.Replay, shell.PlaybackMode);
            Assert.IsTrue(shell.IsSpeedEnabled, "speed should be enabled for Replay");

            shell.DispatchPlaybackEvent(new StartTimeshiftPlayback("", DateTime.Now, null, ""));
            Assert.AreEqual(PlaybackMode.Timeshift, shell.PlaybackMode);
            Assert.IsTrue(shell.IsSpeedEnabled, "speed should be enabled for Timeshift");

            shell.DispatchPlaybackEvent(new StartRecordingPlayback(""));
            Assert.AreEqual(PlaybackMode.RecordingPlayback, shell.PlaybackMode);
            Assert.IsTrue(shell.IsSpeedEnabled, "speed should be enabled for RecordingPlayback");

            shell.DispatchPlaybackEvent(new StartVodPlayback("", "漫长的季节", 3));
            Assert.AreEqual(PlaybackMode.Vod, shell.PlaybackMode);
            Assert.IsTrue(shell.IsSpeedEnabled, "speed should be enabled for VOD");

            shell.DispatchPlaybackEvent(new StartLivePlayback("", null, ""));
            Assert.AreEqual(PlaybackMode.Live, shell.PlaybackMode);
            Assert.IsFalse(shell.IsSpeedEnabled, "live playback must not expose speed control");
        }

        [TestMethod]
        public void SkipRules_IntroAppliesOnlyInsideIntroAndNotAfterAlreadyApplied()
        {
            var entry = new VodSkipEntry { IntroSeconds = 60, OutroSeconds = 2400, Enabled = true };
            Assert.AreEqual(60d, VodSkipPlaybackRules.GetIntroSeekTarget(entry, 5, 2700, false)!.Value);
            Assert.IsNull(VodSkipPlaybackRules.GetIntroSeekTarget(entry, 5, 2700, true), "applied intro should not loop");
            Assert.IsNull(VodSkipPlaybackRules.GetIntroSeekTarget(entry, 90, 2700, false), "already past intro");
            entry.Enabled = false;
            Assert.IsNull(VodSkipPlaybackRules.GetIntroSeekTarget(entry, 5, 2700, false), "disabled skip must not seek");
        }

        [TestMethod]
        public void SkipRules_OutroTriggersAtMarkerOnlyWhenEnabled()
        {
            var entry = new VodSkipEntry { IntroSeconds = 60, OutroSeconds = 2400, Enabled = true };
            Assert.IsFalse(VodSkipPlaybackRules.IsInOutro(entry, 2300, 2700));
            Assert.IsTrue(VodSkipPlaybackRules.IsInOutro(entry, 2400, 2700));
            entry.Enabled = false;
            Assert.IsFalse(VodSkipPlaybackRules.IsInOutro(entry, 2400, 2700));
        }

        [TestMethod]
        public void SkipRules_AutoSeekOnlyForFullySeekableStreams()
        {
            Assert.IsTrue(VodSkipPlaybackRules.CanAutoSeek(seekable: true, partiallySeekable: false));
            Assert.IsTrue(VodSkipPlaybackRules.CanAutoSeek(seekable: true, partiallySeekable: null),
                "an mpv build without partially-seekable keeps normal seeking");
            Assert.IsFalse(VodSkipPlaybackRules.CanAutoSeek(seekable: false, partiallySeekable: false));
            Assert.IsFalse(VodSkipPlaybackRules.CanAutoSeek(seekable: true, partiallySeekable: true),
                "cache-only HTTP-TS streams report partially-seekable and must not auto-seek");
            Assert.IsFalse(VodSkipPlaybackRules.CanAutoSeek(seekable: null, partiallySeekable: true));
        }

        [TestMethod]
        public void Shell_LiveInfoShowsChannelNameAndMode()
        {
            var shell = new MainShellViewModel();
            shell.CurrentChannel = new Channel { Name = "广东卫视", TvgId = "gd" };
            shell.DispatchPlaybackEvent(new StartLivePlayback("gd", null, ""));

            Assert.AreEqual(PlaybackMode.Live, shell.PlaybackMode);
            Assert.AreEqual("广东卫视", shell.PlaybackInfoTitle);
            Assert.IsTrue(shell.PlaybackInfoVisible);
            Assert.IsFalse(string.IsNullOrWhiteSpace(shell.PlaybackInfoModeText));
        }

        [TestMethod]
        public void Shell_PlaybackTickDoesNotReRaisePlaybackInfoVisible()
        {
            var shell = new MainShellViewModel();
            shell.CurrentChannel = new Channel { Name = "广东卫视", TvgId = "gd" };
            shell.DispatchPlaybackEvent(new StartLivePlayback("gd", null, ""));

            var visibleNotifications = 0;
            shell.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainShellViewModel.PlaybackInfoVisible))
                    visibleNotifications++;
            };
            shell.RefreshPlaybackInfo();
            shell.RefreshPlaybackInfo();

            Assert.AreEqual(0, visibleNotifications, "repeated ticks must not restart the overlay hide timer");
        }
    }
}
