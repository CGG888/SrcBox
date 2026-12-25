using System;
using System.Collections.Generic;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ArchiveSourceSelectorTests
    {
        static Channel Make(string name, string id, string url, string catchupSource = "", string group = "G", string tvgId = "")
        {
            var source = new Source { Id = id + "-src", Name = "line", Url = url };
            var channel = new Channel { Id = id, TvgId = tvgId, Name = name, Group = group, CatchupSource = catchupSource, Tag = source };
            channel.Sources.Add(source);
            return channel;
        }

        [TestMethod]
        public void Select_KeepsCurrentEntryWhenItAlreadyHasCatchupSource()
        {
            var current = Make("CCTV1", "c1", "rtmp-live", "rtsp://current/tpl");
            var sibling = Make("CCTV1", "c2", "rtsp://other", "rtsp://sibling/tpl");

            var choice = ArchiveSourceSelector.Select(current, new[] { current, sibling });

            Assert.IsTrue(choice.HasValue);
            Assert.IsFalse(choice!.Value.UsedSibling);
            Assert.AreSame(current, choice.Value.Channel);
            Assert.AreEqual("rtsp://current/tpl", choice.Value.CatchupTemplate);
        }

        [TestMethod]
        public void Select_PrefersSameTvgIdThenGroupForSiblingCatchupSource()
        {
            var current = Make("CCTV1", "c1", "rtp://224.0.0.1:5000", group: "HD", tvgId: "cctv1");
            var wrongGroup = Make("CCTV1", "c2", "rtsp://g2/live", "rtsp://g2/catchup", group: "Other");
            var sameTvg = Make("CCTV1", "c3", "rtsp://g1/live", "rtsp://g1/catchup", group: "Other", tvgId: "CCTV1");
            var sameGroup = Make("CCTV1", "c4", "rtsp://g3/live", "rtsp://g3/catchup", group: "HD");

            var choice = ArchiveSourceSelector.Select(current, new[] { current, wrongGroup, sameGroup, sameTvg });

            Assert.IsTrue(choice.HasValue);
            Assert.IsTrue(choice!.Value.UsedSibling);
            Assert.AreEqual("rtsp://g1/catchup", choice.Value.CatchupTemplate);
            Assert.AreEqual("rtsp://g1/live", choice.Value.Source!.Url);

            var withoutTvgMatch = ArchiveSourceSelector.Select(
                current, new[] { current, wrongGroup, sameGroup });
            Assert.AreEqual("rtsp://g3/catchup", withoutTvgMatch!.Value.CatchupTemplate,
                "same group wins over a different group when tvg-id does not match");
        }

        [TestMethod]
        public void Select_IgnoresSiblingsWithoutSourceOrDifferentName()
        {
            var current = Make("CCTV1", "c1", "rtp://224.0.0.1:5000");
            var differentName = Make("CCTV2", "c2", "rtsp://x/live", "rtsp://x/catchup");
            var noSource = Make("CCTV1", "c3", "", "rtsp://y/catchup");
            noSource.Tag = null;
            noSource.Sources.Clear();

            Assert.IsNull(ArchiveSourceSelector.Select(current, new[] { current, differentName, noSource }));
        }

        [TestMethod]
        public void BuildArchiveView_CopiesTemplateAndSourceWithoutMutatingCurrent()
        {
            var current = Make("CCTV1", "c1", "rtp://224.0.0.1:5000", group: "HD", tvgId: "cctv1");
            var sibling = Make("CCTV1", "c2", "rtsp://unicast/live", "rtsp://unicast/live?playseek=1-2", group: "HD", tvgId: "cctv1");
            var choice = ArchiveSourceSelector.Select(current, new[] { current, sibling })!.Value;

            var view = ArchiveSourceSelector.BuildArchiveView(current, choice);

            Assert.AreEqual("rtsp://unicast/live?playseek=1-2", view.CatchupSource);
            Assert.AreEqual("rtsp://unicast/live", view.Tag!.Url);
            Assert.AreSame(current, current, "original channel is untouched");
            Assert.AreEqual("rtp://224.0.0.1:5000", current.Tag!.Url);
            Assert.AreEqual("", current.CatchupSource);
        }

        [TestMethod]
        public void PlayCatchupAt_UsesSiblingCatchupSourceOnlyWhenGuardSwitchIsOn()
        {
            var original = AppSettings.Current;
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srcbox-srcfollow-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
                AppSettings.Current.Replay.UrlFormat = "http://global/replay?id={id}&start=${(b)yyyyMMddHHmm}";
                AppSettings.Current.Replay.Enabled = true;
                var store = new UserDataStore(dir);
                var engine = new FakePlayerEngine();
                var shell = new MainShellViewModel();
                shell.InjectServices(new EpgService(), engine, store);
                shell.PlaybackMode = PlaybackMode.Replay;
                var current = Make("CCTV1", "cctv1", "rtp://224.0.0.1:5000");
                current.Catchup = "default";
                var sibling = Make("CCTV1", "cctv1-rtsp", "rtsp://unicast/live", "rtsp://unicast/live?playseek=${(b)yyyyMMddHHmmss}-${(e)yyyyMMddHHmmss}");
                shell.Channels = new List<Channel> { current, sibling };
                shell.CurrentChannel = current;
                var start = DateTime.Now.AddMinutes(-10);

                shell.ChannelPlaybackActions.PlayCatchupAt(current, start, keepTimeshiftMode: false);

                Assert.AreEqual(1, engine.Played.Count);
                StringAssert.StartsWith(engine.Played[0], "rtsp://unicast/live?playseek=");
                Assert.AreEqual("rtp://224.0.0.1:5000", current.Tag!.Url, "live source stays untouched for return to live");

                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = false;
                shell.ChannelPlaybackActions.PlayCatchupAt(current, start.AddMinutes(2), keepTimeshiftMode: false);
                Assert.AreEqual(2, engine.Played.Count);
                StringAssert.StartsWith(engine.Played[1], "http://global/replay?id=cctv1",
                    "switch off keeps the legacy global template resolution");
            }
            finally
            {
                AppSettings.Current = original;
                try { System.IO.Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
