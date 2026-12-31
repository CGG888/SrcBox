using System;
using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Application.Player;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class MultiScreenPlaybackMonitorTests
    {
        private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static MultiScreenPlaybackSample Playing(double pos)
            => new(pos, IdleActive: false, EofReached: false, PausedForCache: false, Paused: false);

        private static MultiScreenPlaybackSample Idle()
            => new(null, IdleActive: true, EofReached: false, PausedForCache: false, Paused: false);

        private static MultiScreenPlaybackMonitor StartedAt(DateTime at)
        {
            var monitor = new MultiScreenPlaybackMonitor();
            monitor.OnLoadStarted(at);
            return monitor;
        }

        [TestMethod]
        public void AdvancingPlayback_StaysHealthyAndBecomesStable()
        {
            var m = StartedAt(T0);

            for (int i = 1; i <= 6; i++)
            {
                Assert.AreEqual(
                    MultiScreenPlaybackCondition.Healthy,
                    m.Observe(T0.AddSeconds(i * 5), Playing(i * 5)),
                    $"tick {i}");
            }

            Assert.IsFalse(m.IsStable(T0.AddSeconds(19.9)));
            Assert.IsTrue(m.IsStable(T0.AddSeconds(20)));
            Assert.IsTrue(m.IsStable(T0.AddSeconds(25)));
        }

        [TestMethod]
        public void IdleCoreDuringStartupGrace_IsNotTreatedAsEnded()
        {
            var m = StartedAt(T0);

            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(2), Idle()));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(3.9), Idle()));
            Assert.AreEqual(MultiScreenPlaybackCondition.Ended, m.Observe(T0.AddSeconds(4), Idle()));
        }

        [TestMethod]
        public void EofReached_RequestsReload()
        {
            var m = StartedAt(T0);
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(5), Playing(5)));

            var ended = new MultiScreenPlaybackSample(5, IdleActive: false, EofReached: true, PausedForCache: false, Paused: false);
            Assert.AreEqual(MultiScreenPlaybackCondition.Ended, m.Observe(T0.AddSeconds(10), ended));
            Assert.AreEqual(MultiScreenPlaybackCondition.Ended, m.Observe(T0.AddSeconds(15), ended));
        }

        [TestMethod]
        public void UserPausedTile_IsNeverReloadedAndResumesWithFreshStallClock()
        {
            var m = StartedAt(T0);
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(5), Playing(1)));

            var paused = new MultiScreenPlaybackSample(1, false, false, false, Paused: true);
            for (int i = 2; i <= 10; i++)
            {
                Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(i * 5), paused), $"paused tick {i}");
            }

            // Resume at t=55 with the position still at 1: the stall clock restarts from here.
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(55), Playing(1)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(64), Playing(1)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Stalled, m.Observe(T0.AddSeconds(65), Playing(1)));
        }

        [TestMethod]
        public void FrozenPosition_RequestsReloadAfterStallThreshold()
        {
            var m = StartedAt(T0);
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(5), Playing(1)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(14), Playing(1)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Stalled, m.Observe(T0.AddSeconds(15), Playing(1)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Stalled, m.Observe(T0.AddSeconds(20), Playing(1)));
        }

        [TestMethod]
        public void NoPositionEver_RequestsReloadAfterStallThreshold()
        {
            var m = StartedAt(T0);
            var noPosition = new MultiScreenPlaybackSample(null, false, false, false, false);

            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(5), noPosition));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(9.9), noPosition));
            Assert.AreEqual(MultiScreenPlaybackCondition.Stalled, m.Observe(T0.AddSeconds(10), noPosition));
        }

        [TestMethod]
        public void PausedForCache_DoesNotCountAsProgress()
        {
            var m = StartedAt(T0);
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(5), Playing(1)));

            var cachePaused = new MultiScreenPlaybackSample(1.2, false, false, PausedForCache: true, Paused: false);
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(12), cachePaused));
            Assert.AreEqual(MultiScreenPlaybackCondition.Stalled, m.Observe(T0.AddSeconds(15), cachePaused));
        }

        [TestMethod]
        public void ProgressAfterFreeze_ReturnsHealthyAndRefreshesStallClock()
        {
            var m = StartedAt(T0);
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(5), Playing(1)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(12), Playing(1)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(16), Playing(2)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(25), Playing(2)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Stalled, m.Observe(T0.AddSeconds(26), Playing(2)));
        }

        [TestMethod]
        public void NewLoad_RestartsStartupGraceAndStability()
        {
            var m = StartedAt(T0);
            Assert.AreEqual(MultiScreenPlaybackCondition.Ended, m.Observe(T0.AddSeconds(5), Idle()));

            m.OnLoadStarted(T0.AddSeconds(30));
            Assert.IsFalse(m.IsStable(T0.AddSeconds(49)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(31), Idle()));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(33.9), Idle()));
            Assert.AreEqual(MultiScreenPlaybackCondition.Ended, m.Observe(T0.AddSeconds(34), Idle()));
        }

        [TestMethod]
        public void Reset_StopsReportingUntilNextLoad()
        {
            var m = StartedAt(T0);
            Assert.AreEqual(MultiScreenPlaybackCondition.Ended, m.Observe(T0.AddSeconds(5), Idle()));

            m.Reset();
            Assert.IsFalse(m.IsLoaded);
            Assert.IsFalse(m.IsStable(T0.AddSeconds(100)));
            Assert.AreEqual(MultiScreenPlaybackCondition.Healthy, m.Observe(T0.AddSeconds(10), Idle()));

            m.OnLoadStarted(T0.AddSeconds(20));
            Assert.AreEqual(MultiScreenPlaybackCondition.Ended, m.Observe(T0.AddSeconds(25), Idle()));
        }

        [TestMethod]
        public void MultiScreenDecodeBudget_IsBoundedPerTile()
        {
            Assert.AreEqual(2, MpvInterop.ResolveMultiScreenDecodeThreads(4));
            Assert.AreEqual(2, MpvInterop.ResolveMultiScreenDecodeThreads(16));
            Assert.AreEqual(3, MpvInterop.ResolveMultiScreenDecodeThreads(23));
            Assert.AreEqual(4, MpvInterop.ResolveMultiScreenDecodeThreads(24));
            Assert.AreEqual(6, MpvInterop.ResolveMultiScreenDecodeThreads(36));
            Assert.AreEqual(6, MpvInterop.ResolveMultiScreenDecodeThreads(128));
        }

        [TestMethod]
        public void MultiScreenPipeline_KeepsFrameRateYadifAndAutomaticDeinterlacing()
        {
            Assert.AreEqual("yadif=mode=0", MpvInterop.MultiScreenVideoFilter);
            Assert.AreEqual("auto", MpvInterop.MultiScreenDeinterlaceMode,
                "Tiles keep automatic software field-doubling deinterlacing so 1080i50 renders at 50 fps like the single player.");
        }

        [TestMethod]
        public void ResolveMultiScreenHwdec_AutoFollowsGlobalDecoderWithCopyBackVariants()
        {
            Assert.AreEqual("auto-copy", MpvInterop.ResolveMultiScreenHwdec("auto", "auto"));
            Assert.AreEqual("d3d11va-copy", MpvInterop.ResolveMultiScreenHwdec("auto", "d3d11va"));
            Assert.AreEqual("dxva2-copy", MpvInterop.ResolveMultiScreenHwdec("auto", "dxva2"));
            Assert.AreEqual("nvdec-copy", MpvInterop.ResolveMultiScreenHwdec("auto", "nvdec"));
            Assert.AreEqual("auto-copy", MpvInterop.ResolveMultiScreenHwdec("auto", "unknown"));
            Assert.AreEqual("no", MpvInterop.ResolveMultiScreenHwdec("auto", "no"),
                "Auto must respect a global software decoder choice.");
        }

        [TestMethod]
        public void ResolveMultiScreenHwdec_HardwareAndSoftwareModesOverrideGlobalDecoder()
        {
            Assert.AreEqual("auto-copy", MpvInterop.ResolveMultiScreenHwdec("hardware", "no"));
            Assert.AreEqual("d3d11va-copy", MpvInterop.ResolveMultiScreenHwdec("hardware", "d3d11va"));
            Assert.AreEqual("no", MpvInterop.ResolveMultiScreenHwdec("software", "auto"));
            Assert.AreEqual("no", MpvInterop.ResolveMultiScreenHwdec("software", "d3d11va"));
            Assert.AreEqual("auto-copy", MpvInterop.ResolveMultiScreenHwdec("bogus", "auto"));
        }

        [TestMethod]
        public void DecodeGuard_FallsBackWhenHardwareDecoderDidNotStart()
        {
            var guard = new MultiScreenDecodeGuard();
            guard.OnLoadStarted(T0);
            var sample = new MultiScreenPlaybackSample(1.0, false, false, false, false, HwdecCurrent: "no");

            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(2.9), true, sample),
                "hwdec-current is not trusted inside the start-up grace window.");
            Assert.AreEqual(MultiScreenDecodeFallbackReason.HardwareUnavailable, guard.Observe(T0.AddSeconds(3), true, sample));
            Assert.IsTrue(guard.SoftwareFallback);
            Assert.AreEqual(MultiScreenDecodeFallbackReason.HardwareUnavailable, guard.Observe(T0.AddSeconds(8), true, sample));
        }

        [TestMethod]
        public void DecodeGuard_KeepsHardwareWhenDecoderIsActive()
        {
            var guard = new MultiScreenDecodeGuard();
            guard.OnLoadStarted(T0);
            var sample = new MultiScreenPlaybackSample(1.0, false, false, false, false,
                HwdecCurrent: "d3d11va-copy", FrameDropCount: 0);

            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(5), true, sample));
            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(10), true, sample));
            Assert.IsFalse(guard.SoftwareFallback);
        }

        [TestMethod]
        public void DecodeGuard_FallsBackAfterTwoConsecutiveDropChecks()
        {
            var guard = new MultiScreenDecodeGuard();
            guard.OnLoadStarted(T0);
            var healthy = new MultiScreenPlaybackSample(1.0, false, false, false, false,
                HwdecCurrent: "d3d11va-copy", FrameDropCount: 0);
            var slow1 = new MultiScreenPlaybackSample(2.0, false, false, false, false,
                HwdecCurrent: "d3d11va-copy", FrameDropCount: 40);
            var slow2 = new MultiScreenPlaybackSample(2.5, false, false, false, false,
                HwdecCurrent: "d3d11va-copy", FrameDropCount: 80);

            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(5), true, healthy));
            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(10), true, slow1),
                "One slow check is not enough to reload the tile.");
            Assert.AreEqual(MultiScreenDecodeFallbackReason.FrameDrops, guard.Observe(T0.AddSeconds(15), true, slow2));
            Assert.IsTrue(guard.SoftwareFallback);
        }

        [TestMethod]
        public void DecodeGuard_IgnoresBufferStallsAndKeepsFallbackAcrossReloads()
        {
            var guard = new MultiScreenDecodeGuard();
            guard.OnLoadStarted(T0);
            var buffering = new MultiScreenPlaybackSample(1.0, false, false, PausedForCache: true, false,
                HwdecCurrent: "no", FrameDropCount: 100);

            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(5), true, buffering));
            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(10), true, buffering));

            var unavailable = new MultiScreenPlaybackSample(1.0, false, false, false, false, HwdecCurrent: "no");
            Assert.AreEqual(MultiScreenDecodeFallbackReason.HardwareUnavailable, guard.Observe(T0.AddSeconds(15), true, unavailable));

            guard.OnLoadStarted(T0.AddSeconds(20));
            Assert.IsTrue(guard.SoftwareFallback, "Fallback stays sticky for the rest of the session.");
            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(25), false, unavailable));
        }

        [TestMethod]
        public void DecodeGuard_SoftwareRequestNeverFallsBack()
        {
            var guard = new MultiScreenDecodeGuard();
            guard.OnLoadStarted(T0);
            var sample = new MultiScreenPlaybackSample(1.0, false, false, false, false, HwdecCurrent: "no");
            Assert.AreEqual(MultiScreenDecodeFallbackReason.None, guard.Observe(T0.AddSeconds(5), false, sample));
            Assert.IsFalse(guard.SoftwareFallback);
        }
    }
}
