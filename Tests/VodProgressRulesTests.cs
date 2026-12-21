using System;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Offline checks for the final VOD position rules: every exit path writes the last clock value
    /// reported while the episode was active, without letting pre-seek ticks reset a resumed minute.
    /// </summary>
    [TestClass]
    public class VodProgressRulesTests
    {
        [TestMethod]
        public void FinalSeconds_UsesLatestActiveTick()
        {
            var pos = VodProgressRules.ResolveFinalSeconds(613.4, 0, false, -1);

            Assert.AreEqual(613.4, pos, 0.001, "the paused/last active tick must be the saved minute");
        }

        [TestMethod]
        public void FinalSeconds_ProtectsSavedMinuteBeforeResumeSeekIsApplied()
        {
            // Playback just started and mpv reports 0.4 s, while the remembered minute is 125 s.
            var pos = VodProgressRules.ResolveFinalSeconds(0.4, 125, false, -1);

            Assert.AreEqual(125, pos, 0.001);
        }

        [TestMethod]
        public void FinalSeconds_ProtectsResumeTargetWhileSeekIsStillInFlight()
        {
            // The seek was requested but mpv still reports the pre-seek clock value.
            var pos = VodProgressRules.ResolveFinalSeconds(2.1, 0, true, 125);

            Assert.AreEqual(125, pos, 0.001);
        }

        [TestMethod]
        public void FinalSeconds_IgnoresInvalidClockValues()
        {
            Assert.AreEqual(0, VodProgressRules.ResolveFinalSeconds(double.NaN, 0, false, -1), 0.001);
            Assert.AreEqual(0, VodProgressRules.ResolveFinalSeconds(double.PositiveInfinity, 0, false, -1), 0.001);
            Assert.AreEqual(0, VodProgressRules.ResolveFinalSeconds(-4, 0, false, -1), 0.001);
        }

        [TestMethod]
        public void PeriodicSave_DefersWhileResumeOrJumpTargetIsPending()
        {
            Assert.IsTrue(VodProgressRules.ShouldDeferPeriodicSave(125, false, -1));
            Assert.IsTrue(VodProgressRules.ShouldDeferPeriodicSave(0, true, 125));
            Assert.IsFalse(VodProgressRules.ShouldDeferPeriodicSave(0, false, -1));
            Assert.IsFalse(VodProgressRules.ShouldDeferPeriodicSave(0, true, -1));
        }

        [TestMethod]
        public void PendingJumpTarget_SettlesOnlyAfterClockReachesTarget()
        {
            Assert.AreEqual(125, VodProgressRules.AdvancePendingJumpTarget(125, 2), 0.001);
            Assert.AreEqual(125, VodProgressRules.AdvancePendingJumpTarget(125, 121), 0.001);
            Assert.AreEqual(-1, VodProgressRules.AdvancePendingJumpTarget(125, 122), 0.001);
            Assert.AreEqual(-1, VodProgressRules.AdvancePendingJumpTarget(125, 130), 0.001);
            Assert.AreEqual(-1, VodProgressRules.AdvancePendingJumpTarget(-1, 10), 0.001);
        }

        [TestMethod]
        public void FinalSeconds_AfterSeekSettledUsesNewClock()
        {
            var pending = VodProgressRules.AdvancePendingJumpTarget(125, 126.5);
            var pos = VodProgressRules.ResolveFinalSeconds(126.5, 125, false, pending);

            Assert.AreEqual(-1, pending, 0.001);
            Assert.AreEqual(126.5, pos, 0.001);
        }
    }
}
