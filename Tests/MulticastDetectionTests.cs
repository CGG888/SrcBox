using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Issue #50: multicast detection used to accept only 239.x, so the common 233.x IPTV groups were
    /// treated as unicast and the multicast-specific handling (retry / network hint) never ran.
    /// </summary>
    [TestClass]
    public class MulticastDetectionTests
    {
        private readonly MainWindowSourceLoaderViewModel _loader = new();

        [TestMethod]
        public void IsMulticast_AcceptsTheWhole224To239Range()
        {
            Assert.IsTrue(_loader.IsMulticast("udp://233.50.201.118:5140"));
            Assert.IsTrue(_loader.IsMulticast("udp://239.0.0.1:1234"));
            Assert.IsTrue(_loader.IsMulticast("rtp://239.1.1.1:5000"));
            Assert.IsTrue(_loader.IsMulticast("rtp://233.5.5.5:5140"));
            Assert.IsTrue(_loader.IsMulticast("http://host/rtp/233.50.201.118:5140"));
            Assert.IsTrue(_loader.IsMulticast("http://host/udp/239.1.1.1:1234"));
            // The player-facing proxy host comes first and the multicast group sits in the path.
            Assert.IsTrue(_loader.IsMulticast(
                "http://192.168.88.254:8089/rtp/239.77.1.158:5146?fcc=183.59.168.166:8027&fcc-type=telecom"));
            Assert.IsTrue(_loader.IsMulticast("http://192.168.88.254:8089/rtp/233.50.201.118:5140"));
        }

        [TestMethod]
        public void IsMulticast_RejectsUnicastAndEmptyInput()
        {
            Assert.IsFalse(_loader.IsMulticast(""));
            Assert.IsFalse(_loader.IsMulticast(null!));
            Assert.IsFalse(_loader.IsMulticast("http://example.com/live.m3u8"));
            Assert.IsFalse(_loader.IsMulticast("udp://202.96.1.1:5140"));
            Assert.IsFalse(_loader.IsMulticast("rtsp://192.168.1.1/stream"));
            Assert.IsFalse(_loader.IsMulticast("udp://240.1.1.1:5140"));
            Assert.IsFalse(_loader.IsMulticast("http://192.168.88.254:8089/rtp/10.0.0.1:5146"));
        }
    }
}
