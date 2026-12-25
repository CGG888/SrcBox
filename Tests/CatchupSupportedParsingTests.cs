using System;
using System.Collections.Generic;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class CatchupSupportedParsingTests
    {
        [TestMethod]
        public void Parser_RecognisesExplicitFalseAndPositiveNumericValues()
        {
            Assert.IsFalse(M3UParser.ParseCatchupSupported("false"));
            Assert.IsFalse(M3UParser.ParseCatchupSupported("0"));
            Assert.IsFalse(M3UParser.ParseCatchupSupported("no"));
            Assert.IsFalse(M3UParser.ParseCatchupSupported("none"));

            Assert.IsTrue(M3UParser.ParseCatchupSupported("true"));
            Assert.IsTrue(M3UParser.ParseCatchupSupported("1"));
            Assert.IsTrue(M3UParser.ParseCatchupSupported("180"));
            Assert.IsTrue(M3UParser.ParseCatchupSupported("737"));
        }

        [TestMethod]
        public void Parser_LeavesMissingOrUnrecognisedValuesUnknown()
        {
            Assert.IsNull(M3UParser.ParseCatchupSupported(null));
            Assert.IsNull(M3UParser.ParseCatchupSupported(""));
            Assert.IsNull(M3UParser.ParseCatchupSupported("unknown"));
            Assert.IsNull(M3UParser.ParseCatchupSupported("-5"));
        }

        [TestMethod]
        public void M3UParser_ReadsCatchupSupportedAttributeCaseInsensitively()
        {
            var text = string.Join("\n", new[]
            {
                "#EXTM3U",
                "#EXTINF:-1 tvg-id=\"cctv1\" group-title=\"G\" catchup=\"append\" catchup-source=\"rtsp://a/live?playseek=1\" catchup_supported=\"false\",CCTV1",
                "rtsp://a/live",
                "#EXTINF:-1 tvg-id=\"cctv1\" group-title=\"G\" catchup=\"append\" catchup-source=\"rtsp://b/live?playseek=1\" catchup-supported=\"180\",CCTV1",
                "rtsp://b/live",
                "#EXTINF:-1 tvg-id=\"cctv1\" group-title=\"G\" catchup=\"append\" catchup-source=\"rtsp://c/live?playseek=1\",CCTV1",
                "rtsp://c/live"
            });

            var channels = new M3UParser().Parse(text);

            Assert.AreEqual(3, channels.Count);
            Assert.IsFalse(channels[0].CatchupSupported);
            Assert.IsTrue(channels[1].CatchupSupported);
            Assert.IsNull(channels[2].CatchupSupported);
        }

        static Channel Make(string id, string url, string catchupSource, bool? supported)
        {
            var source = new Source { Id = id + "-src", Name = "line", Url = url };
            var channel = new Channel
            {
                Id = id, TvgId = "cctv1", Name = "CCTV1", Group = "G",
                CatchupSource = catchupSource, CatchupSupported = supported, Tag = source
            };
            channel.Sources.Add(source);
            return channel;
        }

        [TestMethod]
        public void Selector_SkipsSiblingsExplicitlyUnsupported()
        {
            var current = Make("live", "rtp://224.0.0.1:5000", "", null);
            var unsupported = Make("bad", "rtsp://bad/live", "rtsp://bad/live?playseek=1", false);
            var supported = Make("good", "rtsp://good/live", "rtsp://good/live?playseek=1", true);
            var numeric = Make("num", "rtsp://num/live", "rtsp://num/live?playseek=1", true);

            var choice = ArchiveSourceSelector.Select(current, new[] { current, unsupported, supported, numeric });

            Assert.IsTrue(choice.HasValue);
            Assert.IsTrue(choice!.Value.UsedSibling);
            Assert.AreEqual("rtsp://good/live?playseek=1", choice.Value.CatchupTemplate,
                "explicitly unsupported siblings must not be chosen");
        }

        [TestMethod]
        public void Selector_KeepsLegacySiblingWhenAttributeIsUnknown()
        {
            var current = Make("live", "rtp://224.0.0.1:5000", "", null);
            var unknown = Make("legacy", "rtsp://legacy/live", "rtsp://legacy/live?playseek=1", null);

            var choice = ArchiveSourceSelector.Select(current, new[] { current, unknown });

            Assert.IsTrue(choice.HasValue && choice.Value.UsedSibling);
            Assert.AreEqual("rtsp://legacy/live?playseek=1", choice.Value.CatchupTemplate);
        }
    }
}
