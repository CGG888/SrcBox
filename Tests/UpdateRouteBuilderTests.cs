using System;
using System.Linq;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Download routes in the update window are built straight from the CDN list saved on the network
    /// settings page: each custom CDN becomes a "quick lane", and Auto walks official → lanes → direct.
    /// </summary>
    [TestClass]
    public class UpdateRouteBuilderTests
    {
        private const string Official = "https://github.com/CGG888/SrcBox/releases/download/v1.1.0/SrcBox_Setup_v1.1.0.exe";

        [TestMethod]
        public void Build_ListsAutoOfficialAndOneQuickLanePerCustomCdn()
        {
            var routes = UpdateRouteBuilder.Build(Official, new[] { "https://gh-proxy.org/", "not-a-url", "", "https://mirror.example/" });

            Assert.AreEqual(4, routes.Count);
            Assert.AreEqual(UpdateRouteKind.Auto, routes[0].Kind);
            Assert.AreEqual(UpdateRouteKind.Official, routes[1].Kind);
            Assert.AreEqual(UpdateRouteKind.QuickLane, routes[2].Kind);
            Assert.AreEqual(1, routes[2].LaneNumber);
            Assert.AreEqual("gh-proxy.org", routes[2].Host);
            Assert.AreEqual("https://gh-proxy.org", routes[2].Prefix);
            Assert.IsTrue(routes[2].DisplayName.Contains("gh-proxy.org"));
            Assert.AreEqual(2, routes[3].LaneNumber);
            Assert.AreEqual("mirror.example", routes[3].Host);
        }

        [TestMethod]
        public void Build_WithoutCustomCdn_StillOffersAutoAndOfficial()
        {
            var routes = UpdateRouteBuilder.Build(Official, null);
            Assert.AreEqual(2, routes.Count);
            Assert.AreEqual(UpdateRouteKind.Auto, routes[0].Kind);
            Assert.AreEqual(UpdateRouteKind.Official, routes[1].Kind);
        }

        [TestMethod]
        public void BuildSources_Auto_TriesOfficialThenLanesThenDirectOfficial()
        {
            var routes = UpdateRouteBuilder.Build(Official, new[] { "https://gh-proxy.org", "https://mirror.example" });
            var sources = UpdateRouteBuilder.BuildSources(routes[0], Official, routes);

            Assert.AreEqual(4, sources.Count);
            Assert.AreEqual(Official, sources[0].Url);
            Assert.IsFalse(sources[0].Direct);
            Assert.AreEqual("https://gh-proxy.org/" + Official, sources[1].Url);
            Assert.AreEqual("https://mirror.example/" + Official, sources[2].Url);
            Assert.AreEqual(Official, sources[3].Url);
            Assert.IsTrue(sources[3].Direct);
        }

        [TestMethod]
        public void BuildSources_Official_OnlyOfficialUrl()
        {
            var routes = UpdateRouteBuilder.Build(Official, new[] { "https://gh-proxy.org" });
            var sources = UpdateRouteBuilder.BuildSources(routes[1], Official, routes);

            Assert.AreEqual(1, sources.Count);
            Assert.AreEqual(Official, sources[0].Url);
            Assert.IsFalse(sources[0].Direct);
        }

        [TestMethod]
        public void BuildSources_QuickLane_UsesOnlyThatLane()
        {
            var routes = UpdateRouteBuilder.Build(Official, new[] { "https://gh-proxy.org", "https://mirror.example" });
            var lane = routes.First(r => r.Kind == UpdateRouteKind.QuickLane && r.LaneNumber == 2);
            var sources = UpdateRouteBuilder.BuildSources(lane, Official, routes);

            Assert.AreEqual(1, sources.Count);
            Assert.AreEqual("https://mirror.example/" + Official, sources[0].Url);
        }

        [TestMethod]
        public void BuildSources_NoOfficialUrl_ReturnsNothing()
        {
            var routes = UpdateRouteBuilder.Build("", new[] { "https://gh-proxy.org" });
            Assert.AreEqual(0, UpdateRouteBuilder.BuildSources(routes[0], "", routes).Count);
        }

        [DataTestMethod]
        [DataRow(null, "https://srcbox.top")]
        [DataRow("", "https://srcbox.top")]
        [DataRow("zh-CN", "https://srcbox.top")]
        [DataRow("zh-TW", "https://srcbox.top/zh-TW")]
        [DataRow("zh-HK", "https://srcbox.top/zh-TW")]
        [DataRow("en-US", "https://srcbox.top/en")]
        [DataRow("ru-RU", "https://srcbox.top/ru")]
        public void OfficialSiteLink_ResolvesPerLanguage(string? language, string expected)
        {
            Assert.AreEqual(expected, OfficialSiteLink.Resolve(language));
        }
    }
}
