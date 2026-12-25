using System;
using LibmpvIptvClient.Architecture.Application.Player;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ArchiveObservationTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 26, 1, 0, 0, DateTimeKind.Utc);

        [TestMethod]
        public void CaptureTimeshift_ChainRecordsEofLagAndNextStart()
        {
            var start = T0;
            var windowEnd = T0.AddMinutes(30);
            var reached = windowEnd.AddSeconds(-10);
            var sample = ArchiveContinuationObservation.CaptureTimeshift(
                start, windowEnd, reached, lagSeconds: 10, eofPositionSec: 1798.5, returnToLive: false);

            Assert.AreEqual(ArchiveContinuationObservation.TimeshiftChainKind, sample.Kind);
            Assert.AreEqual(1798.5, sample.EofPositionSec, 1e-9);
            Assert.AreEqual(windowEnd, sample.WindowEnd);
            Assert.AreEqual(reached, sample.Reached);
            Assert.AreEqual(10, sample.LagSec, 1e-9);
            Assert.AreEqual(reached, sample.NextStart);
            Assert.AreEqual(1800, sample.WindowLengthSec, 1e-9);
            Assert.AreEqual("chain_next_window", sample.Reason);
        }

        [TestMethod]
        public void CaptureTimeshift_ReturnToLiveHasNoNextStart()
        {
            var reached = T0.AddMinutes(30);
            var sample = ArchiveContinuationObservation.CaptureTimeshift(
                T0, reached, reached, lagSeconds: 5, eofPositionSec: 1800, returnToLive: true);

            Assert.AreEqual(ArchiveContinuationObservation.TimeshiftReturnLiveKind, sample.Kind);
            Assert.IsNull(sample.NextStart);
            Assert.AreEqual("lag_within_live_margin", sample.Reason);
        }

        [TestMethod]
        public void Capture_SanitizesBadValuesWithoutThrowing()
        {
            var sample = ArchiveContinuationObservation.CaptureTimeshift(
                T0, T0.AddMinutes(10), T0, double.NaN, double.NaN, returnToLive: false);
            Assert.AreEqual(0, sample.EofPositionSec);
            Assert.AreEqual(0, sample.LagSec);

            var replay = ArchiveContinuationObservation.CaptureReplayEof(
                T0.AddMinutes(10), T0, -5, T0.AddMinutes(5));
            Assert.AreEqual(0, replay.EofPositionSec);
            Assert.AreEqual(0, replay.WindowLengthSec, "reversed window length clamps to zero");
            Assert.AreEqual("ended_at_or_after_requested_end", replay.Reason);
        }

        [TestMethod]
        public void CaptureReplayEof_DistinguishesEndedBeforeRequestedEnd()
        {
            var anchor = T0;
            var requestedEnd = T0.AddMinutes(30);

            var early = ArchiveContinuationObservation.CaptureReplayEof(anchor, requestedEnd, 1200, T0.AddMinutes(25));
            Assert.AreEqual(ArchiveContinuationObservation.ReplayEofKind, early.Kind);
            Assert.AreEqual(1200, early.EofPositionSec, 1e-9);
            Assert.AreEqual(-300, early.LagSec, 1e-9);
            Assert.IsNull(early.NextStart);
            Assert.AreEqual(1800, early.WindowLengthSec, 1e-9);
            Assert.AreEqual("ended_before_requested_end", early.Reason);

            var late = ArchiveContinuationObservation.CaptureReplayEof(anchor, requestedEnd, 1800, T0.AddMinutes(31));
            Assert.AreEqual(60, late.LagSec, 1e-9);
            Assert.AreEqual("ended_at_or_after_requested_end", late.Reason);
        }

        [TestMethod]
        public void Format_IncludesStableFieldNamesAndInvariantDecimals()
        {
            var sample = ArchiveContinuationObservation.CaptureTimeshift(
                T0, T0.AddMinutes(30), T0.AddMinutes(29).AddSeconds(50),
                lagSeconds: 10.25, eofPositionSec: 1799.5, returnToLive: false);
            var line = ArchiveContinuationObservation.Format(sample);

            Assert.IsTrue(line.StartsWith("[ArchiveObs] ", StringComparison.Ordinal));
            StringAssert.Contains(line, "kind=timeshift_chain");
            StringAssert.Contains(line, "eofPos=1799.5");
            StringAssert.Contains(line, "windowEnd=\"2026-12-26 01:30:00\"");
            StringAssert.Contains(line, "reached=\"2026-12-26 01:29:50\"");
            StringAssert.Contains(line, "lagSec=10.25");
            StringAssert.Contains(line, "nextStart=\"2026-12-26 01:29:50\"");
            StringAssert.Contains(line, "windowSec=1800");
            StringAssert.Contains(line, "reason=chain_next_window");
        }

        [TestMethod]
        public void Format_EmptyDatesWhenUnset()
        {
            var sample = new ArchiveObservationSample("replay_eof", 0, default, default, 0, null, 0, "");
            var line = ArchiveContinuationObservation.Format(sample);

            StringAssert.Contains(line, "windowEnd=\"\"");
            StringAssert.Contains(line, "reached=\"\"");
            StringAssert.Contains(line, "nextStart=\"\"");
        }
    }
}
