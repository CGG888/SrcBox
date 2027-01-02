using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Offline coverage for the Douban proxy presets/parsing, the aggregated category pages and the
    /// per-series category/search interaction in the dock view model.
    /// </summary>
    [TestClass]
    public class VodDoubanCategoryTests
    {
        [TestMethod]
        public void DataProxy_OnlyDirectAndCustomAreSupportedAndLegacyPresetsFallBackToDirect()
        {
            const string suggest = "https://movie.douban.com/j/subject_suggest?q=abc";
            Assert.AreEqual(suggest, DoubanProxyResolver.ResolveDataUrl(suggest, new VodSettings()));
            Assert.AreEqual(suggest,
                DoubanProxyResolver.ResolveDataUrl(suggest, new VodSettings { DoubanDataProxy = DoubanDataProxy.CorsProxyZwei }),
                "the old public proxy preset must no longer route through a third party");

            const string detail = "https://m.douban.com/rexxar/api/v2/subject/1";
            Assert.AreEqual(detail,
                DoubanProxyResolver.ResolveDataUrl(detail, new VodSettings { DoubanDataProxy = DoubanDataProxy.CmliusssTencent }));
            Assert.AreEqual(suggest,
                DoubanProxyResolver.ResolveDataUrl(suggest, new VodSettings { DoubanDataProxy = DoubanDataProxy.CmliusssAli }));

            var custom = new VodSettings
            {
                DoubanDataProxy = DoubanDataProxy.Custom,
                DoubanDataProxyUrl = "https://proxy.example/fetch?url={url}"
            };
            Assert.AreEqual(
                "https://proxy.example/fetch?url=" + Uri.EscapeDataString(suggest),
                DoubanProxyResolver.ResolveDataUrl(suggest, custom));
            custom.DoubanDataProxyUrl = "https://proxy.example/raw?u=";
            Assert.AreEqual(
                "https://proxy.example/raw?u=" + Uri.EscapeDataString(suggest),
                DoubanProxyResolver.ResolveDataUrl(suggest, custom));
        }

        [TestMethod]
        public void ImageProxy_OnlyDirectAndCustomAreSupportedAndSourceHostsStayUntouched()
        {
            const string image = "https://img2.doubanio.com/view/photo/a.jpg";
            Assert.AreEqual(image, DoubanProxyResolver.ResolveImageUrl(image, new VodSettings()));
            Assert.AreEqual(image,
                DoubanProxyResolver.ResolveImageUrl(image, new VodSettings { DoubanImageProxy = DoubanImageProxy.Img3 }),
                "legacy public image presets must not rewrite hosts any more");
            Assert.AreEqual(image,
                DoubanProxyResolver.ResolveImageUrl(image, new VodSettings { DoubanImageProxy = DoubanImageProxy.CmliusssTencent }));
            Assert.AreEqual("https://img2.doubanio.com/view/photo/a.jpg",
                DoubanProxyResolver.ResolveImageUrl("//img2.doubanio.com/view/photo/a.jpg", new VodSettings()));

            var custom = new VodSettings
            {
                DoubanImageProxy = DoubanImageProxy.Custom,
                DoubanImageProxyUrl = "https://imgproxy.example/?u={url}"
            };
            Assert.AreEqual("https://imgproxy.example/?u=" + Uri.EscapeDataString(image),
                DoubanProxyResolver.ResolveImageUrl(image, custom));
            Assert.AreEqual("https://cdn.source.example/a.jpg",
                DoubanProxyResolver.ResolveImageUrl("https://cdn.source.example/a.jpg", custom),
                "source-site posters must not be routed through the Douban image proxy");
        }

        [TestMethod]
        public void ProxyCustomUrl_ValidationAcceptsHttpTemplatesOnly()
        {
            Assert.IsFalse(DoubanProxyResolver.IsValidCustomProxyUrl(""));
            Assert.IsFalse(DoubanProxyResolver.IsValidCustomProxyUrl("not-a-url"));
            Assert.IsFalse(DoubanProxyResolver.IsValidCustomProxyUrl("ftp://proxy.example/x"));
            Assert.IsTrue(DoubanProxyResolver.IsValidCustomProxyUrl("https://proxy.example/?url={url}"));
            Assert.IsTrue(DoubanProxyResolver.IsValidCustomProxyUrl("http://proxy.example/"));
        }

        [TestMethod]
        public void VodSettings_RoundTripsDoubanProxyFieldsAndNormalizes()
        {
            var source = new VodSettings
            {
                DoubanDataProxy = DoubanDataProxy.Custom,
                DoubanDataProxyUrl = "  https://data.example/  ",
                DoubanImageProxy = DoubanImageProxy.Custom,
                DoubanImageProxyUrl = "  https://img.example/  "
            };
            var copy = JsonSerializer.Deserialize<VodSettings>(JsonSerializer.Serialize(source))!;
            Assert.AreEqual(DoubanDataProxy.Custom, copy.DoubanDataProxy);
            Assert.AreEqual(DoubanImageProxy.Custom, copy.DoubanImageProxy);
            Assert.AreEqual("https://data.example/", copy.Clone().DoubanDataProxyUrl.Trim());

            copy.DoubanDataProxy = DoubanDataProxy.CmliusssTencent;
            copy.DoubanImageProxy = DoubanImageProxy.CmliusssAli;
            copy.Normalize();
            Assert.AreEqual(DoubanDataProxy.Direct, copy.DoubanDataProxy, "legacy public presets normalize to direct");
            Assert.AreEqual(DoubanImageProxy.Direct, copy.DoubanImageProxy);

            copy.DoubanDataProxy = (DoubanDataProxy)99;
            copy.DoubanImageProxy = (DoubanImageProxy)99;
            copy.Normalize();
            Assert.AreEqual(DoubanDataProxy.Direct, copy.DoubanDataProxy);
            Assert.AreEqual(DoubanImageProxy.Direct, copy.DoubanImageProxy);
        }

        [TestMethod]
        public void SettingsVodViewModel_ValidatesAndRoundTripsCustomProxyUrls()
        {
            var settings = new VodSettings
            {
                DoubanDataProxy = DoubanDataProxy.Custom,
                DoubanDataProxyUrl = " https://data.example/?url={url} ",
                DoubanImageProxy = DoubanImageProxy.Custom,
                DoubanImageProxyUrl = " https://img.example/ "
            };
            var vm = new SettingsVodViewModel();
            vm.LoadFrom(settings);
            Assert.AreEqual(1, vm.DoubanDataProxyIndex, "the UI only exposes Direct (0) and Custom (1)");
            Assert.AreEqual(1, vm.DoubanImageProxyIndex);
            Assert.IsNull(vm.Validate());
            var saved = vm.BuildSaveConfig();
            Assert.AreEqual(DoubanDataProxy.Custom, saved.DoubanDataProxy);
            Assert.AreEqual("https://data.example/?url={url}", saved.DoubanDataProxyUrl);
            Assert.AreEqual(DoubanImageProxy.Custom, saved.DoubanImageProxy);
            Assert.AreEqual("https://img.example/", saved.DoubanImageProxyUrl);

            vm.DoubanDataProxyUrl = "bad";
            Assert.IsNotNull(vm.Validate());
            vm.DoubanDataProxyUrl = "https://ok.example/";
            Assert.IsNull(vm.Validate());
            vm.DoubanImageProxyUrl = "ftp://bad.example/";
            Assert.IsNotNull(vm.Validate());
        }

        [TestMethod]
        public void DoubanClient_ParsesSuggestionAndPicksClosestYear()
        {
            const string json = @"[
              {""id"":""1"",""title"":""漫长的季节"",""year"":""2023"",""type"":""tv"",""img"":""https://img.example/a.jpg""},
              {""id"":""2"",""title"":""漫长的季节"",""year"":""2024"",""type"":""tv"",""img"":""https://img.example/b.jpg""},
              {""id"":"""",""title"":""无效""}
            ]";
            var items = DoubanClient.ParseSuggestJson(json);
            Assert.AreEqual(2, items.Count);
            Assert.AreEqual("1", items[0].Id);
            Assert.AreEqual("tv", items[0].Type);

            var withYear = DoubanClient.PickBestSubject(items, "漫长的季节", "2024");
            Assert.AreEqual("2", withYear!.Id, "matching year must break the tie between prefix matches");
            var exact = DoubanClient.PickBestSubject(items, "漫长的季节", "2023");
            Assert.AreEqual("1", exact!.Id);
            Assert.IsNull(DoubanClient.PickBestSubject(items, "完全无关", "2023"));
        }

        [TestMethod]
        public void DoubanClient_MergesDetailFieldsAndFallsBackToSuggestion()
        {
            const string suggestJson = @"[{""id"":""42"",""title"":""漫长的季节"",""year"":""2023"",""type"":""tv"",""img"":""https://img.example/suggest.jpg""}]";
            var suggest = DoubanClient.PickBestSubject(DoubanClient.ParseSuggestJson(suggestJson), "漫长的季节", "2023")!;
            const string detail = @"{
              ""title"":""漫长的季节"",
              ""year"":""2023"",
              ""pic"":"""",
              ""cover_url"":""https://img.example/detail.jpg"",
              ""rating"":{""average"":9.4},
              ""genres"":[""剧情"",""悬疑""],
              ""countries"":[""中国大陆""],
              ""directors"":[{""name"":""辛爽""}],
              ""actors"":[{""name"":""范伟""},{""name"":""秦昊""}],
              ""intro"":""<p>东北小城的故事。</p>""
            }";
            var merged = DoubanClient.MergeDetailJson(suggest, detail);
            Assert.AreEqual("9.4", merged.Rating);
            Assert.AreEqual("剧情 / 悬疑", merged.Genres);
            Assert.AreEqual("中国大陆", merged.Area);
            Assert.AreEqual("辛爽", merged.Directors);
            Assert.AreEqual("范伟 / 秦昊", merged.Actors);
            Assert.AreEqual("东北小城的故事。", merged.Summary);
            Assert.AreEqual("https://img.example/detail.jpg", merged.Poster);
            Assert.AreEqual("tv", merged.Type);
        }

        [TestMethod]
        public void DoubanClient_ParsesRexxarSearchPayloadWithRating()
        {
            const string json = @"{""subjects"":{""items"":[{""target"":{""id"":""35588177"",""title"":""漫长的季节"",""year"":""2023"",""cover_url"":""https://img.example/p.jpg"",""rating"":{""value"":9.4,""count"":1211412},""card_subtitle"":""中国大陆 / 剧情 家庭 犯罪 / 辛爽 / 范伟 秦昊""}}]}}";
            var items = DoubanClient.ParseSearchJson(json);
            Assert.AreEqual(1, items.Count);
            Assert.AreEqual("35588177", items[0].Id);
            Assert.AreEqual("漫长的季节", items[0].Title);
            Assert.AreEqual("2023", items[0].Year);
            Assert.AreEqual("9.4", items[0].Rating);
            Assert.AreEqual("剧情 家庭 犯罪", items[0].Genres);
            Assert.AreEqual("https://img.example/p.jpg", items[0].Poster);
        }

        [TestMethod]
        public void DoubanClient_ParsesTop250Payload()
        {
            const string json = @"{""total"":250,""subject_collection_items"":[{""id"":""1292052"",""title"":""肖申克的救赎"",""rank"":1,""cover_url"":""https://img.example/s.jpg"",""rating"":{""value"":9.7,""count"":3000000},""card_subtitle"":""1994 / 美国 / 剧情 犯罪 / 弗兰克·德拉邦特 / 蒂姆·罗宾斯 摩根·弗里曼""}]}";
            var items = DoubanClient.ParseTop250Json(json);
            Assert.AreEqual(1, items.Count);
            Assert.AreEqual("1292052", items[0].Id);
            Assert.AreEqual("肖申克的救赎", items[0].Title);
            Assert.AreEqual("9.7", items[0].Rating);
            Assert.AreEqual(1, items[0].Rank);
            Assert.AreEqual("1994", items[0].Year);
            Assert.AreEqual("剧情 犯罪", items[0].Genres);
            Assert.AreEqual("美国", items[0].Area);
            Assert.AreEqual("https://img.example/s.jpg", items[0].Poster);
        }

        [TestMethod]
        public void CategoryCatalog_NormalizesSecondaryKeysAndDocumentary()
        {
            Assert.AreEqual("动作", VodCategoryCatalog.SecondaryKey("动作片"));
            Assert.AreEqual("科幻", VodCategoryCatalog.SecondaryKey("科幻片"));
            Assert.AreEqual("纪录", VodCategoryCatalog.SecondaryKey("记录"));
            Assert.AreEqual("国产", VodCategoryCatalog.SecondaryKey("大陆剧"));
            Assert.AreEqual("港台", VodCategoryCatalog.SecondaryKey("香港剧"));
            Assert.AreEqual("动作", VodCategoryCatalog.SecondaryKey("动作"));
            Assert.AreEqual(string.Empty, VodCategoryCatalog.SecondaryKey("电影"));
            Assert.AreEqual("documentary", VodCategoryCatalog.Classify("记录片"));
        }

        [TestMethod]
        public void CategoryCatalog_ClassifiesNamesAndParentFallback()
        {
            Assert.AreEqual("movie", VodCategoryCatalog.Classify("电影"));
            Assert.AreEqual("movie", VodCategoryCatalog.Classify("剧情片"));
            Assert.AreEqual("movie", VodCategoryCatalog.Classify("喜剧片"));
            Assert.AreEqual("tv", VodCategoryCatalog.Classify("电视剧"));
            Assert.AreEqual("tv", VodCategoryCatalog.Classify("连续剧"));
            Assert.AreEqual("anime", VodCategoryCatalog.Classify("动漫"));
            Assert.AreEqual("documentary", VodCategoryCatalog.Classify("纪录片"));
            Assert.AreEqual("variety", VodCategoryCatalog.Classify("综艺"));
            Assert.AreEqual("short", VodCategoryCatalog.Classify("短剧"));
            Assert.AreEqual(string.Empty, VodCategoryCatalog.Classify("未分类"));
        }

        [TestMethod]
        public void CategoryParsers_ReadJsonAndXmlClassLists()
        {
            var jsonSite = Site("j", "https://j.example/class");
            var json = AppleCmsJsonParser.ParseCategories(
                @"{""class"":[{""type_id"":1,""type_name"":""电影""},{""type_id"":2,""type_name"":""动作片"",""type_pid"":1}]}",
                jsonSite);
            Assert.AreEqual(2, json.Count);
            Assert.AreEqual("1", json[0].Id);
            Assert.AreEqual("1", json[1].ParentId);
            Assert.AreEqual("j", json[1].SiteId);

            var xmlSite = Site("x", "https://x.example/class");
            var xml = AppleCmsXmlParser.ParseCategories(
                @"<rss><class><ty id=""1"">电影</ty><ty id=""2"" pid=""1"">动作片</ty></class></rss>",
                xmlSite);
            Assert.AreEqual(2, xml.Count);
            Assert.AreEqual("电影", xml[0].Name);
            Assert.AreEqual("1", xml[1].ParentId);
        }

        [TestMethod]
        public async Task Aggregator_LoadsCategoryPagesMapsCanonicalAndHonorsOnlyPrimary()
        {
            var a = Site("a", "https://a.example/cat", primary: true);
            var b = Site("b", "https://b.example/cat");
            var settings = Settings(a, b);
            var provider = new CategoryProvider
            {
                Categories = site => site.Id == "a"
                    ? new[]
                    {
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1a", Name = "电影", Order = 0 },
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "2a", Name = "连续剧", Order = 1 }
                    }
                    : new[]
                    {
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1b", Name = "影迷", ParentId = "root", Order = 1 },
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "root", Name = "电影", Order = 0 }
                    },
                Items = (site, categoryId, page) => new[] { Item(site, categoryId + "-" + page, "三体", "2023", site.Order) }
            };
            var aggregator = new VodAggregator(_ => provider);

            var first = await aggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
            Assert.AreEqual(1, first.Items.Count);
            Assert.AreEqual(2, first.Items[0].SourceCount);
            Assert.AreEqual(2, first.Statuses.Count);
            Assert.IsTrue(first.Statuses.All(s => s.Ok));
            Assert.IsTrue(first.HasMore);
            Assert.IsTrue(provider.CategoryCalls.Any(c => c.SiteId == "a" && c.CategoryId == "1a" && c.Page == 1));
            Assert.IsTrue(provider.CategoryCalls.Any(c => c.SiteId == "b" && c.CategoryId == "root" && c.Page == 1));
            Assert.AreEqual(1, provider.CategoryListCalls.Count(s => s == "a"));

            var secondPage = await aggregator.LoadCategoryAsync(settings, "movie", 2, CancellationToken.None);
            Assert.IsTrue(secondPage.HasMore);
            Assert.AreEqual(1, provider.CategoryListCalls.Count(s => s == "b"),
                "site category lists must be cached across pages");

            settings.OnlyPrimary = true;
            var primaryOnly = await aggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
            Assert.AreEqual(1, primaryOnly.Statuses.Count);
            Assert.AreEqual("a", primaryOnly.Statuses[0].SiteId);
            Assert.AreEqual(1, primaryOnly.Items[0].SourceCount);

            var atLastPage = await aggregator.LoadCategoryAsync(settings, "movie", VodAggregator.MaxPage, CancellationToken.None);
            Assert.IsFalse(atLastPage.HasMore, "MaxPage is the hard page cap");
        }

        [TestMethod]
        public async Task Aggregator_CategoryKeepsWorkingWhenOneSiteFails()
        {
            var ok = Site("ok", "https://ok.example/cat", primary: true);
            var bad = Site("bad", "https://bad.example/cat");
            var settings = Settings(ok, bad);
            var provider = new CategoryProvider
            {
                Categories = site => new[]
                {
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电视剧", Order = 0 }
                },
                Items = (site, categoryId, page) =>
                {
                    if (site.Id == "bad")
                        throw new System.Net.Http.HttpRequestException("denied", null, System.Net.HttpStatusCode.Forbidden);
                    return new[] { Item(site, "1", "狂飙", "2023", 0) };
                }
            };
            var result = await new VodAggregator(_ => provider).LoadCategoryAsync(settings, "tv", 1, CancellationToken.None);
            Assert.AreEqual(1, result.Items.Count);
            Assert.IsTrue(result.Statuses.Single(s => s.SiteId == "ok").Ok);
            var failed = result.Statuses.Single(s => s.SiteId == "bad");
            Assert.IsFalse(failed.Ok);
            StringAssert.Contains(failed.Message, "http 403");
        }

        [TestMethod]
        public async Task Aggregator_SecondaryCategoryCollectsChipsAndFiltersByGenre()
        {
            var a = Site("a", "https://a.example/cat", primary: true);
            var b = Site("b", "https://b.example/cat");
            var settings = Settings(a, b);
            var provider = new CategoryProvider
            {
                Categories = site => site.Id == "a"
                    ? new[]
                    {
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 },
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "2", Name = "动作片", ParentId = "1", Order = 1 },
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "3", Name = "喜剧片", ParentId = "1", Order = 2 }
                    }
                    : new[]
                    {
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "4", Name = "动作片", Order = 0 },
                        new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "5", Name = "剧情片", Order = 1 }
                    },
                Items = (site, categoryId, page) => new[]
                {
                    Item(site, categoryId + "-" + page, categoryId == "2" || categoryId == "4" ? "动作片" : "其他", "2023", site.Order)
                }
            };
            var aggregator = new VodAggregator(_ => provider);

            var all = await aggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
            Assert.IsFalse(all.SubCategories.Any(s => s.Key == "电影"), "root names must not become secondary chips");
            Assert.IsTrue(all.SubCategories.Any(s => s.Key == "动作"));
            Assert.IsTrue(all.SubCategories.Any(s => s.Key == "喜剧"));
            Assert.IsTrue(all.SubCategories.Any(s => s.Key == "剧情"));

            provider.CategoryCalls.Clear();
            var action = await aggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None, "动作");
            Assert.AreEqual(1, action.Items.Count);
            Assert.AreEqual(2, action.Items[0].SourceCount);
            Assert.IsTrue(action.Items.All(i => i.Title == "动作片"));
            Assert.IsTrue(provider.CategoryCalls.All(c => c.CategoryId == "2" || c.CategoryId == "4"),
                "the secondary chip must map each site to its genre category");
        }

        [TestMethod]
        public async Task Dock_Top250CategoryLoadsDoubanCardsWithRatings()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[] { new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 } },
                Items = (s, categoryId, page) => Array.Empty<VodItem>()
            };
            var douban = new FixedDouban(
                new DoubanSubject { Id = "1", Title = "无关", Rating = "8.0" },
                new[]
                {
                    new DoubanSubject { Id = "1292052", Title = "肖申克的救赎", Year = "1994", Rating = "9.7", Rank = 1, Genres = "剧情 犯罪" },
                    new DoubanSubject { Id = "1291546", Title = "霸王别姬", Year = "1993", Rating = "9.6", Rank = 2, Genres = "剧情 爱情" }
                });
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), douban);
            vm.OpenDrawerCommand.Execute(null);
            vm.ShowCategoryCommand.Execute(null);
            vm.SelectCategoryCommand.Execute(VodCategoryCatalog.RankingKey);
            await WaitUntilAsync(() => vm.IsCategoryView && vm.Cards.Count == 2 && !vm.IsSearching);

            Assert.AreEqual("9.7", vm.Cards[0].RatingText);
            Assert.IsTrue(vm.Cards[0].HasRating);
            Assert.AreEqual("TOP250", vm.Cards[0].SourceCountText);
            StringAssert.Contains(vm.Cards[0].MetaLine, "1994");
            Assert.AreEqual(VodCategoryCatalog.RankingKey, vm.SelectedCategoryKey);
            Assert.AreEqual(VodCategoryCatalog.DoubanTop250Key, vm.SelectedSecondaryKey);
            Assert.IsTrue(vm.HasSecondaryOptions);
            Assert.AreEqual(DoubanRankingCatalog.All.Count, vm.SecondaryOptions.Count);
            Assert.AreEqual(VodCategoryCatalog.DoubanTop250Key, vm.SecondaryOptions[0].Key);
            Assert.IsTrue(vm.CategoryOptions.Any(o => o.Key == VodCategoryCatalog.RankingKey));
            Assert.IsFalse(vm.CategoryOptions.Any(o => o.Key == VodCategoryCatalog.DoubanTop250Key),
                "Douban Top 250 is a second-level entry under the ranking tab");
        }

        [TestMethod]
        public async Task Dock_Top250CardOpensSearchInsteadOfPlayingAutomatically()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[] { new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 } },
                SearchItemsByPage = (s, keyword, page) => page == 1
                    ? new[] { Item(s, "movie-1", "肖申克的救赎", "1994", 0) }
                    : Array.Empty<VodItem>()
            };
            var douban = new FixedDouban(
                new DoubanSubject { Id = "1", Title = "无关", Rating = "8.0" },
                new[] { new DoubanSubject { Id = "1292052", Title = "肖申克的救赎", Year = "1994", Rating = "9.7", Rank = 1 } });
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), douban);
            var autoOpenedDetail = false;
            vm.OpenDetailRequested += _ => autoOpenedDetail = true;

            vm.OpenDrawerCommand.Execute(null);
            vm.ShowCategoryCommand.Execute(null);
            vm.SelectCategoryCommand.Execute(VodCategoryCatalog.RankingKey);
            await WaitUntilAsync(() => vm.IsCategoryView && vm.Cards.Count == 1 && !vm.IsSearching);

            vm.OpenCardCommand.Execute(vm.Cards[0]);
            await WaitUntilAsync(() => vm.IsSearchView && provider.SearchCalls > 0 && !vm.IsSearching);

            Assert.IsFalse(autoOpenedDetail, "TOP250 must never open a playable result on its own");
            Assert.IsTrue(vm.IsSearchView);
            Assert.AreEqual("肖申克的救赎", vm.SearchText);
        }

        [TestMethod]
        public void Dock_CategoryTabsOrderMatchesRequestedLayout()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider();
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), new NullDouban());

            Assert.AreEqual(
                "movie,tv,variety,anime,documentary,short,ranking",
                string.Join(",", vm.CategoryOptions.Select(o => o.Key)));

            vm.SelectCategoryCommand.Execute(VodCategoryCatalog.RankingKey);
            Assert.AreEqual(VodCategoryCatalog.RankingKey, vm.SelectedCategoryKey);
            Assert.AreEqual(VodCategoryCatalog.DoubanTop250Key, vm.SelectedSecondaryKey);
            Assert.IsTrue(vm.HasSecondaryOptions);
            Assert.AreEqual(DoubanRankingCatalog.All.Count, vm.SecondaryOptions.Count);
            Assert.AreEqual(VodCategoryCatalog.DoubanTop250Key, vm.SecondaryOptions[0].Key);
            Assert.AreEqual("豆瓣电影 Top250", vm.SecondaryOptions[0].Name);
            CollectionAssert.AreEqual(
                DoubanRankingCatalog.All.Select(r => r.Key).ToArray(),
                vm.SecondaryOptions.Select(o => o.Key).ToArray());
        }

        [TestMethod]
        public async Task Dock_RankingCategoryLoadsEveryDoubanListAndSwitchesBetweenThem()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[] { new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 } },
                Items = (s, categoryId, page) => Array.Empty<VodItem>()
            };
            var douban = new FixedDouban(new DoubanSubject { Id = "1", Title = "无关", Rating = "8.0" });
            douban.Rankings[DoubanRankingCatalog.Top250Key] = new[]
            {
                new DoubanSubject { Id = "1292052", Title = "肖申克的救赎", Year = "1994", Rating = "9.7", Rank = 1 }
            };
            douban.Rankings["douban_tv_domestic"] = new[]
            {
                new DoubanSubject { Id = "35267208", Title = "繁花", Year = "2023", Rating = "8.7", Rank = 1, Genres = "剧情" }
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), douban);
            vm.OpenDrawerCommand.Execute(null);
            vm.ShowCategoryCommand.Execute(null);
            vm.SelectCategoryCommand.Execute(VodCategoryCatalog.RankingKey);
            await WaitUntilAsync(() => vm.IsCategoryView && vm.Cards.Count == 1 && !vm.IsSearching);
            Assert.AreEqual("肖申克的救赎", vm.Cards[0].Title);
            Assert.AreEqual("TOP250", vm.Cards[0].SourceCountText);
            Assert.AreEqual(DoubanRankingCatalog.Top250Key, douban.RankingCalls.Last());
            Assert.IsTrue(vm.IsRankingCategory);
            Assert.IsFalse(vm.ShowFilterBar, "rankings are fixed Douban lists, filters do not apply");

            vm.SelectSecondaryCommand.Execute("douban_tv_domestic");
            await WaitUntilAsync(() => vm.IsCategoryView && vm.Cards.Count == 1 && vm.Cards[0].Title == "繁花" && !vm.IsSearching);
            Assert.AreEqual("douban_tv_domestic", douban.RankingCalls.Last());
            Assert.AreEqual("豆瓣", vm.Cards[0].SourceCountText);
            StringAssert.Contains(vm.StatusText, "近期热门国产剧");
            Assert.AreEqual("douban_tv_domestic", vm.SelectedSecondaryKey);
        }

        [TestMethod]
        public async Task Dock_RegionAndGenreFiltersApplyToSearchAndCategoryPages()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[] { new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 } },
                Items = (s, categoryId, page) => new[]
                {
                    new VodItem { SiteId = s.Id, SiteName = s.Name, SiteOrder = 0, IsPrimarySite = true, Format = VodSiteFormat.Json, VodId = "cn", Title = "国产动作片", Year = "2024", TypeName = "动作 / 犯罪", CategoryName = "动作片", Area = "中国大陆" },
                    new VodItem { SiteId = s.Id, SiteName = s.Name, SiteOrder = 0, IsPrimarySite = true, Format = VodSiteFormat.Json, VodId = "us", Title = "美国科幻片", Year = "2024", TypeName = "科幻", CategoryName = "科幻片", Area = "美国" }
                },
                SearchItemsByPage = (s, keyword, page) => new[]
                {
                    new VodItem { SiteId = s.Id, SiteName = s.Name, SiteOrder = 0, IsPrimarySite = true, Format = VodSiteFormat.Json, VodId = "cn", Title = "国产动作片", Year = "2024", TypeName = "动作 / 犯罪", CategoryName = "动作片", Area = "中国大陆" },
                    new VodItem { SiteId = s.Id, SiteName = s.Name, SiteOrder = 0, IsPrimarySite = true, Format = VodSiteFormat.Json, VodId = "us", Title = "美国科幻片", Year = "2024", TypeName = "科幻", CategoryName = "科幻片", Area = "美国" }
                }
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), new NullDouban());
            Assert.IsTrue(vm.RegionOptionTexts.Count > 1);
            Assert.IsTrue(vm.GenreOptionTexts.Count > 1);

            vm.SearchText = "片";
            await vm.SearchNowAsync();
            await WaitUntilAsync(() => vm.Cards.Count == 2 && !vm.IsSearching);

            var regionIndex = vm.RegionOptionTexts.ToList().IndexOf("美国");
            Assert.IsTrue(regionIndex > 0);
            vm.RegionIndex = regionIndex;
            await WaitUntilAsync(() => vm.Cards.Count == 1 && vm.Cards[0].Title == "美国科幻片" && !vm.IsSearching);

            var genreIndex = vm.GenreOptionTexts.ToList().IndexOf("动作");
            Assert.IsTrue(genreIndex > 0);
            vm.GenreIndex = genreIndex;
            await WaitUntilAsync(() => vm.Cards.Count == 0 && vm.HasSearched && !vm.IsSearching);

            vm.RegionIndex = 0;
            await WaitUntilAsync(() => vm.Cards.Count == 1 && vm.Cards[0].Title == "国产动作片" && !vm.IsSearching);

            vm.OpenDrawerCommand.Execute(null);
            vm.ShowCategoryCommand.Execute(null);
            await WaitUntilAsync(() => vm.IsCategoryView && vm.Cards.Count == 1 && vm.Cards[0].Title == "国产动作片" && !vm.IsSearching);
        }

        [TestMethod]
        public async Task Dock_SearchLoadMoreAppendsNextPagesAndStopsAtEnd()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                SearchItemsByPage = (s, keyword, page) => page switch
                {
                    1 => new[] { Item(s, "p1", "第一页影片", "2024", 0) },
                    2 => new[] { Item(s, "p2", "第二页影片", "2024", 0) },
                    _ => Array.Empty<VodItem>()
                }
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), new NullDouban());

            vm.SearchText = "测试";
            await vm.SearchNowAsync();
            await WaitUntilAsync(() => vm.Cards.Count == 1 && !vm.IsSearching);
            Assert.IsTrue(vm.CanLoadMore);
            Assert.IsTrue(vm.LoadMoreCommand.CanExecute(null));

            vm.LoadMoreCommand.Execute(null);
            await WaitUntilAsync(() => vm.Cards.Count == 2 && !vm.IsSearching);
            Assert.IsTrue(vm.CanLoadMore);
            Assert.IsTrue(vm.LoadMoreCommand.CanExecute(null));
            Assert.IsFalse(vm.Cards.Any(c => c.Title == "第一页影片" && c.Item.VodId == "p2"));

            vm.LoadMoreCommand.Execute(null);
            await WaitUntilAsync(() => provider.SearchPages.Contains(3) && !vm.IsSearching);
            Assert.AreEqual(2, vm.Cards.Count);
            Assert.IsFalse(vm.CanLoadMore);
            Assert.IsFalse(vm.LoadMoreCommand.CanExecute(null));
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, provider.SearchPages);
            StringAssert.Contains(vm.StatusText, "2");
        }

        [TestMethod]
        public async Task Dock_CategoryLoadMoreAppendsNextPagesAndStopsAtEnd()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[]
                {
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 }
                },
                Items = (s, categoryId, page) => page switch
                {
                    1 => new[] { Item(s, "c1", "分类第一页", "2024", 0) },
                    2 => new[] { Item(s, "c2", "分类第二页", "2024", 0) },
                    _ => Array.Empty<VodItem>()
                }
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), new NullDouban());

            vm.OpenDrawerCommand.Execute(null);
            vm.ShowCategoryCommand.Execute(null);
            await WaitUntilAsync(() => vm.IsCategoryView && vm.Cards.Count == 1 && !vm.IsSearching);
            Assert.IsTrue(vm.CanLoadMore);

            vm.LoadMoreCommand.Execute(null);
            await WaitUntilAsync(() => vm.Cards.Count == 2 && !vm.IsSearching);
            Assert.IsTrue(vm.CanLoadMore);
            CollectionAssert.AreEqual(new[] { "分类第一页", "分类第二页" }, vm.Cards.Select(c => c.Title).ToArray());

            vm.LoadMoreCommand.Execute(null);
            await WaitUntilAsync(() => provider.CategoryCalls.Any(c => c.Page == 3) && !vm.IsSearching);
            Assert.AreEqual(2, vm.Cards.Count);
            Assert.IsFalse(vm.CanLoadMore);
            StringAssert.Contains(vm.StatusText, "2");
        }

        [TestMethod]
        public async Task Dock_CategoryPaginationNavigatesPagesAndPreservesCardsAtEnd()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[]
                {
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 }
                },
                Items = (s, categoryId, page) => page switch
                {
                    1 => new[] { Item(s, "c1", "第一页电影", "2024", 0) },
                    2 => new[] { Item(s, "c2", "第二页电影", "2024", 0) },
                    _ => Array.Empty<VodItem>()
                }
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), new NullDouban());

            vm.OpenDrawerCommand.Execute(null);
            vm.ShowCategoryCommand.Execute(null);
            await WaitUntilAsync(() => vm.IsCategoryView && vm.Cards.Count == 1 && !vm.IsSearching);
            Assert.AreEqual(1, vm.CurrentPage);
            Assert.IsTrue(vm.ShowPagination);
            Assert.IsFalse(vm.CanGoPrevPage);
            Assert.IsTrue(vm.CanGoNextPage);

            vm.NextPageCommand.Execute(null);
            await WaitUntilAsync(() => vm.CurrentPage == 2 && !vm.IsSearching);
            CollectionAssert.AreEqual(new[] { "第二页电影" }, vm.Cards.Select(c => c.Title).ToArray());
            Assert.IsTrue(vm.CanGoPrevPage);
            Assert.IsTrue(vm.CanGoNextPage);

            // Stepping past the last page keeps page 2 visible and disables Next.
            vm.NextPageCommand.Execute(null);
            await WaitUntilAsync(() => provider.CategoryCalls.Any(c => c.Page == 3) && !vm.IsSearching);
            Assert.AreEqual(2, vm.CurrentPage);
            CollectionAssert.AreEqual(new[] { "第二页电影" }, vm.Cards.Select(c => c.Title).ToArray());
            Assert.IsFalse(vm.CanGoNextPage);

            vm.PrevPageCommand.Execute(null);
            await WaitUntilAsync(() => vm.CurrentPage == 1 && !vm.IsSearching);
            CollectionAssert.AreEqual(new[] { "第一页电影" }, vm.Cards.Select(c => c.Title).ToArray());
            Assert.IsFalse(vm.CanGoPrevPage);
            Assert.IsTrue(vm.CanGoNextPage);
        }

        [TestMethod]
        public async Task Dock_SearchPaginationNavigatesPagesAndFirstPage()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                SearchItemsByPage = (s, keyword, page) => page switch
                {
                    1 => new[] { Item(s, "s1", "搜索第一页", "2024", 0) },
                    2 => new[] { Item(s, "s2", "搜索第二页", "2024", 0) },
                    3 => new[] { Item(s, "s3", "搜索第三页", "2024", 0) },
                    _ => Array.Empty<VodItem>()
                }
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), new NullDouban());

            vm.SearchText = "测试";
            await vm.SearchNowAsync();
            await WaitUntilAsync(() => vm.Cards.Count == 1 && !vm.IsSearching);
            Assert.AreEqual(1, vm.CurrentPage);
            Assert.IsFalse(vm.CanGoPrevPage);
            Assert.IsTrue(vm.CanGoNextPage);

            vm.NextPageCommand.Execute(null);
            await WaitUntilAsync(() => vm.CurrentPage == 2 && !vm.IsSearching);
            CollectionAssert.AreEqual(new[] { "搜索第二页" }, vm.Cards.Select(c => c.Title).ToArray());

            vm.NextPageCommand.Execute(null);
            await WaitUntilAsync(() => vm.CurrentPage == 3 && !vm.IsSearching);
            CollectionAssert.AreEqual(new[] { "搜索第三页" }, vm.Cards.Select(c => c.Title).ToArray());

            vm.FirstPageCommand.Execute(null);
            await WaitUntilAsync(() => vm.CurrentPage == 1 && !vm.IsSearching);
            CollectionAssert.AreEqual(new[] { "搜索第一页" }, vm.Cards.Select(c => c.Title).ToArray());
            Assert.IsFalse(vm.CanGoPrevPage);
        }

        [TestMethod]
        public async Task Dock_SearchPaginationBeyondLastPageKeepsCurrentCards()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                SearchItemsByPage = (s, keyword, page) => page == 1
                    ? new[] { Item(s, "s1", "唯一一页", "2024", 0) }
                    : Array.Empty<VodItem>()
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), new NullDouban());

            vm.SearchText = "测试";
            await vm.SearchNowAsync();
            await WaitUntilAsync(() => vm.Cards.Count == 1 && !vm.IsSearching);
            Assert.AreEqual(1, vm.CurrentPage);
            Assert.IsTrue(vm.CanGoNextPage);

            vm.NextPageCommand.Execute(null);
            await WaitUntilAsync(() => !vm.IsSearching);
            Assert.AreEqual(1, vm.CurrentPage, "a failed page probe must not advance the displayed page");
            CollectionAssert.AreEqual(new[] { "唯一一页" }, vm.Cards.Select(c => c.Title).ToArray());
            Assert.IsFalse(vm.CanGoNextPage);
        }

        [TestMethod]
        public async Task Aggregator_MultiSiteCategoryKeepsFullPerSitePageWithoutTruncation()
        {
            var a = Site("a", "https://a.example/cat", primary: true);
            var b = Site("b", "https://b.example/cat", primary: false);
            var settings = Settings(a, b);
            settings.PageSize = 20;
            var provider = new CategoryProvider
            {
                Categories = site => new[] { new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 } },
                Items = (site, _, page) => Enumerable.Range(1, 20)
                    .Select(i => Item(site, $"{site.Id}-{page}-{i}", $"{site.Id}-影片-{page}-{i}", "2024", site.Order))
                    .ToArray()
            };
            var aggregator = new VodAggregator(_ => provider);
            var result = await aggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
            Assert.AreEqual(40, result.Items.Count, "two sites returning 20 distinct titles each must not be truncated to 20");
        }

        [TestMethod]
        public void Dock_ViewAndCategoryChangesRequestScrollReset()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[]
                {
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 },
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "2", Name = "电视剧", Order = 0 }
                }
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), new NullDouban());
            var resets = 0;
            vm.ScrollResetRequested += () => resets++;

            vm.OpenDrawerCommand.Execute(null);
            var afterOpen = resets;
            vm.ShowCategoryCommand.Execute(null);
            Assert.IsTrue(resets > afterOpen, "view switch must reset scroll");

            var afterShow = resets;
            vm.SelectCategoryCommand.Execute("tv");
            Assert.IsTrue(resets > afterShow, "category switch must reset scroll");

            var afterCategory = resets;
            vm.ShowHistoryCommand.Execute(null);
            Assert.IsTrue(resets > afterCategory, "history switch must reset scroll");

            var afterHistory = resets;
            vm.ShowSearchCommand.Execute(null);
            Assert.IsTrue(resets > afterHistory, "search switch must reset scroll");
        }

        [TestMethod]
        public async Task Dock_CategoryReopenWithStaleSearchTextLoadsCategoryAgain()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[] { new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 } },
                Items = (s, categoryId, page) => new[] { Item(s, categoryId, "分类片", "2023", 0) }
            };
            // Keep the debounce long so the pending text search cannot race the category switch.
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromSeconds(5), new NullDouban());

            vm.OpenDrawerCommand.Execute(null);
            vm.SearchText = "旧关键词";
            vm.ShowCategoryCommand.Execute(null);
            await WaitUntilAsync(() => vm.IsCategoryView && provider.CategoryCalls.Count >= 1 && vm.Cards.Count == 1 && !vm.IsSearching);
            Assert.IsTrue(vm.IsCategoryView);
            Assert.AreEqual(0, provider.SearchCalls, "category pages must use LoadCategoryAsync, not SearchAsync");

            vm.ResourceCommand.Execute(null);
            Assert.IsFalse(vm.IsExpanded);
            vm.ResourceCommand.Execute(null);
            Assert.IsTrue(vm.IsExpanded);
            // A reopened category may be served from the aggregator's short list cache, so the
            // provider is not required to be called again; the view must still show category cards.
            await WaitUntilAsync(() => vm.Cards.Count == 1 && !vm.IsSearching);

            Assert.IsTrue(vm.IsCategoryView);
            Assert.AreEqual("分类片", vm.Cards[0].Title);
            Assert.AreEqual(0, provider.SearchCalls, "reopening in category view must not fall back to text search");
        }

        [TestMethod]
        public async Task Dock_CategoryRefreshReloadsFirstPageAndKeepsSelection()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                Categories = _ => new[] { new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 } },
                Items = (s, categoryId, page) => new[] { Item(s, categoryId + "-" + page, "分类片", "2023", 0) }
            };
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromSeconds(5), new NullDouban());
            vm.ShowCategoryCommand.Execute(null);
            await WaitUntilAsync(() => provider.CategoryCalls.Count >= 1 && vm.Cards.Count == 1 && !vm.IsSearching);
            var callsBefore = provider.CategoryCalls.Count;
            var resets = 0;
            vm.ScrollResetRequested += () => resets++;
            StringAssert.Contains(vm.RefreshTooltip, "分类");

            vm.RefreshCommand.Execute(null);

            // The refresh may complete synchronously on a fast runner; wait for the rerun.
            await WaitUntilAsync(() => !vm.IsRefreshing && provider.CategoryCalls.Count > callsBefore);
            Assert.IsTrue(vm.IsCategoryView);
            Assert.AreEqual(0, provider.SearchCalls, "category refresh must not fall through to a text search");
            var last = provider.CategoryCalls.Last();
            Assert.AreEqual(1, last.Page, "category refresh must reload from the first page");
            Assert.AreEqual("movie", vm.SelectedCategoryKey);
            Assert.AreEqual(1, vm.Cards.Count);
            Assert.IsTrue(resets > 0, "category refresh must reset scroll to the top");
        }

        [TestMethod]
        public async Task Dock_AppliesDoubanMetaButKeepsSourceYearAndRemarks()
        {
            var site = Site("a", "https://a.example/cat", primary: true);
            var settings = Settings(site);
            var provider = new CategoryProvider
            {
                SearchItems = (s, keyword) => new[]
                {
                    new VodItem
                    {
                        SiteId = s.Id, SiteName = s.Name, SiteOrder = 0, IsPrimarySite = true, Format = VodSiteFormat.Json,
                        VodId = "1", Title = "漫长的季节", Year = "2013", TypeName = "国产剧", Remarks = "全12集",
                        DetailApiUrl = "https://a.example/cat?ac=detail&ids=1"
                    }
                }
            };
            var douban = new FixedDouban(new DoubanSubject
            {
                Id = "42", Title = "漫长的季节", Year = "2024", Rating = "9.4",
                Genres = "剧情 / 悬疑", Area = "中国大陆", Directors = "辛爽", Summary = "东北小城的故事。"
            });
            var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), douban);
            vm.SearchText = "漫长的季节";
            await vm.SearchNowAsync();
            await WaitUntilAsync(() => !string.IsNullOrEmpty(vm.Cards[0].RatingText));

            var card = vm.Cards[0];
            Assert.AreEqual("9.4", card.RatingText);
            Assert.IsTrue(card.HasRating);
            StringAssert.Contains(card.MetaLine, "剧情 / 悬疑");
            StringAssert.Contains(card.MetaLine, "2013");
            Assert.IsFalse(card.MetaLine.Contains("2024"), "the source site year must win over Douban");
            StringAssert.Contains(card.MetaLine, "全12集");
            StringAssert.Contains(card.ToolTipText, "豆瓣 9.4");
            StringAssert.Contains(card.ToolTipText, "辛爽");
            StringAssert.Contains(card.ToolTipText, "东北小城的故事。");
            Assert.AreEqual("东北小城的故事。", card.Synopsis);
        }

        static VodSettings Settings(params VodSite[] sites)
        {
            var settings = new VodSettings
            {
                Enabled = true,
                LegalConsentVersion = VodSettings.CurrentLegalConsentVersion
            };
            foreach (var site in sites) settings.Sites.Add(site);
            settings.Normalize();
            return settings;
        }

        static VodSite Site(string id, string api, bool primary = false) => new()
        {
            Id = id,
            Name = id.ToUpperInvariant(),
            Api = api,
            Format = VodSiteFormat.Json,
            Enabled = true,
            Primary = primary
        };

        static VodItem Item(VodSite site, string vodId, string title, string year, int order) => new()
        {
            SiteId = site.Id,
            SiteName = site.Name,
            SiteOrder = order,
            IsPrimarySite = site.Primary,
            Format = site.Format,
            VodId = vodId,
            Title = title,
            Year = year,
            UpdateTicks = DateTime.UtcNow.Ticks,
            DetailApiUrl = site.Api + "?ac=detail&ids=" + vodId
        };

        static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (var i = 0; i < 300; i++)
            {
                if (condition()) return;
                await Task.Delay(10);
            }
            Assert.Fail("condition was not reached in time");
        }

        sealed class NullDouban : IDoubanClient
        {
            public Task<DoubanSubject?> LookupAsync(VodSettings settings, string title, string year, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<DoubanSubject?>(null);
            public Task<IReadOnlyList<DoubanSubject>> LoadTop250Async(VodSettings settings, int start, int count, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<DoubanSubject>>(Array.Empty<DoubanSubject>());
        }

        sealed class FixedDouban : IDoubanClient
        {
            readonly DoubanSubject _subject;
            readonly IReadOnlyList<DoubanSubject> _top250;
            public FixedDouban(DoubanSubject subject, IReadOnlyList<DoubanSubject>? top250 = null)
            {
                _subject = subject;
                _top250 = top250 ?? Array.Empty<DoubanSubject>();
                Rankings[DoubanRankingCatalog.Top250Key] = _top250;
            }
            public Dictionary<string, IReadOnlyList<DoubanSubject>> Rankings { get; } = new(StringComparer.Ordinal);
            public List<string> RankingCalls { get; } = new();
            public Task<DoubanSubject?> LookupAsync(VodSettings settings, string title, string year, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<DoubanSubject?>(_subject);
            public Task<IReadOnlyList<DoubanSubject>> LoadTop250Async(VodSettings settings, int start, int count, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<DoubanSubject>>(
                    _top250.Skip(Math.Max(0, start)).Take(Math.Max(0, count)).ToList());
            public Task<IReadOnlyList<DoubanSubject>> LoadRankingAsync(VodSettings settings, string rankingId, int start, int count, int timeoutSeconds, CancellationToken cancellationToken)
            {
                RankingCalls.Add(rankingId);
                var source = Rankings.TryGetValue(rankingId, out var list) ? list : Array.Empty<DoubanSubject>();
                return Task.FromResult<IReadOnlyList<DoubanSubject>>(
                    source.Skip(Math.Max(0, start)).Take(Math.Max(0, count)).ToList());
            }
        }

        sealed class CategoryProvider : IVodProvider
        {
            public Func<VodSite, IReadOnlyList<VodSiteCategory>> Categories { get; set; } = _ => Array.Empty<VodSiteCategory>();
            public Func<VodSite, string, int, IReadOnlyList<VodItem>> Items { get; set; } = (_, _, _) => Array.Empty<VodItem>();
            public Func<VodSite, string, IReadOnlyList<VodItem>>? SearchItems { get; set; }
            public Func<VodSite, string, int, IReadOnlyList<VodItem>>? SearchItemsByPage { get; set; }
            public List<string> CategoryListCalls { get; } = new();
            public List<(string SiteId, string CategoryId, int Page)> CategoryCalls { get; } = new();
            public List<int> SearchPages { get; } = new();
            public int SearchCalls { get; private set; }
            public VodSiteFormat Format => VodSiteFormat.Json;

            public Task<IReadOnlyList<VodSiteCategory>> LoadCategoriesAsync(VodSite site, int timeoutSeconds, CancellationToken cancellationToken)
            {
                lock (CategoryListCalls) CategoryListCalls.Add(site.Id);
                return Task.FromResult(Categories(site));
            }

            public Task<IReadOnlyList<VodItem>> LoadCategoryAsync(VodSite site, string categoryId, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                lock (CategoryCalls) CategoryCalls.Add((site.Id, categoryId, page));
                return Task.FromResult(Items(site, categoryId, page));
            }

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                SearchCalls++;
                lock (SearchPages) SearchPages.Add(page);
                return Task.FromResult(
                    SearchItemsByPage?.Invoke(site, keyword, page)
                    ?? SearchItems?.Invoke(site, keyword)
                    ?? Array.Empty<VodItem>());
            }
        }
    }
}
