using System;
using System.IO;
using System.Text.Json;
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
            Assert.IsTrue(PlaybackHealthRules.ActiveCooldown(stats, T0.AddMinutes(50)).Value > TimeSpan.FromMinutes(30));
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
