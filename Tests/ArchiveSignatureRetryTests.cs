using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ArchiveSignatureRetryRulesTests
    {
        [TestMethod]
        public void ShouldRefreshAndRetry_OnlyFor502RedirectLimitWithRecentPlayableAndNoRetryYet()
        {
            Assert.IsTrue(ArchiveSignatureRetry.ShouldRefreshAndRetry(
                ArchiveFailureKind.OutOfRangeOrNoArchive, hasRecentPlayableEvidence: true, alreadyRetried: false));

            Assert.IsFalse(ArchiveSignatureRetry.ShouldRefreshAndRetry(
                ArchiveFailureKind.SourceUnsupported, true, false), "409 never refreshes");
            Assert.IsFalse(ArchiveSignatureRetry.ShouldRefreshAndRetry(
                ArchiveFailureKind.GatewayError, true, false), "generic 502 never refreshes");
            Assert.IsFalse(ArchiveSignatureRetry.ShouldRefreshAndRetry(
                ArchiveFailureKind.Unknown, true, false));
            Assert.IsFalse(ArchiveSignatureRetry.ShouldRefreshAndRetry(
                ArchiveFailureKind.OutOfRangeOrNoArchive, false, false), "no playable evidence means source failure");
            Assert.IsFalse(ArchiveSignatureRetry.ShouldRefreshAndRetry(
                ArchiveFailureKind.OutOfRangeOrNoArchive, true, true), "a second failure does not refresh again");
        }

        [TestMethod]
        public void IsUrlChanged_RequiresUsableDifferentUrl()
        {
            Assert.IsTrue(ArchiveSignatureRetry.IsUrlChanged("http://h/a?token=1", "http://h/a?token=2"));
            Assert.IsFalse(ArchiveSignatureRetry.IsUrlChanged("http://h/a?token=1", "http://h/a?token=1"));
            Assert.IsFalse(ArchiveSignatureRetry.IsUrlChanged(" http://h/a?token=1 ", "http://h/a?token=1"));
            Assert.IsFalse(ArchiveSignatureRetry.IsUrlChanged("http://h/a", ""));
            Assert.IsFalse(ArchiveSignatureRetry.IsUrlChanged("http://h/a", null));
        }
    }

    [TestClass]
    public class ArchiveSignatureRetryIntegrationTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);
        const string OldTemplate = "http://old.test/archive?start=${(b)yyyyMMddHHmmss}&end=${(e)yyyyMMddHHmmss}";
        const string NewTemplate = "http://new.test/archive?start=${(b)yyyyMMddHHmmss}&end=${(e)yyyyMMddHHmmss}";

        static Channel MakeChannel(string template, string sourceUrl = "http://old.test/live.m3u8")
        {
            var source = new Source { Id = "sig-src", Name = "line", Url = sourceUrl };
            var channel = new Channel
            {
                Id = "sig1", TvgId = "sig1", Name = "Sig One", Group = "G",
                Catchup = "append", CatchupSource = template, Tag = source
            };
            channel.Sources.Add(source);
            return channel;
        }

        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-sig-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        static void SeedRecentPlayable(UserDataStore store, Channel channel, DateTime utcNow)
        {
            var key = UserDataStore.ComputeChannelKey(channel);
            PlaybackHealthMemory.RecordSuccess(store, key, channel.Tag!.Url, 900, utcNow.AddMinutes(-40));
            PlaybackHealthMemory.RecordSuccess(store, key, channel.Tag!.Url, 900, utcNow.AddMinutes(-20));
            PlaybackHealthMemory.RecordSuccess(store, key, channel.Tag!.Url, 900, utcNow.AddMinutes(-1));
        }

        static (MainShellViewModel Shell, FakePlayerEngine Engine, UserDataStore Store, Channel Channel) Setup(
            bool seedEvidence, string dir, DateTime nowUtc)
        {
            AppSettings.Current = new PlaybackSettings();
            AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
            AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
            AppSettings.Current.Replay.DurationHours = 72;
            AppSettings.Current.Replay.UrlFormat = "";
            AppSettings.Current.Timeshift.UrlFormat = "";
            var store = new UserDataStore(dir);
            var channel = MakeChannel(OldTemplate);
            if (seedEvidence) SeedRecentPlayable(store, channel, nowUtc);
            var engine = new FakePlayerEngine();
            var shell = new MainShellViewModel();
            shell.InjectServices(new EpgService(), engine, store);
            shell.Channels = new List<Channel> { channel };
            shell.CurrentChannel = channel;
            shell.CurrentSourceUrl = "http://playlist.test/list.m3u8";
            shell.PlaybackMode = PlaybackMode.Replay;
            shell.CurrentUrl = "http://old.test/archive?start=1&end=2";
            var now = DateTime.Now;
            shell.ArchiveRequestedStart = now.AddMinutes(-10);
            // A stable programme window keeps the archive URL's end time independent of the wall
            // clock; without it a retry built in a later second always looks like a changed URL.
            shell.CurrentPlayingProgram = new EpgProgram
            {
                Title = "Sig Program",
                Start = now.AddMinutes(-40),
                End = now.AddMinutes(30)
            };
            return (shell, engine, store, channel);
        }

        [TestMethod]
        public async Task RefreshedPlaylistWithChangedUrl_RetriesOnceAndPlaysNewArchiveUrl()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                var nowUtc = DateTime.UtcNow;
                var (shell, engine, store, channel) = Setup(seedEvidence: true, dir, nowUtc);
                var start = DateTime.Now.AddMinutes(-10);
                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start, keepTimeshiftMode: false);
                Assert.AreEqual(1, engine.Played.Count);
                StringAssert.Contains(engine.Played[0], "http://old.test/archive");
                var failedUrl = shell.CurrentUrl;
                engine.Played.Clear();

                var refreshCalls = 0;
                shell.ChannelPlaybackActions.RefreshPlaylistOverride = _ =>
                {
                    refreshCalls++;
                    shell.Channels = new List<Channel> { MakeChannel(NewTemplate) };
                    return Task.FromResult(true);
                };

                var retried = await shell.ChannelPlaybackActions.TryRefreshArchiveAndRetryAsync(
                    channel, start, failedUrl, keepTimeshiftMode: false);

                Assert.IsTrue(retried);
                Assert.AreEqual(1, refreshCalls);
                Assert.AreEqual(1, engine.Played.Count);
                StringAssert.Contains(engine.Played[0], "http://new.test/archive");
                StringAssert.Contains(shell.CurrentUrl, "http://new.test/archive");

                // A further failed diagnostics pass must not refresh again.
                var retriedAgain = await shell.ChannelPlaybackActions.TryRefreshArchiveAndRetryAsync(
                    channel, start, failedUrl, keepTimeshiftMode: false);
                Assert.IsFalse(retriedAgain);
                Assert.AreEqual(1, refreshCalls, "only one refresh/retry per archive request");
                Assert.AreEqual(1, engine.Played.Count);
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public async Task RefreshedPlaylistWithUnchangedUrl_DoesNotRetry()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                var (shell, engine, _, channel) = Setup(seedEvidence: true, dir, DateTime.UtcNow);
                var start = DateTime.Now.AddMinutes(-10);
                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start, keepTimeshiftMode: false);
                var failedUrl = shell.CurrentUrl;
                engine.Played.Clear();

                shell.ChannelPlaybackActions.RefreshPlaylistOverride = _ =>
                {
                    shell.Channels = new List<Channel> { MakeChannel(OldTemplate) };
                    return Task.FromResult(true);
                };

                var retried = await shell.ChannelPlaybackActions.TryRefreshArchiveAndRetryAsync(
                    channel, start, failedUrl, keepTimeshiftMode: false);

                Assert.IsFalse(retried, "same URL after refresh is treated as no archive");
                Assert.AreEqual(0, engine.Played.Count);
                Assert.AreEqual(failedUrl, shell.CurrentUrl);
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public async Task MissingRecentPlayableEvidence_SkipsRefreshEntirely()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                var (shell, engine, _, channel) = Setup(seedEvidence: false, dir, DateTime.UtcNow);
                var start = DateTime.Now.AddMinutes(-10);
                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start, keepTimeshiftMode: false);
                var failedUrl = shell.CurrentUrl;
                engine.Played.Clear();

                var refreshCalls = 0;
                shell.ChannelPlaybackActions.RefreshPlaylistOverride = _ =>
                {
                    refreshCalls++;
                    shell.Channels = new List<Channel> { MakeChannel(NewTemplate) };
                    return Task.FromResult(true);
                };

                var retried = await shell.ChannelPlaybackActions.TryRefreshArchiveAndRetryAsync(
                    channel, start, failedUrl, keepTimeshiftMode: false);

                Assert.IsFalse(retried);
                Assert.AreEqual(0, refreshCalls, "no recent live playback means source/gateway failure, no refresh");
                Assert.AreEqual(0, engine.Played.Count);
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public async Task RefreshFailure_DoesNotRetry()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                var (shell, engine, _, channel) = Setup(seedEvidence: true, dir, DateTime.UtcNow);
                var start = DateTime.Now.AddMinutes(-10);
                shell.ChannelPlaybackActions.PlayCatchupAt(channel, start, keepTimeshiftMode: false);
                var failedUrl = shell.CurrentUrl;
                engine.Played.Clear();

                shell.ChannelPlaybackActions.RefreshPlaylistOverride = _ => Task.FromResult(false);

                var retried = await shell.ChannelPlaybackActions.TryRefreshArchiveAndRetryAsync(
                    channel, start, failedUrl, keepTimeshiftMode: false);

                Assert.IsFalse(retried);
                Assert.AreEqual(0, engine.Played.Count);
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void RecentSuccessCheck_RequiresConfirmedGoodEvidenceInsideWindow()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                var nowUtc = T0;
                var (shell, _, store, channel) = Setup(seedEvidence: false, dir, nowUtc);
                Assert.IsFalse(ArchiveSignatureRetry.HasRecentPlayableEvidence(store, channel, nowUtc));

                SeedRecentPlayable(store, channel, nowUtc);
                Assert.IsTrue(ArchiveSignatureRetry.HasRecentPlayableEvidence(store, channel, nowUtc));

                Assert.IsFalse(ArchiveSignatureRetry.HasRecentPlayableEvidence(
                    store, channel, nowUtc.AddMinutes(31)),
                    "last success older than the 30 minute evidence window is stale");
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }
    }
}
