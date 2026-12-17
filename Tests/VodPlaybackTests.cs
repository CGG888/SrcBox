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
        public void ResumeStore_KeyedByTitleSoSwitchingSiteKeepsProgress()
        {
            var path = NewResumePath();
            var store = new VodResumeStore(path);

            store.Save("San Ti", "site-a", "A", "v1", "https://a/api?ac=detail", 0, 2, 600);
            // Same title, other site: must overwrite the same title key and keep the minute.
            store.Save("San Ti", "site-b", "B", "v9", "https://b/api?ac=detail", 0, 2, 640);

            store = new VodResumeStore(path);
            var entry = store.Find("san ti");
            Assert.IsNotNull(entry);
            Assert.AreEqual("site-b", entry.SiteId);
            Assert.AreEqual(2, entry.EpisodeIndex);
            Assert.AreEqual(640, entry.Seconds, 0.01);

            store.Clear("San Ti");
            Assert.IsNull(store.Find("San Ti"));
        }

        [TestMethod]
        public void ResumeStore_MigratesOldSiteKeysAndKeepsNewestEntry()
        {
            var path = NewResumePath();
            File.WriteAllText(path,
                "[{\"Key\":\"a|v1\",\"Title\":\"San Ti\",\"SiteId\":\"a\",\"VodId\":\"v1\",\"EpisodeIndex\":1,\"UpdatedAt\":\"2026-01-01T00:00:00.0000000Z\"}," +
                "{\"Key\":\"b|v2\",\"Title\":\"San Ti\",\"SiteId\":\"b\",\"VodId\":\"v2\",\"EpisodeIndex\":5,\"UpdatedAt\":\"2026-02-01T00:00:00.0000000Z\"}," +
                "{\"Key\":\"c|v3\",\"Title\":\"Other\",\"SiteId\":\"c\",\"VodId\":\"v3\",\"EpisodeIndex\":0,\"UpdatedAt\":\"2026-02-02T00:00:00.0000000Z\"}]");

            var store = new VodResumeStore(path);
            var all = store.All();

            Assert.AreEqual(2, all.Count);
            Assert.AreEqual("Other", all[0].Title);
            Assert.AreEqual("santi", all[1].Key);
            var entry = store.Find("San Ti");
            Assert.IsNotNull(entry);
            Assert.AreEqual(5, entry.EpisodeIndex, "the newest San Ti entry wins during migration");
            Assert.AreEqual("santi", entry.Key);
        }

        [TestMethod]
        public void ResumeStore_AllReturnsNewestFirst()
        {
            var path = NewResumePath();
            var store = new VodResumeStore(path);
            store.Save("First", "a", "A", "1", "", 0, 0, 0);
            store.Save("Second", "a", "A", "2", "", 0, 0, 0);

            var all = store.All();
            Assert.AreEqual("Second", all[0].Title);
            Assert.AreEqual("First", all[1].Title);
        }

        [TestMethod]
        public void ResumeStore_PersistsHistoryCardMetadata()
        {
            var path = NewResumePath();
            var store = new VodResumeStore(path);
            store.Save("漫长的季节", "a", "A", "1", "https://a/api?ac=detail", 0, 2, 125,
                "https://img/a.jpg", "2023", "电视剧", "全 12 集", "东北小城的故事。");

            var entry = new VodResumeStore(path).Find("漫长的季节");
            Assert.IsNotNull(entry);
            Assert.AreEqual("https://img/a.jpg", entry.PosterUrl);
            Assert.AreEqual("2023", entry.Year);
            Assert.AreEqual("电视剧", entry.TypeName);
            Assert.AreEqual("全 12 集", entry.Remarks);
            Assert.AreEqual("东北小城的故事。", entry.Description);
        }

        [TestMethod]
        public void Detail_ResumeFollowsTitleAcrossSites()
        {
            var path = NewResumePath();
            var resume = new VodResumeStore(path);
            // Saved while playing site B; the dialog opens an item whose own site is A.
            resume.Save("San Ti", "b", "B", "v9", "https://b/api?ac=detail", 0, 1, 630);

            var settings = Settings(Site("a", primary: true), Site("b", primary: false));
            var aggregator = new VodAggregator(_ => new FakeProvider());
            var item = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "San Ti",
                PlayUrl = "Ep1$https://cdn/a/1.m3u8#Ep2$https://cdn/a/2.m3u8#Ep3$https://cdn/a/3.m3u8",
                Sources = new[]
                {
                    new VodSourceRef { SiteId = "a", SiteName = "A", VodId = "v1", IsPrimarySite = true },
                    new VodSourceRef { SiteId = "b", SiteName = "B", VodId = "v9" }
                }
            };

            var vm = new VodDetailViewModel(item, aggregator, resume, () => settings);
            vm.Initialize();

            Assert.IsNotNull(vm.SelectedEpisode);
            Assert.AreEqual(1, vm.SelectedEpisode!.Index, "the saved episode must survive the site switch");
            Assert.IsTrue(vm.HasResumeHint, vm.ResumeHint);
            Assert.IsTrue(vm.ResumeHint.Contains("10:30"), vm.ResumeHint);
        }

        [TestMethod]
        public void Detail_OpensTheCurrentlyPlayingSource()
        {
            var settings = Settings(Site("a", primary: true), Site("b", primary: false));
            var item = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "San Ti",
                IsPrimarySite = true,
                Sources = new[]
                {
                    new VodSourceRef { SiteId = "a", SiteName = "A", VodId = "v1", IsPrimarySite = true },
                    new VodSourceRef { SiteId = "b", SiteName = "B", VodId = "v9" }
                }
            };

            var vm = new VodDetailViewModel(
                item,
                new VodAggregator(_ => new FakeProvider()),
                new VodResumeStore(NewResumePath()),
                () => settings,
                preferredSiteId: "b");
            vm.Initialize();

            Assert.IsNotNull(vm.SelectedSource);
            Assert.AreEqual("b", vm.SelectedSource!.Ref.SiteId);
            Assert.IsTrue(vm.SelectedSource.IsSelected);
            Assert.IsFalse(vm.Sources[0].IsSelected);
        }

        [TestMethod]
        public void ResumeStore_AllReturnsNewestFirst_AndHistoryViewUsesIt()
        {
            var path = NewResumePath();
            var store = new VodResumeStore(path);
            store.Save("Second", "a", "A", "2", "", 0, 3, 125);
            store.Save("First", "b", "B", "1", "", 0, 0, 0);

            var historyVm = NewHistoryDock();
            historyVm.ShowHistoryCommand.Execute(null);
            historyVm.SetHistory(store.All());

            Assert.AreEqual(2, historyVm.HistoryItems.Count);
            Assert.AreEqual("First", historyVm.HistoryItems[0].Title);
            Assert.AreEqual("第 4 集 · 02:05 · A", historyVm.HistoryItems[1].MetaLine);
            Assert.IsTrue(historyVm.StatusText.Contains("2"), historyVm.StatusText);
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
            var saved = new VodResumeStore(path).Find("San Ti");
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
        public async Task Coordinator_DefaultPlayerPageOpensSitePageWithoutExtracting()
        {
            var settings = Settings(Site("a", primary: true));
            settings.DefaultPlayMode = VodPlayMode.PlayerPage;
            var aggregator = new VodAggregator(_ => new FakeProvider());
            string? opened = null;
            var extractorCalls = 0;
            var coordinator = new VodPlaybackCoordinator(aggregator, new VodResumeStore(NewResumePath()),
                () => settings, url => { opened = url; return true; },
                (_, __, ___) => { extractorCalls++; return Task.FromResult("https://cdn/extracted.m3u8"); });

            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v4", Title = "San Ti",
                PlayUrl = "Ep1$https://site/play/4"
            };
            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detail, Ref("a", primary: true), 0, 0, false));

            Assert.AreEqual(VodPlayOutcome.BrowserOpened, result.Outcome);
            Assert.AreEqual("https://site/play/4", opened);
            Assert.IsNull(result.MediaUrl);
            Assert.AreEqual(0, extractorCalls, "default PlayerPage must not inspect or resolve media URLs");
        }

        [TestMethod]
        public async Task Coordinator_RejectsPlaybackWithoutConsent()
        {
            var settings = Settings(Site("a", primary: true));
            settings.LegalConsentVersion = 0;
            var aggregator = new VodAggregator(_ => new FakeProvider());
            var opened = false;
            var coordinator = new VodPlaybackCoordinator(aggregator, new VodResumeStore(NewResumePath()),
                () => settings, _ => { opened = true; return true; },
                (_, __, ___) => Task.FromResult("https://cdn/extracted.m3u8"));

            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v5", Title = "San Ti",
                PlayUrl = "Ep1$https://site/play/5"
            };
            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detail, Ref("a", primary: true), 0, 0, false));

            Assert.AreEqual(VodPlayOutcome.Failed, result.Outcome);
            Assert.IsFalse(opened);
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
            LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
            DefaultPlayMode = VodPlayMode.SmartM3u8,
            PageSize = 20,
            TimeoutSeconds = 3,
            FallbackEnabled = true,
            Sites = sites.ToList()
        };

        static VodDockViewModel NewHistoryDock()
        {
            var settings = Settings(Site("a", primary: true));
            var aggregator = new VodAggregator(_ => new FakeProvider());
            return new VodDockViewModel(() => settings, aggregator, TimeSpan.FromMilliseconds(1));
        }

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
