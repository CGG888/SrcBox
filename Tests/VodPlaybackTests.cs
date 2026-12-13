using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Offline coverage for the VOD playback flow: resume store, smart-m3u8 extraction, and the
    /// coordinator's decision to play directly, extract a stream, fall back to another site, or open
    /// the player page in the browser. No network and no mpv are touched.
    /// </summary>
    [TestClass]
    public class VodPlaybackTests
    {
        static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "srcbox-vod-tests");

        [TestInitialize]
        public void Init()
        {
            Directory.CreateDirectory(TempRoot);
        }

        static string NewResumePath() => Path.Combine(TempRoot, "resume-" + Guid.NewGuid().ToString("N") + ".json");

        [TestMethod]
        public void ResumeStore_RoundTripsAndOverwritesSameEpisodeKey()
        {
            var path = NewResumePath();
            var store = new VodResumeStore(path);

            store.Save("site-a", "v1", "San Ti", 0, 2);
            store.Save("site-a", "v1", "San Ti", 0, 3);
            store.Save("site-b", "v2", "Fan Hua", 1, 1);

            store = new VodResumeStore(path);
            var entry = store.Find("site-a", "v1");
            Assert.IsNotNull(entry);
            Assert.AreEqual(3, entry.EpisodeIndex);
            Assert.AreEqual("San Ti", entry.Title);
            Assert.IsNotNull(store.Find("site-b", "v2"));

            store.Clear("site-a", "v1");
            Assert.IsNull(store.Find("site-a", "v1"));
            Assert.IsNotNull(store.Find("site-b", "v2"));
        }

        [TestMethod]
        public void Extractor_FindsPlainAndEscapedM3u8()
        {
            const string html = "<script>var u=\"https://cdn.example.com/a/b.m3u8?x=1\";</script>";

            Assert.AreEqual("https://cdn.example.com/a/b.m3u8?x=1", VodPlayUrlExtractor.ExtractFromHtml(html));
            Assert.AreEqual("https://cdn.example.com/c/d.m3u8",
                VodPlayUrlExtractor.ExtractFromHtml("var v='https:\\/\\/cdn.example.com\\/c\\/d.m3u8';"));
            Assert.AreEqual(string.Empty, VodPlayUrlExtractor.ExtractFromHtml("<html>nothing here</html>"));
            Assert.AreEqual(string.Empty, VodPlayUrlExtractor.ExtractFromHtml(null));
        }

        [TestMethod]
        public async Task Coordinator_PlaysDirectM3u8AndRemembersEpisode()
        {
            var path = NewResumePath();
            var settings = Settings(Site("a", primary: true));
            var aggregator = new VodAggregator(_ => new FakeProvider());
            var resume = new VodResumeStore(path);
            var coordinator = new VodPlaybackCoordinator(aggregator, resume, () => settings,
                _ => true, (_, __, ___) => Task.FromResult(string.Empty));

            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "San Ti",
                PlayUrl = "Ep1$https://cdn/a/1.m3u8#Ep2$https://cdn/a/2.m3u8"
            };
            var request = new VodPlaybackRequest(detail, Ref("a", primary: true), 0, 1, false);

            var result = await coordinator.PlayAsync(request);

            Assert.AreEqual(VodPlayOutcome.Direct, result.Outcome);
            Assert.AreEqual("https://cdn/a/2.m3u8", result.MediaUrl);
            Assert.AreEqual(1, result.EpisodeIndex);
            var saved = new VodResumeStore(path).Find("a", "v1");
            Assert.IsNotNull(saved);
            Assert.AreEqual(1, saved.EpisodeIndex);
        }

        [TestMethod]
        public async Task Coordinator_ExtractsStreamFromPlayerPage()
        {
            var settings = Settings(Site("a", primary: true));
            var aggregator = new VodAggregator(_ => new FakeProvider());
            string? askedFor = null;
            var coordinator = new VodPlaybackCoordinator(aggregator, new VodResumeStore(NewResumePath()),
                () => settings, _ => true,
                (page, _, __) => { askedFor = page; return Task.FromResult("https://cdn/extracted.m3u8"); });

            var detail = new VodItem { SiteId = "a", SiteName = "A", VodId = "v2", Title = "Fan Hua",
                PlayUrl = "Ep1$https://site/play/1" };
            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detail, Ref("a", primary: true), 0, 0, false));

            Assert.AreEqual("https://site/play/1", askedFor);
            Assert.AreEqual(VodPlayOutcome.Extracted, result.Outcome);
            Assert.AreEqual("https://cdn/extracted.m3u8", result.MediaUrl);
        }

        [TestMethod]
        public async Task Coordinator_OpensBrowserWhenPageHasNoStream()
        {
            var settings = Settings(Site("a", primary: true));
            var aggregator = new VodAggregator(_ => new FakeProvider());
            string? opened = null;
            var coordinator = new VodPlaybackCoordinator(aggregator, new VodResumeStore(NewResumePath()),
                () => settings, url => { opened = url; return true; },
                (_, __, ___) => Task.FromResult(string.Empty));

            var detail = new VodItem { SiteId = "a", SiteName = "A", VodId = "v3", Title = "Chang Man",
                PlayUrl = "Ep1$https://site/watch/3" };
            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detail, Ref("a", primary: true), 0, 0, false));

            Assert.AreEqual(VodPlayOutcome.BrowserOpened, result.Outcome);
            Assert.AreEqual("https://site/watch/3", opened);
            Assert.IsNull(result.MediaUrl);
        }

        [TestMethod]
        public async Task Coordinator_FallsBackToNextSiteWhenPreferredSiteLacksPlayUrl()
        {
            var settings = Settings(Site("a", primary: true), Site("b", primary: false));
            var refA = Ref("a", primary: true);
            var refB = Ref("b", primary: false);
            var detailA = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "San Ti",
                Sources = new[] { refA, refB }
            };
            var provider = new FakeProvider
            {
                DetailBySite = new Dictionary<string, VodItem?>
                {
                    ["b"] = new VodItem { SiteId = "b", SiteName = "B", VodId = "v1", Title = "San Ti",
                        PlayUrl = "Ep1$https://cdn/b/1.m3u8" }
                }
            };
            var aggregator = new VodAggregator(_ => provider);
            var coordinator = new VodPlaybackCoordinator(aggregator, new VodResumeStore(NewResumePath()),
                () => settings, _ => true, (_, __, ___) => Task.FromResult(string.Empty));

            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detailA, refA, 0, 0, false));

            Assert.AreEqual(VodPlayOutcome.Direct, result.Outcome);
            Assert.AreEqual("https://cdn/b/1.m3u8", result.MediaUrl);
            Assert.AreEqual(2, result.TriedSites);
        }

        [TestMethod]
        public async Task Coordinator_FailsWhenEverythingIsDisabled()
        {
            var settings = Settings();
            var aggregator = new VodAggregator(_ => new FakeProvider());
            var coordinator = new VodPlaybackCoordinator(aggregator, new VodResumeStore(NewResumePath()), () => settings);

            var detail = new VodItem { SiteId = "a", SiteName = "A", VodId = "v1", Title = "San Ti",
                PlayUrl = "Ep1$https://cdn/a/1.m3u8" };
            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detail, Ref("a", primary: true), 0, 0, false));

            Assert.AreEqual(VodPlayOutcome.Failed, result.Outcome);
            Assert.AreSame(detail, result.Detail);
        }

        [TestMethod]
        public void Detail_PlayKeepsAllSourcesForReopen()
        {
            var item = new VodItem
            {
                SiteId = "a",
                SiteName = "A",
                VodId = "v1",
                Title = "San Ti",
                PlayUrl = "Ep1$https://cdn/a/1.m3u8",
                SourceCount = 2,
                Sources = new List<VodSourceRef> { Ref("a", primary: true), Ref("b", primary: false) }
            };
            var vm = new VodDetailViewModel(
                item,
                new VodAggregator(_ => new FakeProvider()),
                new VodResumeStore(NewResumePath()));
            vm.Initialize();

            VodPlaybackRequest? captured = null;
            vm.PlayRequested += request => captured = request;
            vm.PlayCommand.Execute(null);

            Assert.IsNotNull(captured);
            Assert.AreEqual(2, captured!.Detail.Sources.Count, "reopening detail from the strip must still list every source");
            Assert.AreEqual(2, captured.Detail.SourceCount);
        }

        static VodSourceRef Ref(string siteId, bool primary) => new VodSourceRef
        {
            SiteId = siteId,
            SiteName = siteId.ToUpperInvariant(),
            VodId = "v1",
            DetailApiUrl = "https://api." + siteId + ".test/api.php/provide/vod",
            SiteOrder = primary ? 0 : 1,
            IsPrimarySite = primary
        };

        static VodSite Site(string id, bool primary) => new VodSite
        {
            Id = id,
            Name = id.ToUpperInvariant(),
            Api = "https://api." + id + ".test/api.php/provide/vod",
            Format = VodSiteFormat.Json,
            Enabled = true,
            Primary = primary,
            Order = primary ? 0 : 1
        };

        static VodSettings Settings(params VodSite[] sites) => new VodSettings
        {
            Enabled = true,
            PageSize = 20,
            TimeoutSeconds = 3,
            FallbackEnabled = true,
            Sites = sites.ToList()
        };

        sealed class FakeProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public IReadOnlyDictionary<string, VodItem?>? DetailBySite { get; set; }
            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeout, CancellationToken ct)
                => Task.FromResult<IReadOnlyList<VodItem>>(Array.Empty<VodItem>());
            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeout, CancellationToken ct)
            {
                if (DetailBySite != null && DetailBySite.TryGetValue(site.Id, out var item)) return Task.FromResult(item);
                return Task.FromResult<VodItem?>(null);
            }
        }
    }
}
