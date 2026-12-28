using System;
using System.Collections.Generic;
using LibmpvIptvClient;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Pure maths behind horizontal wheel scrolling of the EPG programme strip: direction (wheel down slides
    /// blocks left / viewport forward, wheel up slides them right), schedule boundary clamping and the
    /// frame-rate independent easing used for smooth motion.
    /// </summary>
    [TestClass]
    public class TimelineWheelScrollTests
    {
        static List<TimelineProgramme> Schedule(DateTime start, int hours)
        {
            var list = new List<TimelineProgramme>();
            for (int i = 0; i < hours; i++)
            {
                list.Add(new TimelineProgramme
                {
                    Name = "P" + i,
                    Start = start.AddHours(i),
                    End = start.AddHours(i + 1)
                });
            }
            return list;
        }

        [TestMethod]
        public void WheelDownAdvancesViewportAndWheelUpRewinds()
        {
            // Negative delta = wheel down: the anchor moves later, so existing blocks slide left.
            Assert.AreEqual(15d, TimelineBandMetrics.WheelPanMinutesForDelta(-120, 15), 0.0001);
            // Positive delta = wheel up: the anchor moves earlier, so existing blocks slide right.
            Assert.AreEqual(-15d, TimelineBandMetrics.WheelPanMinutesForDelta(120, 15), 0.0001);
            // Precision touchpads send fractions of a notch; they must scale linearly.
            Assert.AreEqual(7.5d, TimelineBandMetrics.WheelPanMinutesForDelta(-60, 15), 0.0001);
            Assert.AreEqual(-2.5d, TimelineBandMetrics.WheelPanMinutesForDelta(20, 15), 0.0001);
            Assert.AreEqual(0d, TimelineBandMetrics.WheelPanMinutesForDelta(0, 15), 0.0001);
            Assert.AreEqual(0d, TimelineBandMetrics.WheelPanMinutesForDelta(-120, 0), 0.0001);
        }

        [TestMethod]
        public void ScrollStopsAtTheFirstAndLastProgramme()
        {
            var start = new DateTime(2026, 12, 28, 9, 0, 0);
            var programmes = Schedule(start, 3); // 09:00 - 12:00
            var span = TimeSpan.FromHours(2);    // half a window = 1h

            var atStart = TimelineBandMetrics.ClampBrowseAnchor(programmes, start.AddHours(-5), span);
            Assert.AreEqual(start.AddHours(1), atStart, "window start must stop at the first programme");
            Assert.AreEqual(start, atStart - TimeSpan.FromTicks(span.Ticks / 2));

            var atEnd = TimelineBandMetrics.ClampBrowseAnchor(programmes, start.AddHours(8), span);
            Assert.AreEqual(start.AddHours(2), atEnd, "window end must stop at the last programme");
            Assert.AreEqual(start.AddHours(3), atEnd + TimeSpan.FromTicks(span.Ticks / 2));

            var inside = start.AddHours(1.5);
            Assert.AreEqual(inside, TimelineBandMetrics.ClampBrowseAnchor(programmes, inside, span));
        }

        [TestMethod]
        public void RepeatedWheelNotchesAtTheEndNeverOverscroll()
        {
            var start = new DateTime(2026, 12, 28, 9, 0, 0);
            var programmes = Schedule(start, 3);
            var span = TimeSpan.FromHours(2);
            var anchor = start.AddHours(1.5); // window 09:30 - 11:30

            for (int i = 0; i < 20; i++)
            {
                var requested = anchor + TimeSpan.FromMinutes(TimelineBandMetrics.WheelPanMinutesForDelta(-120, 15));
                anchor = TimelineBandMetrics.ClampBrowseAnchor(programmes, requested, span);
            }
            Assert.AreEqual(start.AddHours(2), anchor, "scrolling further forward must stay pinned at the last programme");

            for (int i = 0; i < 40; i++)
            {
                var requested = anchor + TimeSpan.FromMinutes(TimelineBandMetrics.WheelPanMinutesForDelta(120, 15));
                anchor = TimelineBandMetrics.ClampBrowseAnchor(programmes, requested, span);
            }
            Assert.AreEqual(start.AddHours(1), anchor, "scrolling back must stop at the first programme");
        }

        [TestMethod]
        public void ScheduleShorterThanTheWindowStaysPinnedAtItsStart()
        {
            var start = new DateTime(2026, 12, 28, 9, 0, 0);
            var programmes = Schedule(start, 1); // 09:00 - 10:00, shorter than the 3h window
            var span = TimeSpan.FromHours(3);

            var anchor = TimelineBandMetrics.ClampBrowseAnchor(programmes, start.AddHours(5), span);
            Assert.AreEqual(start.AddHours(1.5), anchor);
            Assert.AreEqual(start, anchor - TimeSpan.FromTicks(span.Ticks / 2));
        }

        [TestMethod]
        public void EmptyOrBrokenScheduleLeavesTheAnchorUntouched()
        {
            var anchor = new DateTime(2026, 12, 28, 10, 0, 0);
            var span = TimeSpan.FromHours(2);
            Assert.AreEqual(anchor, TimelineBandMetrics.ClampBrowseAnchor(null, anchor, span));
            Assert.AreEqual(anchor, TimelineBandMetrics.ClampBrowseAnchor(new List<TimelineProgramme>(), anchor, span));
            Assert.AreEqual(anchor, TimelineBandMetrics.ClampBrowseAnchor(
                new List<TimelineProgramme> { new TimelineProgramme { Start = anchor, End = anchor } }, anchor, span));
            Assert.AreEqual(anchor, TimelineBandMetrics.ClampBrowseAnchor(new List<TimelineProgramme>(), anchor, TimeSpan.Zero));
        }

        [TestMethod]
        public void CeilToTickAlignsTheRulerToTheNextRoundMinute()
        {
            var value = new DateTime(2026, 12, 28, 9, 37, 42, DateTimeKind.Local);
            Assert.AreEqual(new DateTime(2026, 12, 28, 9, 45, 0, DateTimeKind.Local), TimelineBandMetrics.CeilToTick(value, 15));
            Assert.AreEqual(new DateTime(2026, 12, 28, 9, 40, 0, DateTimeKind.Local), TimelineBandMetrics.CeilToTick(value, 5));
            Assert.AreEqual(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Local), TimelineBandMetrics.CeilToTick(value, 60));
            var onTick = new DateTime(2026, 12, 28, 9, 30, 0, DateTimeKind.Local);
            Assert.AreEqual(onTick, TimelineBandMetrics.CeilToTick(onTick, 15), "a value already on the grid stays put");
            Assert.AreEqual(value, TimelineBandMetrics.CeilToTick(value, 0), "a broken step must not move the time");
            Assert.AreEqual(DateTimeKind.Local, TimelineBandMetrics.CeilToTick(value, 15).Kind);
        }

        [TestMethod]
        public void SmoothFactorIsFrameRateIndependentAndBounded()
        {
            Assert.AreEqual(0d, TimelineBandMetrics.SmoothFactor(0, 0.05), 0.0001);
            Assert.AreEqual(1d, TimelineBandMetrics.SmoothFactor(0.016, 0), 0.0001);
            Assert.AreEqual(1d - Math.Exp(-1d), TimelineBandMetrics.SmoothFactor(0.05, 0.05), 0.0001);

            double at120Hz = TimelineBandMetrics.SmoothFactor(1d / 120d, 0.05);
            double at60Hz = TimelineBandMetrics.SmoothFactor(1d / 60d, 0.05);
            double at30Hz = TimelineBandMetrics.SmoothFactor(1d / 30d, 0.05);
            Assert.IsTrue(at120Hz > 0d && at120Hz < at60Hz && at60Hz < at30Hz,
                "a shorter frame moves a smaller fraction of the remaining distance");
            Assert.IsTrue(TimelineBandMetrics.SmoothFactor(10d, 0.05) <= 1d);
            Assert.IsTrue(TimelineBandMetrics.SmoothFactor(-1d, 0.05) >= 0d);
        }
    }
}
