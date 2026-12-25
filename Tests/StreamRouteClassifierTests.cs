using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class StreamRouteClassifierTests
    {
        [TestMethod]
        public void MulticastBlock_IsRecognisedFrom224Slash4AndIpv6Ff()
        {
            Assert.IsTrue(StreamRouteClassifier.IsMulticastAddress(System.Net.IPAddress.Parse("224.0.0.1")));
            Assert.IsTrue(StreamRouteClassifier.IsMulticastAddress(System.Net.IPAddress.Parse("239.255.0.10")));
            Assert.IsFalse(StreamRouteClassifier.IsMulticastAddress(System.Net.IPAddress.Parse("223.255.255.255")));
            Assert.IsFalse(StreamRouteClassifier.IsMulticastAddress(System.Net.IPAddress.Parse("240.0.0.1")));
            Assert.IsTrue(StreamRouteClassifier.IsMulticastAddress(System.Net.IPAddress.Parse("ff02::1")));
            Assert.IsFalse(StreamRouteClassifier.IsMulticastAddress(System.Net.IPAddress.Parse("2001:db8::1")));
        }

        [TestMethod]
        public void RtpAndUdp_ClassifyMulticastAndUnicastHosts()
        {
            var multicast = StreamRouteClassifier.Classify("rtp://239.1.2.3:5140/live");
            Assert.AreEqual(StreamRouteKind.MulticastUdp, multicast.Kind);
            Assert.IsTrue(multicast.IsMulticastAddress);
            Assert.IsTrue(multicast.IsMulticastRoute);

            var unicast = StreamRouteClassifier.Classify("udp://10.0.0.5:1234");
            Assert.AreEqual(StreamRouteKind.UnicastUdp, unicast.Kind);
            Assert.IsFalse(unicast.IsMulticastRoute);
        }

        [TestMethod]
        public void HttpRtspAndFile_ClassifyBySchemeAndExtension()
        {
            Assert.AreEqual(StreamRouteKind.Hls, StreamRouteClassifier.Classify("http://a.test/live/stream.m3u8?token=1").Kind);
            Assert.AreEqual(StreamRouteKind.Http, StreamRouteClassifier.Classify("http://a.test/live/stream.ts").Kind);
            Assert.AreEqual(StreamRouteKind.Rtsp, StreamRouteClassifier.Classify("rtsp://a.test/stream").Kind);
            Assert.AreEqual(StreamRouteKind.File, StreamRouteClassifier.Classify("file:///D:/video.ts").Kind);
        }

        [TestMethod]
        public void InvalidOrUnknownUrls_StayUnknownWithoutThrowing()
        {
            Assert.AreEqual(StreamRouteKind.Unknown, StreamRouteClassifier.Classify(null).Kind);
            Assert.AreEqual(StreamRouteKind.Unknown, StreamRouteClassifier.Classify("").Kind);
            Assert.AreEqual(StreamRouteKind.Unknown, StreamRouteClassifier.Classify("not a url").Kind);
            Assert.AreEqual(StreamRouteKind.Unknown, StreamRouteClassifier.Classify("srt://host:9000").Kind);
            Assert.AreEqual("invalid-url", StreamRouteClassifier.Classify("not a url").Reason);
            Assert.AreEqual("unsupported-scheme", StreamRouteClassifier.Classify("srt://host:9000").Reason);
        }
    }
}
