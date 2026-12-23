using LibmpvIptvClient.Services.WebRemote;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Covers the Web Remote settings that only change what the served page renders: the channel
    /// list / EPG switches, the timeshift toggle and the per-programme replay availability.
    /// </summary>
    [TestClass]
    public class WebRemotePageOptionsTests
    {
        [TestMethod]
        public void RemoteHtml_InjectsTheSectionSwitches()
        {
            var both = WebRemoteServer.GetRemoteHtml("en-US", 0, true, true);
            var none = WebRemoteServer.GetRemoteHtml("en-US", 0, false, false);

            StringAssert.Contains(both, "const SHOW_CHANNELS = true;");
            StringAssert.Contains(both, "const SHOW_EPG = true;");
            StringAssert.Contains(none, "const SHOW_CHANNELS = false;");
            StringAssert.Contains(none, "const SHOW_EPG = false;");
            Assert.IsFalse(none.Contains("__SHOW_"), "section switch placeholders were not replaced");
        }

        [TestMethod]
        public void RemoteHtml_HidesTheDisabledSections()
        {
            var html = WebRemoteServer.GetRemoteHtml("en-US", 0, false, false);

            StringAssert.Contains(html, "querySelector('.channel-section')");
            StringAssert.Contains(html, "querySelector('.epg-section')");
        }

        [TestMethod]
        public void RemoteHtml_OffersTheTimeshiftToggle()
        {
            var html = WebRemoteServer.GetRemoteHtml("en-US");

            foreach (var marker in new[]
                     {
                         "id=\"btnTimeshift\"", "id=\"timeshiftPath\"", "id=\"btnTimeshiftText\"",
                         "onclick=\"toggleTimeshift()\"", "updateTimeshiftBtn();"
                     })
            {
                Assert.IsTrue(html.Contains(marker), $"remote html is missing {marker}");
            }
            Assert.IsFalse(html.Contains("__BTN_TIMESHIFT__"), "timeshift label placeholder was not replaced");
        }

        [TestMethod]
        public void RemoteHtml_ReplayFollowsThePerProgrammeFlag()
        {
            var html = WebRemoteServer.GetRemoteHtml("en-US");

            StringAssert.Contains(html, "else if (isPast && p.canReplay) {");
            Assert.IsFalse(html.Contains("else if (isPast && isTimeshiftEnabled)"),
                "replay is still gated on the global timeshift switch");
        }

        [TestMethod]
        public void RemoteHtml_OffersTheTimeshiftScrubber()
        {
            var html = WebRemoteServer.GetRemoteHtml("en-US");

            foreach (var marker in new[]
                     {
                         "id=\"tsScrubber\"", "id=\"tsTrack\"", "id=\"tsFill\"", "id=\"tsScale\"",
                         "id=\"tsBand\"", "id=\"tsBandInner\"", "ts-block",
                         "send('seekTimeshift'", "send('getTimeshift'", "function updateTimeshift(",
                         "renderTimeshiftScale"
                     })
            {
                Assert.IsTrue(html.Contains(marker), $"remote html is missing {marker}");
            }

            // The bar describes the programme being watched, while the strip below sets the seekable
            // range: the scale follows the cursor's slot, and a card's width is clamped instead of
            // following one fixed pixels-per-minute scale that left short items unreadable.
            StringAssert.Contains(html, "renderTimeshiftScale(slot.from, slot.to)");
            StringAssert.Contains(html, "TS_MIN_BLOCK_PX = 84");
            StringAssert.Contains(html, "TS_MAX_BLOCK_PX = 220");
        }

        [TestMethod]
        public void RemoteHtml_WiresVolumeReplayAndTimeshiftDragControls()
        {
            var html = WebRemoteServer.GetRemoteHtml("en-US");

            foreach (var marker in new[]
                     {
                         "onclick=\"volumeStep(-5)\"", "onclick=\"volumeStep(5)\"",
                         "id=\"volBar\"", "id=\"rpVolTrack\"", "bindVolumeSlider('volBar')", "bindVolumeSlider('rpVolTrack')",
                         "id=\"replayScrubber\"", "id=\"replayTrack\"", "id=\"replayFill\"", "id=\"replayKnob\"",
                         "function updateReplay(", "send('seekReplay'", "send('getReplay')",
                         "function secondsInsideCard(", "function finishBandDrag(", "ignoreBandClickUntil",
                         "pointercancel", "lostpointercapture",
                         "document.body.classList.toggle('replay-mode', usable);",
                         "body.remote-mode.replay-mode .controls-wrapper > .replay-scrubber",
                         "body.remote-mode.replay-mode .remote-pad { order: 2; flex: 0 0 auto; }"
                     })
            {
                Assert.IsTrue(html.Contains(marker), $"remote html is missing {marker}");
            }

            Assert.IsFalse(html.Contains("function setVolumeFromClick("),
                "the old release-only volume click handler must not remain");
        }

        [TestMethod]
        public void RemoteHtml_LeavesNoUnresolvedPlaceholder()
        {
            var html = WebRemoteServer.GetRemoteHtml("en-US", 8900, true, true);

            // The page moved to the T.* string table, so a __X__ placeholder that has no matching
            // Replace call would leak into the served html; make sure none of them survives.
            var unresolved = System.Text.RegularExpressions.Regex.Matches(html, "__[A-Z0-9_]+__");
            var names = new System.Collections.Generic.List<string>();
            foreach (System.Text.RegularExpressions.Match match in unresolved)
            {
                if (!names.Contains(match.Value)) names.Add(match.Value);
            }

            Assert.AreEqual(0, unresolved.Count, "unresolved placeholders: " + string.Join(", ", names));
        }
    }
}
