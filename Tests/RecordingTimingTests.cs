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

        [TestMethod]
        public void ScheduledCapture_WaitsForTheTargetChannel()
        {
            Assert.IsTrue(RecordingTiming.IsScheduledChannelCurrent("chan-2", "tvg-2", "CCTV2", "chan-2", "tvg-2", "CCTV2"));
            Assert.IsFalse(RecordingTiming.IsScheduledChannelCurrent("chan-2", "tvg-2", "CCTV2", "chan-1", "tvg-1", "CCTV2"));
            Assert.IsFalse(RecordingTiming.IsScheduledChannelCurrent("chan-2", "tvg-2", "CCTV2", null, null, null));
        }

        [TestMethod]
        public void ScheduledCapture_DoesNotAttachToThePreviousChannelsActiveStream()
        {
            Assert.IsFalse(RecordingTiming.IsPlaybackReadyForScheduledCapture("http://old/live", "http://old/live", 12.0, requirePathChange: true));
            Assert.IsTrue(RecordingTiming.IsPlaybackReadyForScheduledCapture("http://old/live", "http://new/live", 0.1, requirePathChange: true));
            Assert.IsFalse(RecordingTiming.IsPlaybackReadyForScheduledCapture("", "http://new/live", 0, requirePathChange: true));
            Assert.IsFalse(RecordingTiming.IsPlaybackReadyForScheduledCapture("", "http://new/live", null, requirePathChange: true));
            Assert.IsTrue(RecordingTiming.IsPlaybackReadyForScheduledCapture("http://same/live", "http://same/live", 8.0, requirePathChange: false));
        }
    }
}
