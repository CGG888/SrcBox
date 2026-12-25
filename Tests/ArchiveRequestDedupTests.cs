using System;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ArchiveRequestDedupTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);
        const string Template = "http://h/a.m3u8?start=${(b)yyyyMMddHHmmss}&end=${(e)yyyyMMddHHmmss}";

        static Channel MakeChannel(string id = "dedup1")
        {
            var source = new Source { Id = id + "-src", Name = "line", Url = "http://h/live.m3u8" };
            var channel = new Channel { Id = id, TvgId = id, Name = "Dedup " + id, CatchupSource = Template, Tag = source };
            channel.Sources.Add(source);
            return channel;
        }

        static (MainShellViewModel Shell, FakePlayerEngine Engine) MakeShell(UserDataStore store)
        {
            var engine = new FakePlayerEngine();
            var shell = new MainShellViewModel();
            shell.InjectServices(new EpgService(), engine, store);
            shell.PlaybackMode = PlaybackMode.Replay;
            return (shell, engine);
        }

        static string NewDir()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srcbox-dedup-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDelete(string dir)
        {
            try { System.IO.Directory.Delete(dir, true); } catch { }
        }

        [TestMethod]
        public void ComposeKey_RoundsToMinuteAndSeparatesModeSourceAndChannel()
        {
            var start = new DateTime(2026, 12, 26, 2, 15, 45);
            var key = ArchiveRequestDedup.ComposeKey("CCTV1", "http://h/live.m3u8$$alt", start, false);

            Assert.AreEqual(ArchiveRequestDedup.ComposeKey("cctv1", "http://h/live.m3u8", start.AddSeconds(10), false), key);
            Assert.AreNotEqual(ArchiveRequestDedup.ComposeKey("CCTV1", "http://h/live.m3u8", start, true), key);
            Assert.AreNotEqual(ArchiveRequestDedup.ComposeKey("CCTV1", "http://h/live.m3u8", start.AddMinutes(1), false), key);
            Assert.AreNotEqual(ArchiveRequestDedup.ComposeKey("CCTV1", "http://h/other.m3u8", start, false), key);
        }

        [TestMethod]
        public void Dedup_OnlyBlocksConfirmedRequestsInsideFiveMinutes()
        {
            var dedup = new ArchiveRequestDedup();
            var key = ArchiveRequestDedup.ComposeKey("cctv1", "http://h/live.m3u8", new DateTime(2026, 12, 26, 2, 0, 0), false);

            Assert.IsFalse(dedup.IsDuplicate(key, T0), "unconfirmed request must stay retryable");
            dedup.Confirm(key, T0);
            Assert.IsTrue(dedup.IsDuplicate(key, T0.AddMinutes(4)));
            Assert.IsFalse(dedup.IsDuplicate(key, T0.AddMinutes(5)), "window is five minutes");
        }

        [TestMethod]
        public void Dedup_PrunesExpiredEntriesAndBoundsCapacity()
        {
            var dedup = new ArchiveRequestDedup();
            dedup.Confirm("old", T0);
            Assert.IsFalse(dedup.IsDuplicate("old", T0.AddMinutes(6)));

            for (int i = 0; i < ArchiveRequestDedup.MaxEntries + 5; i++)
                dedup.Confirm("k" + i, T0.AddSeconds(i));
            Assert.IsFalse(dedup.IsDuplicate("k0", T0.AddSeconds(ArchiveRequestDedup.MaxEntries + 4)),
                "oldest entry is evicted once capacity is reached");
            Assert.IsTrue(dedup.IsDuplicate("k" + (ArchiveRequestDedup.MaxEntries + 4), T0.AddSeconds(ArchiveRequestDedup.MaxEntries + 4)));
        }

        [TestMethod]
        public void PlayCatchupAt_SkipsConfirmedDuplicateOnlyWhenGuardIsOn()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
                AppSettings.Current.Replay.DurationHours = 72;
                var store = new UserDataStore(dir);
                var channel = MakeChannel("dedup-live");
                var (shell, engine) = MakeShell(store);
                shell.CurrentChannel = channel;
                var now = DateTime.Now;
                var start = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddMinutes(-10);

                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start, keepTimeshiftMode: false);
                Assert.AreEqual(1, engine.Played.Count);

                // Request not yet confirmed (no playback progress): a retry is still allowed.
                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start, keepTimeshiftMode: false);
                Assert.AreEqual(2, engine.Played.Count, "failed or unconfirmed requests stay retryable");

                // Playback starts: the latest request is now confirmed and briefly remembered.
                shell.ChannelPlaybackActions.CheckPlaybackStarted(1.0);
                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start.AddSeconds(20), keepTimeshiftMode: false);
                Assert.AreEqual(2, engine.Played.Count, "same minute after confirmation sends no duplicate request");

                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start.AddMinutes(2), keepTimeshiftMode: false);
                Assert.AreEqual(3, engine.Played.Count, "a different minute is a different request");

                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = false;
                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start.AddSeconds(20), keepTimeshiftMode: false);
                Assert.AreEqual(4, engine.Played.Count, "switch off restores legacy behaviour");
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }
    }
}
