using Microsoft.VisualStudio.TestTools.UnitTesting;
using LibmpvIptvClient.Services.Vod;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodApiUrlTests
    {
        [TestMethod]
        public void ListUrl_UsesVideolist_SoLatestFeedKeepsPosters()
        {
            // `ac=list` drops vod_pic on several AppleCMS forks; the latest feed reuses this URL.
            var url = VodApiUrl.ListUrl("https://api.example.com/api.php/provide/vod?type=1", 2);

            StringAssert.Contains(url, "ac=videolist");
            StringAssert.Contains(url, "pg=2");
            StringAssert.Contains(url, "type=1");
        }

        [TestMethod]
        public void ListUrl_AppendsQueryToBareApiPath()
        {
            var url = VodApiUrl.ListUrl("https://api.example.com/api.php/provide/vod/", 1);

            StringAssert.Contains(url, "/api.php/provide/vod/?ac=videolist");
        }
    }
}
