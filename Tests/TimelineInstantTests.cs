using System;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// A tap on the EPG timeline band is a time pick: the instant under the pointer decides, exactly like the
    /// web player's progress bar. These tests pin the three outcomes (live edge, running buffer, replay) to the
    /// clicked second rather than to the start of the programme that contains it.
    /// </summary>
    [TestClass]
    public class TimelineInstantTests
    {
        static readonly DateTime Now = new(2026, 1, 2, 20, 30, 0);

        [TestMethod]
        public void ClickingTheLiveEdgeGoesLive()
        {
            var verdict = TimelineSegmentActions.ResolveInstant(Now, Now, true, Now.AddHours(-72),
                                                                false, default, default);

            Assert.AreEqual(TimelineSegmentAction.GoLive, verdict.Action);
            Assert.AreEqual(Now, verdict.Target);
        }

        [TestMethod]
        public void AnInstantInsideTheTimeshiftBufferSeeksThatExactSecond()
        {
            var target = Now.AddMinutes(-37).AddSeconds(11);

            var verdict = TimelineSegmentActions.ResolveInstant(target, Now, true, Now.AddHours(-72),
                                                                true, Now.AddHours(-2), Now);

            Assert.AreEqual(TimelineSegmentAction.SeekTimeshift, verdict.Action);
            Assert.AreEqual(target, verdict.Target, "the clicked second, not the start of the programme around it");
            Assert.IsTrue(verdict.KeepTimeshiftMode);
        }

        [TestMethod]
        public void AnInstantInsideTheReplayWindowStartsCatchupAtThatExactSecond()
        {
            var target = Now.AddHours(-5).AddSeconds(42);

            var verdict = TimelineSegmentActions.ResolveInstant(target, Now, true, Now.AddHours(-72),
                                                                false, default, default);

            Assert.AreEqual(TimelineSegmentAction.PlayReplay, verdict.Action);
            Assert.AreEqual(target, verdict.Target);
            Assert.IsFalse(verdict.KeepTimeshiftMode);
            StringAssert.Contains(verdict.Hint, "15:30:42", "the hint names the exact second under the pointer");
        }

        [TestMethod]
        public void AnInstantOlderThanTheReplayWindowHasNoAction()
        {
            var target = Now.AddHours(-100);

            var verdict = TimelineSegmentActions.ResolveInstant(target, Now, true, Now.AddHours(-72),
                                                                false, default, default);

            Assert.AreEqual(TimelineSegmentAction.None, verdict.Action);
        }

        [TestMethod]
        public void FormatClockSecondsCarriesTheDateAcrossMidnight()
        {
            Assert.AreEqual("20:30:42", TimelineSegmentActions.FormatClockSeconds(Now.AddSeconds(42), Now));
            Assert.AreEqual("01-03 00:10:05",
                TimelineSegmentActions.FormatClockSeconds(new DateTime(2026, 1, 3, 0, 10, 5), Now));
        }
    }
}
