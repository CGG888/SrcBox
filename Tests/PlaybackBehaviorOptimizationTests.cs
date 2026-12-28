using System;
using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PlaybackCachePhaseOverlayTests
    {
        static PlaybackSettings Defaults() => new PlaybackSettings();

        static Dictionary<string, string> Props(PlaybackCacheProfile profile)
            => profile.ToMpvProperties().ToDictionary(kv => kv.Key, kv => kv.Value);

        [TestMethod]
        public void OverlayOff_AllPhasesKeepTheLegacyFiveProfilesExactly()
        {
            foreach (var mode in new[] { PlaybackBufferMode.Live, PlaybackBufferMode.Replay, PlaybackBufferMode.Timeshift, PlaybackBufferMode.Vod })
            {
                var baseline = Props(PlaybackCacheProfiles.For(mode, Defaults(), false, PlaybackPhase.Playing));
                foreach (var phase in new[] { PlaybackPhase.Opening, PlaybackPhase.Probing, PlaybackPhase.Recovering })
                {
                    var actual = Props(PlaybackCacheProfiles.For(mode, Defaults(), false, phase));
                    CollectionAssert.AreEquivalent(baseline.ToList(), actual.ToList(), $"{mode}/{phase} must equal the legacy profile");
                }
            }
        }

        [TestMethod]
        public void OverlayOn_PlayingAndRecordingNeverUseTheOverlay()
        {
            var settings = Defaults();
            settings.Optimizations.EnableCachePhaseOverlay = true;

            foreach (var mode in new[] { PlaybackBufferMode.Live, PlaybackBufferMode.Replay, PlaybackBufferMode.Timeshift, PlaybackBufferMode.Vod })
            {
                var legacy = Props(PlaybackCacheProfiles.For(mode, Defaults(), false, PlaybackPhase.Playing));
                var playing = Props(PlaybackCacheProfiles.For(mode, settings, false, PlaybackPhase.Playing));
                CollectionAssert.AreEquivalent(legacy.ToList(), playing.ToList(), $"{mode} stable phase must remain unchanged");

                var recording = Props(PlaybackCacheProfiles.For(mode, settings, true, PlaybackPhase.Opening));
                var recordingLegacy = Props(PlaybackCacheProfiles.For(mode, Defaults(), true, PlaybackPhase.Opening));
                CollectionAssert.AreEquivalent(recordingLegacy.ToList(), recording.ToList(), "recording never gets the startup overlay");
            }
        }

        [TestMethod]
        public void OverlayOn_StartupPhasesTightenCacheAndReadaheadButKeepBudgets()
        {
            var settings = Defaults();
            settings.Optimizations.EnableCachePhaseOverlay = true;

            foreach (var mode in new[] { PlaybackBufferMode.Live, PlaybackBufferMode.Replay, PlaybackBufferMode.Timeshift, PlaybackBufferMode.Vod })
            {
                foreach (var phase in new[] { PlaybackPhase.Opening, PlaybackPhase.Probing, PlaybackPhase.Recovering })
                {
                    var baseline = PlaybackCacheProfiles.For(mode, Defaults(), false, PlaybackPhase.Playing);
                    var overlay = PlaybackCacheProfiles.For(mode, settings, false, phase);
                    var props = Props(overlay);

                    Assert.IsTrue(overlay.Enabled);
                    Assert.IsTrue(overlay.CacheSecs <= 2, $"{mode}/{phase} cache-secs must be <= 2");
                    Assert.AreEqual("yes", props["cache"]);
                    Assert.AreEqual("2", props["cache-secs"]);
                    Assert.AreEqual("1", props["demuxer-readahead-secs"]);
                    Assert.AreEqual("no", props["cache-pause"]);
                    Assert.AreEqual("no", props["cache-pause-initial"], "startup overlay must not wait for cache");
                    Assert.AreEqual(baseline.DemuxerMaxBytes, overlay.DemuxerMaxBytes);
                    Assert.AreEqual(baseline.DemuxerMaxBackBytes, overlay.DemuxerMaxBackBytes);
                    Assert.AreEqual(baseline.NetworkTimeoutSec, overlay.NetworkTimeoutSec);
                }
            }
        }

        [TestMethod]
        public void OverlayOn_SmallUserCacheIsNotRaisedAboveTwoSeconds()
        {
            var settings = Defaults();
            settings.CacheSecs = 1;
            settings.Optimizations.EnableCachePhaseOverlay = true;

            var overlay = PlaybackCacheProfiles.For(PlaybackBufferMode.Live, settings, false, PlaybackPhase.Opening);

            Assert.AreEqual(1, overlay.CacheSecs);
            Assert.AreEqual("1", Props(overlay)["cache-secs"]);
        }
    }

    [TestClass]
    public class ProbeRecoveryTrackerTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 26, 3, 0, 0, DateTimeKind.Utc);
        const string Url = "http://probe.test/live";

        [TestMethod]
        public void MissingAudio_GetsOneStableThenOneSafeReloadThenStops()
        {
            var tracker = new ProbeRecoveryTracker();

            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0));
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0.AddSeconds(0.5)));
            Assert.AreEqual(ProbeRecoveryAction.Stable, tracker.Observe(Url, true, false, T0.AddSeconds(0.8)));
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0.AddSeconds(1.2)),
                "the second reload must wait for the retry interval");
            Assert.AreEqual(ProbeRecoveryAction.Safe, tracker.Observe(Url, true, false, T0.AddSeconds(2.3)));
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0.AddSeconds(3.8)));
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0.AddSeconds(30)),
                "never loop reloads on the same URL");
        }

        [TestMethod]
        public void AudioPresent_UnknownStateOrNoVideo_NeverTriggerAReload()
        {
            var tracker = new ProbeRecoveryTracker();

            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, true, T0));
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0.AddSeconds(5)));

            var unknown = new ProbeRecoveryTracker();
            Assert.AreEqual(ProbeRecoveryAction.None, unknown.Observe(Url, true, null, T0));
            Assert.AreEqual(ProbeRecoveryAction.None, unknown.Observe(Url, true, null, T0.AddSeconds(5)));

            var noVideo = new ProbeRecoveryTracker();
            Assert.AreEqual(ProbeRecoveryAction.None, noVideo.Observe(Url, false, false, T0));
            Assert.AreEqual(ProbeRecoveryAction.None, noVideo.Observe(Url, false, false, T0.AddSeconds(5)));
        }

        [TestMethod]
        public void AudioAppearingBeforeGraceCancelsTheRecovery()
        {
            var tracker = new ProbeRecoveryTracker();

            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0));
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, true, T0.AddSeconds(0.2)));
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0.AddSeconds(2)));
        }

        [TestMethod]
        public void UrlChangeOrMarkDone_EndsTheSequence()
        {
            var tracker = new ProbeRecoveryTracker();
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0));
            Assert.AreEqual(ProbeRecoveryAction.Stable, tracker.Observe(Url, true, false, T0.AddSeconds(0.8)));

            tracker.MarkDone();
            Assert.AreEqual(ProbeRecoveryAction.None, tracker.Observe(Url, true, false, T0.AddSeconds(5)));

            var other = new ProbeRecoveryTracker();
            Assert.AreEqual(ProbeRecoveryAction.None, other.Observe(Url, true, false, T0));
            Assert.AreEqual(ProbeRecoveryAction.Stable, other.Observe(Url, true, false, T0.AddSeconds(0.8)));
            Assert.AreEqual(ProbeRecoveryAction.None, other.Observe("http://probe.test/next", true, false, T0.AddSeconds(0.9)));
            Assert.AreEqual(ProbeRecoveryAction.Stable, other.Observe("http://probe.test/next", true, false, T0.AddSeconds(1.7)));
        }

        [TestMethod]
        public void TrackInspection_DistinguishesAudioMissingFromUnknown()
        {
            var engine = new FakePlayerEngine();
            engine.Properties["track-list/count"] = 2L;
            engine.Properties["track-list/0/type"] = "video";
            engine.Properties["track-list/1/type"] = "audio";
            Assert.IsTrue(PlaybackTrackInspection.HasAudioTrack(engine));

            engine.Properties["track-list/count"] = 1L;
            Assert.IsFalse(PlaybackTrackInspection.HasAudioTrack(engine));

            engine.Properties["track-list/count"] = 0L;
            Assert.IsNull(PlaybackTrackInspection.HasAudioTrack(engine));

            engine.Properties.Remove("track-list/count");
            Assert.IsNull(PlaybackTrackInspection.HasAudioTrack(engine));
        }
    }

    [TestClass]
    public class ArchiveRequestGuardTests
    {
        static readonly DateTime Now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Local);

        [TestMethod]
        public void AllowAndReject_BoundariesFollowConfiguredWindowAndFutureGuard()
        {
            Assert.AreEqual(ArchiveGuardVerdict.Allowed, ArchiveRequestGuard.Validate(Now.AddMinutes(-30), Now, 6));
            Assert.AreEqual(ArchiveGuardVerdict.Allowed, ArchiveRequestGuard.Validate(Now.AddSeconds(1), Now, 6));
            Assert.AreEqual(ArchiveGuardVerdict.Future, ArchiveRequestGuard.Validate(Now.AddSeconds(3), Now, 6));
            Assert.AreEqual(ArchiveGuardVerdict.OutsideWindow, ArchiveRequestGuard.Validate(Now.AddHours(-6).AddSeconds(-1), Now, 6));
            Assert.AreEqual(ArchiveGuardVerdict.Allowed, ArchiveRequestGuard.Validate(Now.AddHours(-6), Now, 6));
        }

        [TestMethod]
        public void WindowClampsToArchiveLimits()
        {
            Assert.AreEqual(ArchiveGuardVerdict.Allowed, ArchiveRequestGuard.Validate(Now.AddHours(-1), Now, 0));
            Assert.AreEqual(ArchiveGuardVerdict.OutsideWindow, ArchiveRequestGuard.Validate(Now.AddHours(-169), Now, 9999));
            Assert.AreEqual(ArchiveGuardVerdict.Allowed, ArchiveRequestGuard.Validate(Now.AddHours(-168), Now, 9999));
        }
    }

    [TestClass]
    public class WarmPoolServiceTests
    {
        [TestCleanup]
        public void Cleanup() => WarmPoolService.Clear();

        [TestMethod]
        public void Cooldown_AdmitsOnceThenSkipsUntilExpiry()
        {
            WarmPoolService.Clear();
            var t0 = new DateTime(2026, 12, 26, 4, 0, 0, DateTimeKind.Utc);
            var cooldown = TimeSpan.FromSeconds(60);

            Assert.IsTrue(WarmPoolService.TryBegin("URL:A", "url", "http://a.test/live", "connection", cooldown, t0));
            Assert.IsFalse(WarmPoolService.TryBegin("url:a", "url", "http://a.test/live", "connection", cooldown, t0.AddSeconds(10)),
                "keys are case-insensitive and the entry is in cooldown");
            Assert.IsTrue(WarmPoolService.TryBegin("url:a", "url", "http://a.test/live", "connection", cooldown, t0.AddSeconds(60)));

            var entry = WarmPoolService.Snapshot().Single();
            Assert.AreEqual(2, entry.Attempts);
            Assert.AreEqual(1, entry.Skipped);
            Assert.AreEqual(100, entry.Health);
        }

        [TestMethod]
        public void FirstFrameAndFailure_UpdateTheSharedEntry()
        {
            WarmPoolService.Clear();
            var t0 = new DateTime(2026, 12, 26, 4, 0, 0, DateTimeKind.Utc);
            WarmPoolService.TryBegin("url:a", "url", "http://a.test/live", "connection", TimeSpan.FromSeconds(60), t0);

            WarmPoolService.RecordFirstFrame("http://a.test/live", 1234.5, t0.AddSeconds(2));

            var entry = WarmPoolService.Snapshot().Single();
            Assert.AreEqual(1234.5, entry.LastFirstFrameMs);
            Assert.AreEqual(t0.AddSeconds(2), entry.LastUsedUtc);

            WarmPoolService.RecordResult("url:a", false, t0.AddSeconds(3));
            Assert.AreEqual(75, WarmPoolService.Snapshot().Single().Health);
            WarmPoolService.RecordResult("http://a.test/live", true, t0.AddSeconds(4));
            Assert.AreEqual(100, WarmPoolService.Snapshot().Single().Health);
        }

        [TestMethod]
        public void Failure_StartsSharedCooldownForDnsAndUrlEntries()
        {
            WarmPoolService.Clear();
            var t0 = new DateTime(2026, 12, 26, 4, 0, 0, DateTimeKind.Utc);
            WarmPoolService.RecordUsed("dns:example.test", "dns", "example.test", "dns", t0);

            Assert.IsFalse(WarmPoolService.IsCoolingDown("dns:example.test", t0), "first record is not yet cooling down");
            WarmPoolService.RecordResult("dns:example.test", false, t0.AddSeconds(1));
            Assert.IsTrue(WarmPoolService.IsCoolingDown("dns:EXAMPLE.test", t0.AddSeconds(10)));
            Assert.IsFalse(WarmPoolService.IsCoolingDown("dns:example.test", t0.AddSeconds(61)), "cooldown lasts 60 seconds");

            WarmPoolService.RecordResult("dns:example.test", true, t0.AddSeconds(62));
            Assert.AreEqual(100, WarmPoolService.Snapshot().Single().Health);
        }

        [TestMethod]
        public void RecordUsed_AddsDnsAndFccCandidatesWithoutGatingThem()
        {
            WarmPoolService.Clear();
            var t0 = new DateTime(2026, 12, 26, 4, 0, 0, DateTimeKind.Utc);
            WarmPoolService.RecordUsed("dns:example.test", "dns", "example.test", "dns", t0);
            WarmPoolService.RecordUsed("fcc:http://n.test", "fcc", "http://n.test", "fcc-neighbor", t0.AddSeconds(1));

            var all = WarmPoolService.Snapshot();
            Assert.AreEqual(2, all.Count);
            Assert.AreEqual("fcc", all[0].Kind);
            Assert.AreEqual("dns", all[1].Kind);
        }

        [TestMethod]
        public void Table_IsBounded()
        {
            WarmPoolService.Clear();
            var t0 = new DateTime(2026, 12, 26, 4, 0, 0, DateTimeKind.Utc);
            for (var i = 0; i < 700; i++)
                WarmPoolService.TryBegin("k" + i, "url", "http://h" + i + ".test", "test", TimeSpan.FromSeconds(1), t0.AddSeconds(i));

            Assert.IsTrue(WarmPoolService.Snapshot().Count <= WarmPoolService.MaxEntries);
        }
    }
}
