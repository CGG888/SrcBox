using System;
using System.IO;
using System.Text.Json;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PlaybackProbeRulesTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);

        [TestMethod]
        public void StableTier_RequiresSilentStartEvidenceOutcomesSessionsAndRatio()
        {
            var stats = new SourceProbeMemoryStats();
            PlaybackProbeRules.RecordSilentStart(stats, T0);
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(1));
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddSeconds(10));
            Assert.IsFalse(PlaybackProbeRules.ShouldRecommendStable(stats, T0.AddSeconds(20)),
                "three outcomes in one session are not enough");

            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(20));
            Assert.AreEqual(2, stats.Sessions);
            Assert.IsTrue(PlaybackProbeRules.ShouldRecommendStable(stats, T0.AddMinutes(20)));
        }

        [TestMethod]
        public void StableTier_NeedsAnActualSilentStart()
        {
            var stats = new SourceProbeMemoryStats();
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0);
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(15));
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(30));
            Assert.IsFalse(PlaybackProbeRules.ShouldRecommendStable(stats, T0.AddMinutes(40)),
                "a source that never needed recovery must keep the fast tier");
        }

        [TestMethod]
        public void StableTier_RejectsUnstableSuccessRatio()
        {
            var stats = new SourceProbeMemoryStats();
            PlaybackProbeRules.RecordSilentStart(stats, T0);
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(1));
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(15));
            PlaybackProbeRules.RecordStableOutcome(stats, false, T0.AddMinutes(16));
            PlaybackProbeRules.RecordStableOutcome(stats, false, T0.AddMinutes(17));
            // 2 success / 2 failures = 0.5 < 0.6
            Assert.IsFalse(PlaybackProbeRules.ShouldRecommendStable(stats, T0.AddMinutes(18)));
        }

        [TestMethod]
        public void StableTier_EvidenceDecaysAfterHalfLife()
        {
            var stats = new SourceProbeMemoryStats();
            PlaybackProbeRules.RecordSilentStart(stats, T0);
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(1));
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(15));
            PlaybackProbeRules.RecordStableOutcome(stats, true, T0.AddMinutes(30));
            Assert.IsTrue(PlaybackProbeRules.ShouldRecommendStable(stats, T0.AddMinutes(31)));
            Assert.IsFalse(PlaybackProbeRules.ShouldRecommendStable(stats, T0.AddMinutes(31).AddDays(14)));
        }

        [TestMethod]
        public void Tracker_ExposesStableReloadInFlightOnlyBetweenIssueAndResolution()
        {
            var tracker = new ProbeRecoveryTracker();
            const string url = "http://probe.test/live";
            Assert.IsFalse(tracker.HasIssuedStableRecovery(url));

            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(url, true, false, T0));
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(url, true, false, T0.AddSeconds(0.5)));
            Assert.AreEqual(ProbeRecoveryAction.Stable, tracker.Observe(url, true, false, T0.AddSeconds(0.8)));
            Assert.IsTrue(tracker.HasIssuedStableRecovery(url));

            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(url, true, true, T0.AddSeconds(1.5)));
            Assert.IsFalse(tracker.HasIssuedStableRecovery(url), "resolved once audio appeared");
        }
    }

    [TestClass]
    public class PlaybackProbeMemoryTests
    {
        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-probe-mem-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        static Channel MakeChannel(string id, string url)
        {
            var source = new Source { Id = id + "-src", Name = "line", Url = url };
            var channel = new Channel { Id = id, TvgId = id, Name = "Channel " + id, Tag = source };
            channel.Sources.Add(source);
            return channel;
        }

        static DateTime SameDayBase() => DateTime.UtcNow.Date.AddHours(23);

        static void SeedRecommendation(UserDataStore store, Channel channel, DateTime baseUtc, int successes = 3)
        {
            var key = UserDataStore.ComputeChannelKey(channel);
            var url = channel.Tag!.Url;
            PlaybackProbeMemory.RecordSilentStart(store, key, url, baseUtc.AddMinutes(-40));
            PlaybackProbeMemory.RecordStableOutcome(store, key, url, true, baseUtc.AddMinutes(-39));
            for (int i = 0; i < successes - 1; i++)
                PlaybackProbeMemory.RecordStableOutcome(store, key, url, true, baseUtc.AddMinutes(-20 + i));
        }

        static (MainShellViewModel Shell, FakePlayerEngine Engine) MakeShell(UserDataStore store)
        {
            var engine = new FakePlayerEngine();
            var shell = new MainShellViewModel();
            shell.InjectServices(new EpgService(), engine, store);
            return (shell, engine);
        }

        [TestMethod]
        public void Disabled_RecordsNothingAndKeepsUserDataClean()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var store = new UserDataStore(dir);
                var channel = MakeChannel("pm-off", "http://a/1.m3u8");

                PlaybackProbeMemory.RecordSilentStart(store, "pm-off", channel.Tag!.Url, DateTime.UtcNow);
                PlaybackProbeMemory.RecordStableOutcome(store, "pm-off", channel.Tag!.Url, true, DateTime.UtcNow);
                Assert.IsNull(store.PeekPlaybackProbeMemory());
                Assert.IsFalse(PlaybackProbeMemory.ShouldStartWithStableProbe(store, "pm-off", channel.Tag!.Url, DateTime.UtcNow));
                store.Save();
                var json = File.ReadAllText(Path.Combine(dir, "user_data.json"));
                Assert.IsFalse(json.Contains("PlaybackProbeMemory", StringComparison.Ordinal));
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void Enabled_PersistsProbeMemoryAndSurvivesReload()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableProbeRecovery = true;
                var store = new UserDataStore(dir);
                var channel = MakeChannel("pm-on", "http://a/2.m3u8");
                var baseUtc = SameDayBase();
                SeedRecommendation(store, channel, baseUtc);

                Assert.IsTrue(PlaybackProbeMemory.ShouldStartWithStableProbe(
                    store, UserDataStore.ComputeChannelKey(channel), channel.Tag!.Url, DateTime.UtcNow));
                using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "user_data.json"))))
                    Assert.IsTrue(doc.RootElement.TryGetProperty("PlaybackProbeMemory", out _));

                var reloaded = new UserDataStore(dir);
                Assert.IsTrue(PlaybackProbeMemory.ShouldStartWithStableProbe(
                    reloaded, UserDataStore.ComputeChannelKey(channel), channel.Tag!.Url, DateTime.UtcNow));
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void LiveLoad_UsesRememberedStableTierBeforeTheFirstLoad()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableProbeRecovery = true;
                var store = new UserDataStore(dir);
                var channel = MakeChannel("pm-load", "http://a/3.m3u8");
                SeedRecommendation(store, channel, SameDayBase());
                var (shell, engine) = MakeShell(store);

                shell.ChannelPlaybackActions.PlayChannel(channel);

                CollectionAssert.Contains(engine.Played, channel.Tag!.Url);
                Assert.AreEqual(1, engine.ProbeOverrideSetCount);
                Assert.AreEqual((ProbeRecoveryBudgets.StableProbeSize, ProbeRecoveryBudgets.StableAnalyzeDuration),
                    engine.LastProbeOverride);
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void ExplicitProbeRetry_IsNotReplacedByRememberedStableTier()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableProbeRecovery = true;
                var store = new UserDataStore(dir);
                var channel = MakeChannel("pm-explicit", "http://a/6.m3u8");
                SeedRecommendation(store, channel, SameDayBase());
                var (shell, engine) = MakeShell(store);
                shell.CurrentChannel = channel;
                shell.CurrentUrl = channel.Tag!.Url;
                shell.PlaybackMode = PlaybackMode.Live;

                var ok = shell.ChannelPlaybackActions.RetryPlaybackWithProbe(
                    ProbeRecoveryBudgets.SafeProbeSize, ProbeRecoveryBudgets.SafeAnalyzeDuration);

                Assert.IsTrue(ok);
                Assert.AreEqual(1, engine.ProbeOverrideSetCount, "remembered memory must not add a second override");
                Assert.AreEqual((ProbeRecoveryBudgets.SafeProbeSize, ProbeRecoveryBudgets.SafeAnalyzeDuration),
                    engine.LastProbeOverride);
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void LoadPhase_SeamlessOverlayMapsProbeRetryToProbing()
        {
            Assert.AreEqual(PlaybackPhase.Playing, MpvInterop.ResolveLoadPhase(false, false));
            Assert.AreEqual(PlaybackPhase.Playing, MpvInterop.ResolveLoadPhase(false, true));
            Assert.AreEqual(PlaybackPhase.Playing, MpvInterop.ResolveLoadPhase(false, false, true));
            Assert.AreEqual(PlaybackPhase.Opening, MpvInterop.ResolveLoadPhase(true, false));
            Assert.AreEqual(PlaybackPhase.Probing, MpvInterop.ResolveLoadPhase(true, true));
            Assert.AreEqual(PlaybackPhase.Probing, MpvInterop.ResolveLoadPhase(true, true, true));
            Assert.AreEqual(PlaybackPhase.Recovering, MpvInterop.ResolveLoadPhase(true, false, true));
        }

        [TestMethod]
        public void ArchiveRetry_MarksRecoveringPhaseOnlyWhenOverlayIsOn()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableCachePhaseOverlay = true;
                var store = new UserDataStore(dir);
                var channel = MakeChannel("pm-archive", "http://h/live.m3u8");
                channel.CatchupSource = "http://h/live.m3u8?playseek=${(b)yyyyMMddHHmmss}-${(e)yyyyMMddHHmmss}";
                var (shell, engine) = MakeShell(store);
                shell.CurrentChannel = channel;
                shell.PlaybackMode = PlaybackMode.Replay;
                shell.CurrentUrl = "http://h/live.m3u8?playseek=20261226010000-20261226013000";

                Assert.IsTrue(shell.ChannelPlaybackActions.RetryArchivePlayback());
                Assert.AreEqual(PlaybackPhase.Recovering, engine.Phase);
                Assert.AreEqual(1, engine.Played.Count);

                AppSettings.Current.Optimizations.EnableCachePhaseOverlay = false;
                var phaseChangesBefore = engine.PhaseHistory.Count;
                Assert.IsTrue(shell.ChannelPlaybackActions.RetryArchivePlayback());
                Assert.AreEqual(phaseChangesBefore, engine.PhaseHistory.Count,
                    "overlay off keeps the legacy retry path without phase writes");
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void FccNeighborList_SkipsUrlsCoolingDownInSharedWarmTable()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableCachePhaseOverlay = true;
                AppSettings.Current.Optimizations.EnableWarmPoolTable = true;
                AppSettings.Current.FccPrefetchCount = 2;
                var store = new UserDataStore(dir);
                var first = MakeChannel("fcc-first", "rtp://224.0.2.1:5000");
                var second = MakeChannel("fcc-second", "rtp://224.0.2.2:5000");
                var (shell, engine) = MakeShell(store);
                shell.Channels = new System.Collections.Generic.List<Channel> { first, second };

                var failedUrl = second.Tag!.Url;
                WarmPoolService.RecordUsed("url:" + failedUrl, "url", failedUrl, "connection", DateTime.UtcNow);
                WarmPoolService.RecordResult(failedUrl, false, DateTime.UtcNow);

                shell.ChannelPlaybackActions.PlayChannel(first);

                Assert.AreEqual(1, engine.PrefetchLoads.Count);
                Assert.IsFalse(engine.PrefetchNeighbors[0].Contains(failedUrl),
                    "a neighbor cooling down after a failed warm-up must not be prefetched");
            }
            finally
            {
                WarmPoolService.Clear();
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void ProbeRetryOnMulticast_DoesNotStartNewFccPrefetch()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableProbeRecovery = true;
                AppSettings.Current.Optimizations.EnableCachePhaseOverlay = true;
                AppSettings.Current.FccPrefetchCount = 2;
                var store = new UserDataStore(dir);
                var channel = MakeChannel("pm-fcc", "rtp://224.0.1.9:5000");
                var (shell, engine) = MakeShell(store);

                shell.ChannelPlaybackActions.PlayChannel(channel);
                Assert.AreEqual(1, engine.PrefetchLoads.Count, "normal live load keeps FCC prefetch");

                shell.PlaybackMode = PlaybackMode.Live;
                shell.CurrentUrl = channel.Tag!.Url;
                var ok = shell.ChannelPlaybackActions.RetryPlaybackWithProbe(
                    ProbeRecoveryBudgets.StableProbeSize, ProbeRecoveryBudgets.StableAnalyzeDuration);

                Assert.IsTrue(ok);
                Assert.AreEqual(1, engine.PrefetchLoads.Count, "probe recovery reload must not queue new prefetch");
                Assert.AreEqual(1, engine.ProbeOverrideSetCount);
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void LiveLoad_KeepsFastTierWithoutConfidentMemoryOrWhenSwitchIsOff()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableProbeRecovery = true;
                var store = new UserDataStore(dir);
                var weak = MakeChannel("pm-weak", "http://a/4.m3u8");
                var baseUtc = SameDayBase();
                // One silent start and one success in one session: not enough confidence.
                PlaybackProbeMemory.RecordSilentStart(store, "pm-weak", weak.Tag!.Url, baseUtc.AddMinutes(-20));
                PlaybackProbeMemory.RecordStableOutcome(store, "pm-weak", weak.Tag!.Url, true, baseUtc.AddMinutes(-19));
                var (shellWeak, engineWeak) = MakeShell(store);
                shellWeak.ChannelPlaybackActions.PlayChannel(weak);
                CollectionAssert.Contains(engineWeak.Played, weak.Tag!.Url);
                Assert.IsNull(engineWeak.LastProbeOverride, "weak evidence keeps the fast tier");

                var strong = MakeChannel("pm-strong-off", "http://a/5.m3u8");
                SeedRecommendation(store, strong, baseUtc);
                AppSettings.Current.Optimizations.EnableProbeRecovery = false;
                var (shellOff, engineOff) = MakeShell(store);
                shellOff.ChannelPlaybackActions.PlayChannel(strong);
                CollectionAssert.Contains(engineOff.Played, strong.Tag!.Url);
                Assert.IsNull(engineOff.LastProbeOverride, "switch off keeps existing startup behaviour");
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }
    }
}
