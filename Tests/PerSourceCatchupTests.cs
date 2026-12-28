using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PerSourceCatchupTests
    {
        const string Playseek = "?playseek=${(b)yyyyMMddHHmmss}-${(e)yyyyMMddHHmmss}";

        static Channel ChannelWithSources(params Source[] sources)
        {
            var ch = new Channel { Id = "cctv1", Name = "CCTV1", Group = "G" };
            foreach (var s in sources) ch.Sources.Add(s);
            ch.Tag = ch.Sources.FirstOrDefault();
            return ch;
        }

        static Source Src(string url, string catchupSource = "", string catchup = "", bool? supported = null)
            => new Source { Id = url, Name = url, Url = url, Catchup = catchup, CatchupSource = catchupSource, CatchupSupported = supported };

        [TestMethod]
        public void M3U_KeepsCatchupTagsPerSourceInOrder()
        {
            var text = string.Join("\n", new[]
            {
                "#EXTM3U",
                "#EXTINF:-1 tvg-id=\"cctv1\" group-title=\"G\" catchup=\"append\" catchup-source=\"" + Playseek + "\",CCTV1",
                "rtp://239.1.1.1:5000",
                "#EXTINF:-1 tvg-id=\"cctv1\" group-title=\"G\" catchup=\"append\" catchup-source=\"?playseek=2-2\",CCTV1",
                "rtp://239.1.1.2:5000",
                "#EXTINF:-1 tvg-id=\"cctv1\" group-title=\"G\" catchup-source=\"http://replay/1?start=${(b)yyyyMMddHHmmss}\",CCTV1",
                "http://live/unicast1.m3u8",
                "#EXTINF:-1 tvg-id=\"cctv1\" group-title=\"G\" catchup-source=\"http://replay/2?start=${(b)yyyyMMddHHmmss}\",CCTV1",
                "http://live/unicast2.m3u8"
            });

            var channels = new M3UParser().Parse(text);

            Assert.AreEqual(4, channels.Count);
            Assert.AreEqual(Playseek, channels[0].Sources[0].CatchupSource);
            Assert.AreEqual("append", channels[0].Sources[0].Catchup);
            Assert.AreEqual("?playseek=2-2", channels[1].Sources[0].CatchupSource);
            StringAssert.Contains(channels[2].Sources[0].CatchupSource, "http://replay/1");
            StringAssert.Contains(channels[3].Sources[0].CatchupSource, "http://replay/2");

            // Merging same-name entries must keep every source's own tag in original order.
            var merged = new MainWindowChannelListActionsViewModel().BuildChannelFilterResult(channels, "", null).Channels;
            Assert.AreEqual(1, merged.Count);
            Assert.AreEqual(4, merged[0].Sources.Count);
            Assert.AreEqual(Playseek, merged[0].Sources[0].CatchupSource);
            Assert.AreEqual("?playseek=2-2", merged[0].Sources[1].CatchupSource);
            StringAssert.Contains(merged[0].Sources[2].CatchupSource, "http://replay/1");
            StringAssert.Contains(merged[0].Sources[3].CatchupSource, "http://replay/2");
        }

        [TestMethod]
        public void ResolveArchiveUrl_UsesSelectedSourceTemplateOnly()
        {
            var ch = ChannelWithSources(
                Src("http://live/1.m3u8", Playseek, "append"),
                Src("http://live/2.m3u8", "http://replay/2/{id}?t=1", ""),
                Src("http://live/3.m3u8"));
            ch.CatchupSource = "?channel=winner";

            ch.Tag = ch.Sources[0];
            Assert.AreEqual("http://live/1.m3u8" + Playseek, ArchiveUrlBuilder.ResolveArchiveUrl(ch, ch.Tag, null, null));

            ch.Tag = ch.Sources[1];
            Assert.AreEqual("http://replay/2/cctv1?t=1", ArchiveUrlBuilder.ResolveArchiveUrl(ch, ch.Tag, null, null));

            // 3rd source has no tag: channel-level (winner) tag must not be borrowed.
            ch.Tag = ch.Sources[2];
            Assert.IsNull(ArchiveUrlBuilder.ResolveArchiveUrl(ch, ch.Tag, null, null),
                "a source without its own tag must not fall back to another source's tag");

            // Global replay template is a global setting, not cross-source matching.
            Assert.AreEqual("http://live/3.m3u8?global=1",
                ArchiveUrlBuilder.ResolveArchiveUrl(ch, ch.Tag, "?global=1", null));
        }

        [TestMethod]
        public void ResolveArchiveUrl_SourceUnsupportedSkipsItsTemplate()
        {
            var ch = ChannelWithSources(
                Src("http://live/1.m3u8", "?playseek=1", "", false),
                Src("http://live/2.m3u8", "?playseek=2"));
            ch.CatchupSource = "?channel=winner";

            Assert.IsNull(ArchiveUrlBuilder.ResolveArchiveUrl(ch, ch.Sources[0], null, null),
                "catchup_supported=false on the active source disables its catch-up");
            Assert.AreEqual("http://live/2.m3u8?playseek=2",
                ArchiveUrlBuilder.ResolveArchiveUrl(ch, ch.Sources[1], null, null));
        }

        [TestMethod]
        public void Selector_DoesNotBorrowSiblingWhenChannelHasPerSourceTags()
        {
            var current = ChannelWithSources(Src("rtp://239.1.1.1:5000"), Src("rtp://239.1.1.2:5000", "?playseek=2"));
            var sibling = new Channel { Id = "other", Name = "CCTV1", Group = "G", CatchupSource = "?playseek=sibling" };
            sibling.Sources.Add(Src("rtsp://other/live"));
            sibling.Tag = sibling.Sources[0];

            Assert.IsNull(ArchiveSourceSelector.Select(current, new[] { current, sibling }),
                "per-source channel must not borrow another channel's template");

            current.Tag = current.Sources[1];
            var choice = ArchiveSourceSelector.Select(current, new[] { current, sibling });
            Assert.IsTrue(choice.HasValue);
            Assert.IsFalse(choice!.Value.UsedSibling);
            Assert.AreEqual("?playseek=2", choice.Value.CatchupTemplate);
        }

        [TestMethod]
        public void ChannelAvailability_FollowsActiveSource()
        {
            var ch = ChannelWithSources(
                Src("rtp://239.1.1.1:5000"),
                Src("rtp://239.1.1.2:5000", "?playseek=2", "append"));
            ch.CatchupSource = "?channel=winner";

            Assert.IsFalse(ch.HasCatchup, "active source without its own tag must not report catch-up");
            ch.Tag = ch.Sources[1];
            Assert.IsTrue(ch.HasCatchup);
            Assert.IsTrue(ch.HasTimeshift);
            ch.Tag = ch.Sources[0];
            Assert.IsFalse(ch.HasTimeshift);
        }

        [TestMethod]
        public void PlayCatchupAt_FollowsCurrentSourceAndUpdatesAfterSwitch()
        {
            var original = AppSettings.Current;
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-persource-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var store = new UserDataStore(dir);
                var engine = new FakePlayerEngine();
                var shell = new MainShellViewModel();
                shell.InjectServices(new EpgService(), engine, store);
                shell.PlaybackMode = PlaybackMode.Replay;
                var ch = ChannelWithSources(
                    Src("http://live/1.m3u8", "?playseek=one", "append"),
                    Src("http://live/2.m3u8", "?playseek=two", "append"));
                ch.Catchup = "append";
                shell.Channels = new List<Channel> { ch };
                shell.CurrentChannel = ch;

                shell.ChannelPlaybackActions.PlayCatchupAt(ch, DateTime.Now.AddMinutes(-10), keepTimeshiftMode: false);
                Assert.AreEqual(1, engine.Played.Count);
                StringAssert.StartsWith(engine.Played[0], "http://live/1.m3u8?playseek=one");

                ch.Tag = ch.Sources[1];
                shell.ChannelPlaybackActions.PlayCatchupAt(ch, DateTime.Now.AddMinutes(-8), keepTimeshiftMode: false);
                Assert.AreEqual(2, engine.Played.Count);
                StringAssert.StartsWith(engine.Played[1], "http://live/2.m3u8?playseek=two");

                // Timeshift uses the same per-source resolution.
                shell.ChannelPlaybackActions.PlayCatchupAt(ch, DateTime.Now.AddMinutes(-6), keepTimeshiftMode: true);
                Assert.AreEqual(3, engine.Played.Count);
                StringAssert.StartsWith(engine.Played[2], "http://live/2.m3u8?playseek=two");

                ch.Tag = ch.Sources[0];
                shell.ChannelPlaybackActions.PlayCatchupAt(ch, DateTime.Now.AddMinutes(-5), keepTimeshiftMode: true);
                Assert.AreEqual(4, engine.Played.Count);
                StringAssert.StartsWith(engine.Played[3], "http://live/1.m3u8?playseek=one");
            }
            finally
            {
                AppSettings.Current = original;
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
