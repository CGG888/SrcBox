using System;
using System.IO;
using System.Text.Json;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PlaybackHealthRulesTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 26, 1, 0, 0, DateTimeKind.Utc);

        [TestMethod]
        public void Success_TracksHourlySessionsAndResetsConsecutiveFailures()
        {
            var stats = new SourcePlaybackStats();
            PlaybackHealthRules.RecordFailure(stats, "startup_timeout", false, T0);
            PlaybackHealthRules.RecordFailure(stats, "startup_timeout", false, T0.AddSeconds(5));
            Assert.AreEqual(2, stats.ConsecutiveFailures);

            PlaybackHealthRules.RecordSuccess(stats, 1200, T0.AddMinutes(1));
            Assert.AreEqual(0, stats.ConsecutiveFailures);
            Assert.AreEqual(1.0, stats.SuccessWeight, 1e-9);
            Assert.AreEqual(1, stats.Sessions);

            PlaybackHealthRules.RecordSuccess(stats, 1400, T0.AddMinutes(5));
            Assert.AreEqual(1, stats.Sessions, "same session inside ten minutes");
            Assert.AreEqual(1300, stats.FirstFrameAvgMs, 1e-6);

            PlaybackHealthRules.RecordSuccess(stats, 1000, T0.AddMinutes(20));
            Assert.AreEqual(2, stats.Sessions, "a ten-minute gap starts a new session");
        }

        [TestMethod]
        public void Weights_HalveAfterFourteenDaysAndConfidenceExpires()
        {
            var stats = new SourcePlaybackStats();
            PlaybackHealthRules.RecordSuccess(stats, 1000, T0);
            PlaybackHealthRules.RecordSuccess(stats, 1000, T0.AddMinutes(20));
            PlaybackHealthRules.RecordSuccess(stats, 1000, T0.AddMinutes(40));
            Assert.IsTrue(PlaybackHealthRules.HasConfidence(stats, T0));

            var after14Days = T0.AddMinutes(40).AddDays(14);
            var effective = PlaybackHealthRules.EffectiveWeights(stats, after14Days);
            Assert.AreEqual(1.5, effective.Success, 1e-6, "14-day half-life halves the weight");
            Assert.IsFalse(PlaybackHealthRules.HasConfidence(stats, after14Days));
            Assert.AreEqual(0.3, PlaybackHealthRules.Confidence(stats, after14Days), 1e-6);
        }

        [TestMethod]
        public void Confidence_RequiresThreeSamplesTwoSessionsAndSixtyPercent()
        {
            var single = new SourcePlaybackStats();
            PlaybackHealthRules.RecordSuccess(single, 1000, T0);
            PlaybackHealthRules.RecordSuccess(single, 1000, T0.AddSeconds(1));
            PlaybackHealthRules.RecordSuccess(single, 1000, T0.AddSeconds(2));
            Assert.AreEqual(1, single.Sessions);
            Assert.IsFalse(PlaybackHealthRules.HasConfidence(single, T0), "three samples in one session are not enough");
            Assert.AreEqual(PlaybackHealthVerdict.Unknown, PlaybackHealthRules.Evaluate(single, T0));

            var spread = new SourcePlaybackStats();
            PlaybackHealthRules.RecordSuccess(spread, 1000, T0);
            PlaybackHealthRules.RecordSuccess(spread, 1000, T0.AddMinutes(15));
            PlaybackHealthRules.RecordSuccess(spread, 1000, T0.AddMinutes(16));
            Assert.AreEqual(3.0, PlaybackHealthRules.EffectiveWeights(spread, T0.AddMinutes(16)).Success, 1e-9);
            Assert.AreEqual(2, spread.Sessions);
            Assert.AreEqual(0.6, PlaybackHealthRules.Confidence(spread, T0.AddMinutes(16)), 1e-9);
            Assert.IsTrue(PlaybackHealthRules.HasConfidence(spread, T0.AddMinutes(16)));
            Assert.AreEqual(PlaybackHealthVerdict.ConfirmedGood, PlaybackHealthRules.Evaluate(spread, T0.AddMinutes(16)));
        }

        [TestMethod]
        public void Cooldown_EscalatesFromTenMinutesToAnHourAndResetsOnSuccess()
        {
            var stats = new SourcePlaybackStats();
            for (int i = 0; i < 3; i++)
                PlaybackHealthRules.RecordFailure(stats, "startup_timeout", false, T0.AddSeconds(i * 10));

            var shortCooldown = PlaybackHealthRules.ActiveCooldown(stats, T0.AddSeconds(25));
            Assert.IsTrue(shortCooldown.HasValue);
            Assert.AreEqual(PlaybackHealthVerdict.Cooldown, PlaybackHealthRules.Evaluate(stats, T0.AddSeconds(25)));
            Assert.IsFalse(PlaybackHealthRules.ActiveCooldown(stats, T0.AddMinutes(11)).HasValue,
                "ten-minute cooldown expired");

            PlaybackHealthRules.RecordFailure(stats, "startup_timeout", false, T0.AddMinutes(30));
            PlaybackHealthRules.RecordFailure(stats, "startup_timeout", false, T0.AddMinutes(31));
            Assert.AreEqual(5, stats.ConsecutiveFailures);
            Assert.IsNotNull(PlaybackHealthRules.ActiveCooldown(stats, T0.AddMinutes(50)),
                "five failures escalate to one hour");
            Assert.IsTrue(PlaybackHealthRules.ActiveCooldown(stats, T0.AddMinutes(50)).GetValueOrDefault() > TimeSpan.FromMinutes(30));
            Assert.IsFalse(PlaybackHealthRules.ActiveCooldown(stats, T0.AddMinutes(92)).HasValue);

            PlaybackHealthRules.RecordSuccess(stats, 900, T0.AddMinutes(93));
            Assert.AreEqual(0, stats.ConsecutiveFailures);
            Assert.IsNull(PlaybackHealthRules.ActiveCooldown(stats, T0.AddMinutes(93)));
        }

        [TestMethod]
        public void SteadyFailures_LowerSteadyScoreWithoutStartingStartupCooldown()
        {
            var stats = new SourcePlaybackStats();
            for (int i = 0; i < 5; i++)
                PlaybackHealthRules.RecordFailure(stats, "steady_stall", steady: true, T0.AddSeconds(i));

            Assert.AreEqual(0, stats.ConsecutiveFailures);
            Assert.IsNull(PlaybackHealthRules.ActiveCooldown(stats, T0.AddMinutes(1)));
            Assert.AreEqual(5.0, stats.SteadyFailureWeight, 1e-9);
            Assert.AreEqual(0.0, stats.FailureWeight, 1e-9, "steady stalls do not count as startup failures");
            Assert.AreEqual(40.0, PlaybackHealthRules.ComputeScore(stats, T0.AddMinutes(1)), 1e-6,
                "steady score collapses to 0 while missing playable/first-frame evidence stays neutral");
        }

        [TestMethod]
        public void Score_UsesFiftyThirtyTwentyWeights()
        {
            var perfect = new SourcePlaybackStats
            {
                SuccessWeight = 4,
                FirstFrameWeight = 1,
                FirstFrameAvgMs = 1000,
                LastUpdatedUtc = T0
            };
            Assert.AreEqual(100.0, PlaybackHealthRules.ComputeScore(perfect, T0), 1e-6);

            var mixed = new SourcePlaybackStats
            {
                SuccessWeight = 1,
                FailureWeight = 1,
                SteadyFailureWeight = 0,
                FirstFrameWeight = 1,
                FirstFrameAvgMs = 5000,
                LastUpdatedUtc = T0
            };
            // playable 0.5, first-frame 0, steady 1 -> 100 * (0.25 + 0 + 0.2) = 45
            Assert.AreEqual(45.0, PlaybackHealthRules.ComputeScore(mixed, T0), 1e-6);

            var empty = new SourcePlaybackStats();
            Assert.AreEqual(50.0, PlaybackHealthRules.ComputeScore(empty, T0), 1e-6);
        }

        [TestMethod]
        public void Evaluate_ConfirmsBadWhenPlayableRateBelowHalfWithConfidence()
        {
            var stats = new SourcePlaybackStats();
            PlaybackHealthRules.RecordSuccess(stats, 1000, T0);
            PlaybackHealthRules.RecordFailure(stats, "startup_timeout", false, T0.AddMinutes(15));
            PlaybackHealthRules.RecordFailure(stats, "startup_timeout", false, T0.AddMinutes(16));
            PlaybackHealthRules.RecordFailure(stats, "startup_timeout", false, T0.AddMinutes(17));

            var verdict = PlaybackHealthRules.Evaluate(stats, T0.AddMinutes(18));
            Assert.AreEqual(PlaybackHealthVerdict.Cooldown, verdict, "cooldown takes precedence over score verdict");

            var spread = new SourcePlaybackStats();
            PlaybackHealthRules.RecordFailure(spread, "startup_timeout", false, T0);
            PlaybackHealthRules.RecordFailure(spread, "startup_timeout", false, T0.AddMinutes(15));
            PlaybackHealthRules.RecordFailure(spread, "startup_timeout", false, T0.AddMinutes(30));
            Assert.AreEqual(PlaybackHealthVerdict.ConfirmedBad, PlaybackHealthRules.Evaluate(spread, T0.AddMinutes(45)),
                "after the ten-minute cooldown expires the confirmed bad verdict takes over");
        }
    }

    [TestClass]
    public class PlaybackHealthMemoryTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);

        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-health-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        [TestMethod]
        public void Disabled_RecordsNothingAndLeavesUserDataUntouched()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var store = new UserDataStore(dir);

                PlaybackHealthMemory.RecordSuccess(store, "cctv1", "http://a/1.m3u8", 900, T0);
                PlaybackHealthMemory.RecordFailure(store, "cctv1", "http://a/1.m3u8", "startup_timeout", false, T0);

                Assert.IsNull(store.PeekPlaybackHealthMemory());
                Assert.AreEqual(PlaybackHealthVerdict.Unknown, PlaybackHealthMemory.Evaluate(store, "cctv1", "http://a/1.m3u8", T0));
                Assert.IsFalse(PlaybackHealthMemory.IsCoolingDown(store, "cctv1", "http://a/1.m3u8", T0));

                store.Save();
                var json = File.ReadAllText(Path.Combine(dir, "user_data.json"));
                Assert.IsFalse(json.Contains("PlaybackHealth", StringComparison.Ordinal));
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void Enabled_PersistsNamespacedEvidenceAndSurvivesReload()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                var store = new UserDataStore(dir);

                PlaybackHealthMemory.RecordSuccess(store, "cctv1", "http://a/1.m3u8", 900, T0);
                PlaybackHealthMemory.RecordSuccess(store, "cctv1", "http://a/1.m3u8", 950, T0.AddMinutes(15));
                PlaybackHealthMemory.RecordSuccess(store, "cctv1", "http://a/1.m3u8", 1000, T0.AddMinutes(16));

                Assert.AreEqual(PlaybackHealthVerdict.ConfirmedGood,
                    PlaybackHealthMemory.Evaluate(store, "cctv1", "http://a/1.m3u8", T0.AddMinutes(20)));
                Assert.IsTrue(PlaybackHealthMemory.Score(store, "cctv1", "http://a/1.m3u8", T0.AddMinutes(20)) > 95);

                using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "user_data.json"))))
                    Assert.IsTrue(doc.RootElement.TryGetProperty("PlaybackHealth", out _));

                var reloaded = new UserDataStore(dir);
                Assert.AreEqual(PlaybackHealthVerdict.ConfirmedGood,
                    PlaybackHealthMemory.Evaluate(reloaded, "cctv1", "http://a/1.m3u8", T0.AddMinutes(20)));
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void Enabled_FailuresEnterCooldownButUnknownSourcesDoNot()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                var store = new UserDataStore(dir);

                for (int i = 0; i < 3; i++)
                    PlaybackHealthMemory.RecordFailure(store, "cctv2", "http://b/2.m3u8", "startup_timeout", false, T0.AddSeconds(i));

                Assert.IsTrue(PlaybackHealthMemory.IsCoolingDown(store, "cctv2", "http://b/2.m3u8", T0.AddMinutes(1)));
                Assert.IsFalse(PlaybackHealthMemory.IsCoolingDown(store, "cctv2", "http://b/2.m3u8", T0.AddMinutes(15)));
                Assert.IsFalse(PlaybackHealthMemory.IsCoolingDown(store, "cctv3", "http://c/3.m3u8", T0.AddMinutes(1)));
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void ConcurrentRecordAndSave_LeavesValidJsonWithEvidence()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                var store = new UserDataStore(dir);

                var tasks = new System.Collections.Generic.List<System.Threading.Tasks.Task>();
                for (int t = 0; t < 4; t++)
                {
                    tasks.Add(System.Threading.Tasks.Task.Run(() =>
                    {
                        for (int i = 0; i < 25; i++)
                            PlaybackHealthMemory.RecordSuccess(store, "cctv9", "http://x/9.m3u8", 900, DateTime.UtcNow);
                    }));
                }
                tasks.Add(System.Threading.Tasks.Task.Run(() =>
                {
                    for (int i = 0; i < 25; i++) store.Save();
                }));
                System.Threading.Tasks.Task.WaitAll(tasks.ToArray());

                using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "user_data.json"))))
                    Assert.IsTrue(doc.RootElement.TryGetProperty("PlaybackHealth", out _));
                var reloaded = new UserDataStore(dir);
                Assert.IsNotNull(reloaded.PeekPlaybackHealthMemory());
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void ProbeEvidenceOverride_FollowsConfirmedVerdictsOnly()
        {
            var bad = SourceHealthService.ApplyPlaybackEvidence(true, 0, PlaybackHealthVerdict.Cooldown);
            Assert.IsFalse(bad.Reachable);
            Assert.AreEqual(1, bad.FailureCount);
            Assert.AreEqual("playback-cooldown", bad.Note);

            var confirmedBad = SourceHealthService.ApplyPlaybackEvidence(true, 0, PlaybackHealthVerdict.ConfirmedBad);
            Assert.IsFalse(confirmedBad.Reachable);
            Assert.AreEqual("playback-confirmed-bad", confirmedBad.Note);

            var goodOverridesHead = SourceHealthService.ApplyPlaybackEvidence(false, 1, PlaybackHealthVerdict.ConfirmedGood);
            Assert.IsTrue(goodOverridesHead.Reachable);
            Assert.AreEqual(0, goodOverridesHead.FailureCount);
            Assert.AreEqual("playback-confirmed-good", goodOverridesHead.Note);

            var goodHeadAgrees = SourceHealthService.ApplyPlaybackEvidence(true, 0, PlaybackHealthVerdict.ConfirmedGood);
            Assert.IsTrue(goodHeadAgrees.Reachable);
            Assert.AreEqual("", goodHeadAgrees.Note);

            var unknown = SourceHealthService.ApplyPlaybackEvidence(false, 1, PlaybackHealthVerdict.Unknown);
            Assert.IsFalse(unknown.Reachable);
            Assert.AreEqual(1, unknown.FailureCount);
            Assert.AreEqual("", unknown.Note);
        }

        [TestMethod]
        public void Settings_CopyAndRecommendIncludeHealthMemorySwitch()
        {
            var opt = new PlaybackOptimizationSettings();
            Assert.IsFalse(opt.EnableSourceHealthMemory);
            Assert.IsFalse(opt.AllEnabled);

            opt.ApplyRecommended(T0);
            Assert.IsTrue(opt.EnableSourceHealthMemory);
            Assert.IsTrue(opt.AllEnabled);

            var clone = new PlaybackOptimizationSettings();
            clone.CopyFrom(opt);
            Assert.IsTrue(clone.EnableSourceHealthMemory);

            opt.SetAll(false);
            Assert.IsFalse(opt.EnableSourceHealthMemory);
            Assert.IsFalse(opt.IsAnyEnabled);
        }
    }
}

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PlaybackHealthMemoryIntegrationTests
    {
        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-health-int-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        static Channel MakeChannel(string id, string url)
        {
            var source = new LibmpvIptvClient.Models.Source { Id = id + "-src", Name = "line", Url = url };
            var channel = new LibmpvIptvClient.Models.Channel
            {
                Id = id,
                TvgId = id,
                Name = "Channel " + id,
                Tag = source
            };
            channel.Sources.Add(source);
            return channel;
        }

        [TestMethod]
        public void StallTransition_RecordsSteadyFailureOnlyWhenSwitchEnabled()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var store = new UserDataStore(dir);
                var shell = new LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.MainShellViewModel();
                shell.InjectServices(new EpgService(), new FakePlayerEngine(), store);
                var channel = MakeChannel("stall1", "http://upstream.test/live.m3u8");
                shell.CurrentChannel = channel;
                shell.CurrentUrl = "http://upstream.test/live.m3u8";
                shell.PlaybackMode = LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.PlaybackMode.Live;

                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                shell.ObservePlaybackHealth(100, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
                Assert.IsNull(store.PeekPlaybackHealthMemory(), "healthy ticks record nothing");

                shell.ObservePlaybackHealth(100, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddSeconds(11));
                var data = store.PeekPlaybackHealthMemory();
                Assert.IsNotNull(data);
                var key = PlaybackHealthRules.ComposeKey(UserDataStore.ComputeChannelKey(channel), channel.Tag!.Url);
                Assert.IsTrue(data!.Sources.TryGetValue(key, out var stats));
                Assert.AreEqual(1.0, stats!.SteadyFailureWeight, 1e-9, "transition to unresponsive records one steady stall");
                Assert.AreEqual(0, stats.ConsecutiveFailures, "steady stalls never start the startup cooldown");

                shell.ObservePlaybackHealth(100, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddSeconds(11.5));
                Assert.AreEqual(1.0, store.PeekPlaybackHealthMemory()!.Sources[key].SteadyFailureWeight, 1e-9,
                    "staying unresponsive on later ticks must not add another steady stall");
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void StallTransition_NoRecordWhenSwitchOffOrArchiveMode()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var store = new UserDataStore(dir);
                var shell = new LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.MainShellViewModel();
                shell.InjectServices(new EpgService(), new FakePlayerEngine(), store);
                var channel = MakeChannel("stall2", "http://upstream.test/live2.m3u8");
                shell.CurrentChannel = channel;
                shell.CurrentUrl = "http://upstream.test/live2.m3u8";
                shell.PlaybackMode = LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.PlaybackMode.Live;

                shell.ObservePlaybackHealth(100, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
                shell.ObservePlaybackHealth(100, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddSeconds(11));
                Assert.IsNull(store.PeekPlaybackHealthMemory(), "switch off keeps user data untouched");

                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                shell.PlaybackMode = LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow.PlaybackMode.Replay;
                shell.ObservePlaybackHealth(100, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddSeconds(22));
                Assert.IsNull(store.PeekPlaybackHealthMemory(), "archive playback does not write live source memory");
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public async System.Threading.Tasks.Task ChannelProbe_HeadOkButCoolingDownSourceIsReportedUnreachable()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.EnableSourceHealthScan = true;
                AppSettings.Current.SourceHealthProbeTimeoutSec = 1;
                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                var store = new UserDataStore(dir);
                var server = new LoopbackHeadServer(200);
                try
                {
                    var channel = MakeChannel("probe-bad", server.Url);
                    var now = DateTime.UtcNow;
                    for (int i = 0; i < 3; i++)
                        PlaybackHealthMemory.RecordFailure(store, UserDataStore.ComputeChannelKey(channel),
                            channel.Tag!.Url, "startup_timeout", false, now.AddSeconds(-i * 5));

                    SourceHealthService.Instance.ProbeChannelSourcesAsync(channel, store);

                    var source = channel.Tag!;
                    var deadline = DateTime.UtcNow.AddSeconds(4);
                    while (!source.LastChecked.HasValue && DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(25);

                    Assert.IsTrue(source.LastChecked.HasValue, "channel probe must complete");
                    Assert.IsFalse(source.IsReachable, "active cooldown overrides a successful HEAD probe");
                    Assert.IsTrue(server.Requests >= 1, "the HEAD pre-filter still ran");
                }
                finally { await server.DisposeAsync(); }
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public async System.Threading.Tasks.Task ChannelProbe_HeadFailureOverriddenByConfirmedGoodPlayback()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.EnableSourceHealthScan = true;
                AppSettings.Current.SourceHealthProbeTimeoutSec = 1;
                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                var store = new UserDataStore(dir);
                var server = new LoopbackHeadServer(404);
                try
                {
                    var channel = MakeChannel("probe-good", server.Url);
                    var now = DateTime.UtcNow;
                    PlaybackHealthMemory.RecordSuccess(store, UserDataStore.ComputeChannelKey(channel),
                        channel.Tag!.Url, 900, now.AddMinutes(-40));
                    PlaybackHealthMemory.RecordSuccess(store, UserDataStore.ComputeChannelKey(channel),
                        channel.Tag!.Url, 950, now.AddMinutes(-20));
                    PlaybackHealthMemory.RecordSuccess(store, UserDataStore.ComputeChannelKey(channel),
                        channel.Tag!.Url, 920, now.AddMinutes(-1));

                    SourceHealthService.Instance.ProbeChannelSourcesAsync(channel, store);

                    var source = channel.Tag!;
                    var deadline = DateTime.UtcNow.AddSeconds(4);
                    while (!source.LastChecked.HasValue && DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(25);

                    Assert.IsTrue(source.LastChecked.HasValue, "channel probe must complete");
                    Assert.IsTrue(source.IsReachable, "confirmed good playback overrides a failed HEAD pre-filter");
                    Assert.AreEqual(0, source.FailureCount);
                }
                finally { await server.DisposeAsync(); }
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public async System.Threading.Tasks.Task ChannelProbe_EvidenceKeyMatchesChannelsWithoutTvgId()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.EnableSourceHealthScan = true;
                AppSettings.Current.SourceHealthProbeTimeoutSec = 1;
                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                var store = new UserDataStore(dir);
                var server = new LoopbackHeadServer(200);
                try
                {
                    // No tvg-id: Channel.Id is a generated hash while memory keys use name + first URL.
                    var source = new Source { Id = "no-tvg-src", Name = "line", Url = server.Url };
                    var channel = new Channel { Id = "generated-hash-id", TvgId = "", Name = "No Tvg Id", Tag = source };
                    channel.Sources.Add(source);
                    var key = UserDataStore.ComputeChannelKey(channel);
                    var now = DateTime.UtcNow;
                    for (int i = 0; i < 3; i++)
                        PlaybackHealthMemory.RecordFailure(store, key, source.Url, "startup_timeout", false, now.AddSeconds(-i * 5));

                    SourceHealthService.Instance.ProbeChannelSourcesAsync(channel, store);

                    var deadline = DateTime.UtcNow.AddSeconds(4);
                    while (!source.LastChecked.HasValue && DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(25);

                    Assert.IsTrue(source.LastChecked.HasValue, "channel probe must complete");
                    Assert.IsFalse(source.IsReachable,
                        "playback evidence must match the channel key even when tvg-id is missing");
                }
                finally { await server.DisposeAsync(); }
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public async System.Threading.Tasks.Task ManualRecheck_AlsoHonorsPlaybackEvidence()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableSourceHealthMemory = true;
                var store = new UserDataStore(dir);
                var server = new LoopbackHeadServer(200);
                try
                {
                    var channel = MakeChannel("manual-probe", server.Url);
                    var now = DateTime.UtcNow;
                    for (int i = 0; i < 3; i++)
                        PlaybackHealthMemory.RecordFailure(store, UserDataStore.ComputeChannelKey(channel),
                            channel.Tag!.Url, "startup_timeout", false, now.AddSeconds(-i * 5));

                    SourceHealthService.Instance.StartImmediateRecheck(channel, store);

                    var source = channel.Tag!;
                    var deadline = DateTime.UtcNow.AddSeconds(4);
                    while (!source.LastChecked.HasValue && DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(25);

                    Assert.IsTrue(source.LastChecked.HasValue, "manual re-check must complete");
                    Assert.IsFalse(source.IsReachable, "manual re-check honors the active playback cooldown");
                }
                finally { await server.DisposeAsync(); }
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        sealed class LoopbackHeadServer : IAsyncDisposable
        {
            readonly System.Net.Sockets.TcpListener _listener;
            readonly System.Threading.CancellationTokenSource _cts = new();
            readonly System.Threading.Tasks.Task _loop;
            readonly int _status;
            int _requests;

            public string Url { get; }
            public int Requests => System.Threading.Volatile.Read(ref _requests);

            public LoopbackHeadServer(int status)
            {
                _status = status;
                _listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                _listener.Start();
                var port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
                Url = $"http://127.0.0.1:{port}/live.m3u8";
                _loop = System.Threading.Tasks.Task.Run(AcceptLoopAsync);
            }

            async System.Threading.Tasks.Task AcceptLoopAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    System.Net.Sockets.TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                    catch { return; }
                    _ = System.Threading.Tasks.Task.Run(() => HandleAsync(client));
                }
            }

            async System.Threading.Tasks.Task HandleAsync(System.Net.Sockets.TcpClient client)
            {
                try
                {
                    using var _ = client;
                    var stream = client.GetStream();
                    var buffer = new byte[512];
                    var received = 0;
                    while (received < buffer.Length)
                    {
                        var read = await stream.ReadAsync(buffer.AsMemory(received, buffer.Length - received), _cts.Token);
                        if (read == 0) return;
                        received += read;
                        var text = System.Text.Encoding.ASCII.GetString(buffer, 0, received);
                        if (text.Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                    }
                    System.Threading.Interlocked.Increment(ref _requests);
                    var reason = _status == 200 ? "OK" : "Not Found";
                    var response = System.Text.Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {_status} {reason}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(response, _cts.Token);
                }
                catch { }
            }

            public async System.Threading.Tasks.ValueTask DisposeAsync()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch { }
                try { await _loop; } catch { }
                _cts.Dispose();
            }
        }
    }
}
