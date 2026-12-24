using System;
using System.Threading;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class RecordingTimingTests
    {
        [TestMethod]
        public void LateStart_StillUsesTheOriginalScheduledDeadline()
        {
            var scheduledEnd = new DateTime(2026, 12, 25, 20, 0, 0);
            var delayedStart = new DateTime(2026, 12, 25, 19, 59, 40);

            Assert.IsTrue(RecordingTiming.CanStart(delayedStart, scheduledEnd));
            Assert.AreEqual(TimeSpan.FromSeconds(20), RecordingTiming.Remaining(delayedStart, scheduledEnd));
        }

        [TestMethod]
        public void ExpiredSchedule_IsNotReinterpretedAsAFreshDuration()
        {
            var scheduledEnd = new DateTime(2026, 12, 25, 20, 0, 0);
            var lateStart = new DateTime(2026, 12, 25, 20, 0, 1);

            Assert.IsFalse(RecordingTiming.CanStart(lateStart, scheduledEnd));
            Assert.AreEqual(TimeSpan.Zero, RecordingTiming.Remaining(lateStart, scheduledEnd));
        }

        [TestMethod]
        public void ActualDuration_DoesNotIncludeStartupDelay()
        {
            var actualStart = new DateTime(2026, 12, 25, 20, 0, 20);
            var actualEnd = actualStart.AddMinutes(14).AddSeconds(59);

            Assert.AreEqual(14, RecordingTiming.ActualDurationMinutes(actualStart, actualEnd));
            Assert.AreEqual(0, RecordingTiming.ActualDurationMinutes(actualEnd, actualStart));
        }

        [TestMethod]
        public void CancelledOrSupersededAttempt_IsNoLongerCurrent()
        {
            using var cts = new CancellationTokenSource();

            Assert.IsTrue(RecordingTiming.IsAttemptCurrent(2, 2, cts.Token));
            Assert.IsFalse(RecordingTiming.IsAttemptCurrent(1, 2, cts.Token));
            cts.Cancel();
            Assert.IsFalse(RecordingTiming.IsAttemptCurrent(2, 2, cts.Token));
        }
    }
}
