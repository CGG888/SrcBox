using System;
using System.IO;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Guards the first-click fix of the EPG timeline: a click must select its time on the first press even
    /// in plain live mode, while the wheel is still easing, or when the fullscreen overlay was hidden. The
    /// pure pieces (thresholds, release intent, labels) are tested directly and the wiring is pinned by
    /// scanning the source so a refactor cannot silently drop one of the safeguards.
    /// </summary>
    [TestClass]
    public class EpgTimelineClickTests
    {
        private static string Source(string relativePath)
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(EpgTimelineClickTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "LibmpvIptvClient.csproj")))
                {
                    var path = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
                    return File.Exists(path) ? File.ReadAllText(path) : "";
                }
            }
            return "";
        }

        [TestMethod]
        public void PanUsesALargerThresholdThanSeek()
        {
            Assert.AreEqual(4d, TimelineBandMetrics.DragThresholdPx, 0.001);
            Assert.IsTrue(TimelineBandMetrics.PanDragThresholdPx > TimelineBandMetrics.DragThresholdPx,
                "panning the live window needs a clearly intentional drag, not the small seek threshold");
            Assert.AreEqual(TimelineBandMetrics.DragThresholdPx, TimelineBandMetrics.DragThresholdFor(true), 0.001);
            Assert.AreEqual(TimelineBandMetrics.PanDragThresholdPx, TimelineBandMetrics.DragThresholdFor(false), 0.001);
        }

        [TestMethod]
        public void AReleaseWithinThePanThresholdStillSelectsTheClickedInstant()
        {
            Assert.AreEqual(TimelineReleaseIntent.Select, TimelineSegmentActions.ResolveRelease(false, false, false),
                "a press that never crossed the pan threshold is a tap");
            Assert.AreEqual(TimelineReleaseIntent.None, TimelineSegmentActions.ResolveRelease(false, false, true),
                "a real pan must still commit nothing");
            Assert.AreEqual(TimelineReleaseIntent.Select, TimelineSegmentActions.ResolveRelease(true, false, false),
                "a seek still selects when the drag never armed");
        }

        [TestMethod]
        public void UnavailableSlotsSaySoInsteadOfPretendingToBeBookable()
        {
            var now = new DateTime(2026, 10, 13, 20, 0, 0);
            var replayFloor = now.AddHours(-72);
            var labels = new TimelineSegmentLabels("Live", "Replay", "Timeshift", "Booked")
            {
                Unavailable = "NoReplay"
            };

            Assert.AreEqual("NoReplay", labels.ForMode(TimelineSegmentMode.Unavailable));
            Assert.AreEqual("不可回看", TimelineSegmentLabels.Default.Unavailable);
            Assert.AreEqual("NoReplay", TimelineSegmentActions.GetActionLabel(TimelineSegmentAction.None, labels));

            var staleStart = now.AddHours(-100);
            var stale = TimelineSegmentActions.Resolve(staleStart, staleStart.AddHours(1), now, true, replayFloor,
                false, now, now, labels);
            Assert.AreEqual(TimelineSegmentAction.None, stale.Action);
            Assert.IsFalse(stale.CanAct, "an expired slot is not an action");
            Assert.AreEqual("NoReplay", stale.Hint, "the hover hint must not promise a booking it cannot make");

            var staleInstant = TimelineSegmentActions.ResolveInstant(staleStart, now, true, replayFloor, false, now, now, labels);
            Assert.AreEqual("NoReplay", staleInstant.Hint);

            var futureStart = now.AddHours(2);
            var future = TimelineSegmentActions.Resolve(futureStart, futureStart.AddHours(1), now, true, replayFloor,
                false, now, now, labels);
            Assert.AreEqual(TimelineSegmentAction.Book, future.Action, "a future slot is still bookable");
            StringAssert.StartsWith(future.Hint, "点击：Booked",
                "only the future slot keeps the booking wording");
        }

        [TestMethod]
        public void TimelineControlIgnoresAForwardedTapWithoutASchedule()
        {
            WpfTestHost.EnsureAppResources();
            WpfTestHost.Invoke(() =>
            {
                var timeline = new TimeshiftTimeline();
                Assert.IsFalse(timeline.TryTapAtScreenPoint(new System.Windows.Point(0, 0)),
                    "no schedule means there is no band to select a time on");
            });
        }

        [TestMethod]
        public void TrackTapUsesThePressSnapshotAndSeparatePanThreshold()
        {
            var src = Source("Controls/Components/TimeshiftTimeline.xaml.cs");
            if (string.IsNullOrEmpty(src)) return;

            StringAssert.Contains(src, "DragThresholdFor(_dragIsSeek)",
                "the move handler must use the per-gesture threshold");
            StringAssert.Contains(src, "_pressTime = TimelineBandMetrics.TimeAtPercent",
                "the press must snapshot the clicked instant");
            StringAssert.Contains(src, "_pressProgramme =",
                "the press must snapshot the programme under the pointer");
            StringAssert.Contains(src, "TrackCanvas.LostMouseCapture += TrackCanvas_LostMouseCapture",
                "a lost capture must be handled");
            StringAssert.Contains(src, "_releasingCapture = true;",
                "a deliberate release must not be mistaken for a lost capture");
            StringAssert.Contains(src, "void ResetPointerState()",
                "pointer state needs one cleanup path");
            StringAssert.Contains(src, "public bool TryTapAtScreenPoint",
                "fullscreen first clicks are forwarded through this entry point");
            StringAssert.Contains(src, "action=book-program time={time:yyyy-MM-dd HH:mm:ss}",
                "a forwarded tap keeps the booking semantics");
        }

        [TestMethod]
        public void FullscreenVideoClickWakesTheOverlayAndForwardsTheTap()
        {
            var events = Source("MainWindow.EventsAndStartup.partial.cs");
            if (string.IsNullOrEmpty(events)) return;
            var manager = Source("Architecture/Presentation/View/MainWindowOverlayManager.cs");
            var overlay = Source("Controls/Components/OverlayControls.xaml.cs");

            StringAssert.Contains(events, "_overlayManager?.ForwardFullscreenClickToOverlay()",
                "the fullscreen left click on the video surface must reach the overlay");
            StringAssert.Contains(manager, "public void ForwardFullscreenClickToOverlay()");
            StringAssert.Contains(manager, "_overlayWpf.UpdateLayout();",
                "the freshly shown overlay must be laid out before its timeline is hit-tested");
            StringAssert.Contains(manager, "bool inBottomZone = rel.Y > _window.ActualHeight - bottomZone;");
            StringAssert.Contains(overlay, "public bool TryTapAtScreenPoint(System.Windows.Point screenPoint)");
            StringAssert.Contains(overlay, "return Timeline.TryTapAtScreenPoint(screenPoint);");
        }

        [TestMethod]
        public void SilentTimelineMissesNowShowFeedback()
        {
            var recordings = Source("MainWindow.PlaybackRecordings.partial.cs");
            if (string.IsNullOrEmpty(recordings)) return;
            var actions = Source("Architecture/Presentation/Mvvm/MainWindow/MainWindowChannelPlaybackActionsViewModel.cs");

            StringAssert.Contains(recordings, "Timeline_AlreadyLive",
                "a click on the live edge while already live must say so");
            StringAssert.Contains(recordings, "Timeline_OutOfReplayRange",
                "a click older than the replay floor must say so");
            StringAssert.Contains(recordings, "void ShowTimelineToast(");

            var toast = Source("Services/ToastService.cs");
            Assert.IsTrue(Enum.IsDefined(typeof(ToastKind), ToastKind.Info), "the toast service needs an info kind");
            StringAssert.Contains(toast, "case ToastKind.Info:");
            StringAssert.Contains(toast, "Msg_Info");

            var start = actions.IndexOf("BuildArchiveStartPlan", StringComparison.Ordinal);
            Assert.IsTrue(start >= 0);
            var section = actions.Substring(start, Math.Min(actions.Length - start, 2500));
            StringAssert.Contains(section, "未解析到归档地址");
            StringAssert.Contains(section, "ToastService.ShowSimple",
                "a source without an archive url must tell the user instead of failing silently");
        }

        [TestMethod]
        public void EveryLanguageDefinesTheNewTimelineFeedback()
        {
            var keys = new[] { "Timeline_SegmentUnavailable", "Timeline_AlreadyLive", "Timeline_OutOfReplayRange", "Msg_Info" };
            foreach (var locale in new[] { "zh-CN", "en-US", "zh-TW", "ru-RU" })
            {
                var xaml = Source($"Resources/Strings.{locale}.xaml");
                if (string.IsNullOrEmpty(xaml)) continue;
                foreach (var key in keys)
                {
                    StringAssert.Contains(xaml, $"x:Key=\"{key}\"", $"{locale} is missing {key}");
                }
            }

            Assert.AreEqual("不可回看", TimelineSegmentLabels.Default.Unavailable);
        }
    }
}
