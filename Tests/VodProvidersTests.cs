using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Offline coverage for the collection layer: payload parsing for both AppleCMS flavours, the
    /// merge/status behaviour of the aggregator and the direct-link vs player-page decision.
    /// No network access: providers are replaced by a fake factory.
    /// </summary>
    [TestClass]
    public class VodProvidersTests
    {
        const string JsonPayload = @"{
          ""code"": 1,
          ""list"": [
            {
              ""vod_id"": 1001,
              ""vod_name"": ""星际穿越"",
              ""vod_year"": ""2014"",
              ""type_name"": ""科幻"",
              ""vod_pic"": ""//cdn.example/a.jpg"",
              ""vod_remarks"": ""HD"",
              ""vod_time"": ""2025-12-01 10:00:00"",
              ""vod_play_url"": ""第01集$https://cdn.example/1.m3u8#第02集$https://cdn.example/2.m3u8""
            },
            {
              ""vod_id"": ""1002"",
              ""name"": ""没有中文名"",
              ""pic"": ""/pic/2.jpg""
            }
          ]
        }";

        [TestMethod]
        public void JsonParser_ParsesMaccmsPayload()
        {
            var site = Site("json", "https://api.example/api.php/provide/vod", VodSiteFormat.Json, true, 0);
            var items = AppleCmsJsonParser.Parse(JsonPayload, site);

            Assert.AreEqual(2, items.Count);
            var first = items[0];
            Assert.AreEqual("星际穿越", first.Title);
            Assert.AreEqual("2014", first.Year);
            Assert.AreEqual("科幻", first.TypeName);
            Assert.AreEqual("HD", first.Remarks);
            Assert.AreEqual("https://cdn.example/a.jpg", first.Pic);
            Assert.AreEqual("https://cdn.example/1.m3u8", first.PlayUrl.Split('#')[0].Split('$')[1]);
            Assert.AreEqual(2025, new DateTime(first.UpdateTicks).Year);
            StringAssert.Contains(first.DetailApiUrl, "ac=detail");
            StringAssert.Contains(first.DetailApiUrl, "ids=1001");
            Assert.AreEqual("json", first.SiteId);
            Assert.IsTrue(first.IsPrimarySite);

            // "//host" becomes absolute and a "-less" relative poster stays empty rather than
            // producing a broken image request.
            Assert.AreEqual("https://api.example/pic/2.jpg", items[1].Pic);
            Assert.AreEqual(string.Empty, items[1].Year);
        }

        [TestMethod]
        public void JsonParser_AcceptsDataRootAndNumericId()
        {
            const string payload = @"{""data"":[{""id"":7,""title"":""标题"",""year"":2020}]}";
            var items = AppleCmsJsonParser.Parse(payload, Site("json", "https://a.example/api", VodSiteFormat.Json, false, 1));
            Assert.AreEqual(1, items.Count);
            Assert.AreEqual("7", items[0].VodId);
            Assert.AreEqual("标题", items[0].Title);
            Assert.AreEqual("2020", items[0].Year);
        }

        [TestMethod]
        public void JsonParser_SkipsEntriesWithoutTitle()
        {
            const string payload = @"{""list"":[{""vod_id"":1},{""vod_id"":2,""vod_name"":""有名字""}]}";
            var items = AppleCmsJsonParser.Parse(payload, Site("json", "https://a.example/api", VodSiteFormat.Json, false, 0));
            Assert.AreEqual(1, items.Count);
            Assert.AreEqual("有名字", items[0].Title);
        }

        [TestMethod]
        public void JsonParser_ThrowsOnGarbage()
        {
            Assert.ThrowsException<System.IO.InvalidDataException>(() =>
                AppleCmsJsonParser.Parse(@"{""list"":""not-an-array""}", Site("json", "https://a.example/api", VodSiteFormat.Json, false, 0)));
        }

        [TestMethod]
        public void XmlParser_ParsesVideoNodesAndStripsHtml()
        {
            const string payload = @"<rss><list>
                <video>
                  <id>9</id><name><![CDATA[三体 (2023)]]></name>
                  <pic>/img/9.jpg</pic>
                  <des><![CDATA[<p>纳米科学家<mark>汪淼</mark>进入游戏。</p>]]></des>
                  <year>2023</year><type>剧集</type>
                  <dl><dd>第01集$https://cdn.example/9.m3u8</dd></dl>
                </video>
              </list></rss>";

            var items = AppleCmsXmlParser.Parse(payload, Site("xml", "https://api.example/api.php/provide/vod", VodSiteFormat.Xml, false, 0));
            Assert.AreEqual(1, items.Count);
            Assert.AreEqual("三体 (2023)", items[0].Title);
            Assert.AreEqual("https://api.example/img/9.jpg", items[0].Pic);
            Assert.AreEqual("纳米科学家 汪淼 进入游戏。", items[0].Description);
            Assert.AreEqual("剧集", items[0].TypeName);
            StringAssert.Contains(items[0].DetailApiUrl, "ids=9");
        }

        [TestMethod]
        public void XmlParser_ReadsAliasesAttributesAndRejectsDtd()
        {
            const string payload = @"<rss><list>
                <vod id=""42""><title>属性ID影片</title><year>2024</year><area>大陆</area><remarks>更新至10集</remarks><play_url>第1集$https://cdn/42.m3u8</play_url></vod>
              </list></rss>";
            var site = Site("xml", "https://api.example/api", VodSiteFormat.Xml, false, 0);
            var items = AppleCmsXmlParser.Parse(payload, site);
            Assert.AreEqual(1, items.Count);
            Assert.AreEqual("42", items[0].VodId);
            Assert.AreEqual("属性ID影片", items[0].Title);
            Assert.AreEqual("2024", items[0].Year);
            Assert.AreEqual("第1集$https://cdn/42.m3u8", items[0].PlayUrl);

            const string dtd = "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]><rss><list><video><name>&xxe;</name></video></list></rss>";
            Assert.ThrowsException<System.IO.InvalidDataException>(() => AppleCmsXmlParser.Parse(dtd, site));
        }

        [TestMethod]
        public void XmlParser_ThrowsOnGarbage()
        {
            Assert.ThrowsException<System.IO.InvalidDataException>(() =>
                AppleCmsXmlParser.Parse("<rss><list>", Site("xml", "https://a.example/api", VodSiteFormat.Xml, false, 0)));
        }

        [TestMethod]
        public void PlayUrlParser_SplitsEpisodesAndLines()
        {
            var groups = VodPlayUrlParser.Parse("第01集$http://a/1.m3u8#第02集$http://a/2.m3u8$$$第01集$http://b/1.m3u8");
            Assert.AreEqual(2, groups.Count);
            Assert.AreEqual(2, groups[0].Episodes.Count);
            Assert.AreEqual("第01集", groups[0].Episodes[0].Name);
            Assert.AreEqual("http://a/2.m3u8", groups[0].Episodes[1].Url);
            Assert.AreEqual(1, groups[1].Episodes.Count);
        }

        [TestMethod]
        public void PlayUrlParser_KeepsUrlWithoutName()
        {
            var groups = VodPlayUrlParser.Parse("http://a/x.m3u8");
            Assert.AreEqual(1, groups.Count);
            Assert.AreEqual("", groups[0].Episodes[0].Name);
            Assert.AreEqual("http://a/x.m3u8", groups[0].Episodes[0].Url);
        }

        [TestMethod]
        public void Resolver_DistinguishesDirectLinksFromPlayerPages()
        {
            Assert.AreEqual(VodPlayKind.Direct, VodUrlResolver.Resolve("https://cdn.example/a.m3u8").Kind);
            Assert.AreEqual(VodPlayKind.Direct, VodUrlResolver.Resolve("https://cdn.example/a.mp4?sign=1").Kind);
            Assert.AreEqual(VodPlayKind.PlayerPage, VodUrlResolver.Resolve("https://site.example/player/?url=https://cdn.example/a.m3u8").Kind);
            Assert.AreEqual(VodPlayKind.PlayerPage, VodUrlResolver.Resolve("https://site.example/vodplay/1-1-1.html").Kind);
            Assert.AreEqual(VodPlayKind.Empty, VodUrlResolver.Resolve("").Kind);
            Assert.AreEqual(VodPlayKind.Empty, VodUrlResolver.Resolve("javascript:;").Kind);
        }

        [TestMethod]
        public async Task Aggregator_MergesDuplicateTitlesAndPrefersPrimary()
        {
            var settings = Settings(
                Site("a", "https://a.example/api", VodSiteFormat.Json, true, 0),
                Site("b", "https://b.example/api", VodSiteFormat.Xml, false, 1));
            var provider = new FakeProvider((site, keyword, page) => Task.FromResult<IReadOnlyList<VodItem>>(new[]
            {
                Item(site, "7", "星际穿越", "2014"),
                Item(site, "8", "星际穿越（国语）", "2014")
            }));
            var aggregator = new VodAggregator(_ => provider);

            var result = await aggregator.SearchAsync(settings, "星际穿越", false, CancellationToken.None);

            Assert.AreEqual(1, result.Items.Count, "same title+year must collapse into one card");
            Assert.AreEqual(2, result.Items[0].SourceCount);
            Assert.AreEqual(0, result.Items[0].GroupIndex);
            Assert.AreEqual("a", result.Items[0].SiteId, "primary site must be the played source");
        }

        [TestMethod]
        public async Task Aggregator_KeepsResultsWhenOneSiteFails()
        {
            var settings = Settings(
                Site("bad", "https://bad.example/api", VodSiteFormat.Json, false, 0),
                Site("ok", "https://ok.example/api", VodSiteFormat.Xml, true, 1));
            var provider = new FakeProvider((site, keyword, page) =>
                site.Id == "bad"
                    ? throw new System.Net.Http.HttpRequestException("boom", null, System.Net.HttpStatusCode.Forbidden)
                    : Task.FromResult<IReadOnlyList<VodItem>>(new[] { Item(site, "1", "三体", "2023") }));

            var result = await new VodAggregator(_ => provider).SearchAsync(settings, "三体", false, CancellationToken.None);

            Assert.AreEqual(1, result.Items.Count);
            Assert.AreEqual(2, result.Statuses.Count);
            var failed = result.Statuses.Single(s => s.SiteId == "bad");
            Assert.IsFalse(failed.Ok);
            StringAssert.Contains(failed.Message, "403");
            Assert.IsTrue(result.Statuses.Single(s => s.SiteId == "ok").Ok);
        }

        [TestMethod]
        public async Task Aggregator_OnlyPrimaryDropsOtherSites()
        {
            var settings = Settings(
                Site("a", "https://a.example/api", VodSiteFormat.Json, true, 0),
                Site("b", "https://b.example/api", VodSiteFormat.Xml, false, 1));
            var provider = new FakeProvider((site, keyword, page) => Task.FromResult<IReadOnlyList<VodItem>>(new[] { Item(site, "1", "三体", "2023") }));

            var result = await new VodAggregator(_ => provider).SearchAsync(settings, "三体", true, CancellationToken.None);

            Assert.AreEqual(1, result.Items.Count);
            Assert.AreEqual("a", result.Items[0].SiteId);
            Assert.AreEqual(1, result.Statuses.Count);
        }

        [TestMethod]
        public async Task Aggregator_CachesRepeatedSearchesAndSortsLatestFirst()
        {
            var settings = Settings(
                Site("a", "https://a.example/api", VodSiteFormat.Json, true, 0),
                Site("b", "https://b.example/api", VodSiteFormat.Xml, false, 1));
            var calls = 0;
            var provider = new FakeProvider((site, keyword, page) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<IReadOnlyList<VodItem>>(new[]
                {
                    Item(site, "1", site.Id == "a" ? "旧片" : "新片", "2024", site.Id == "a" ? 10 : 20)
                });
            });
            var aggregator = new VodAggregator(_ => provider);

            var first = await aggregator.SearchAsync(settings, "片", false, CancellationToken.None);
            Assert.AreEqual("新片", first.Items[0].Title, "later vod_time must sort first");
            Assert.IsFalse(first.FromCache);

            var second = await aggregator.SearchAsync(settings, "片", false, CancellationToken.None);
            Assert.IsTrue(second.FromCache);
            Assert.AreEqual(2, calls, "cache hit must not call the providers again");

            aggregator.ClearCache();
            var third = await aggregator.SearchAsync(settings, "片", false, CancellationToken.None);
            Assert.IsFalse(third.FromCache);
            Assert.AreEqual(4, calls);
        }

        [TestMethod]
        public async Task Aggregator_ReturnsEmptyWithoutEnabledSites()
        {
            var result = await VodAggregator.Instance.SearchAsync(new VodSettings(), "三体", false, CancellationToken.None);
            Assert.AreEqual(0, result.Items.Count);
            Assert.AreEqual(0, result.Statuses.Count);
        }

        static VodSettings Settings(params VodSite[] sites)
        {
            var settings = new VodSettings { Enabled = true };
            foreach (var site in sites) settings.Sites.Add(site);
            settings.Normalize();
            return settings;
        }

        static VodSite Site(string id, string api, VodSiteFormat format, bool primary, int order) => new()
        {
            Id = id,
            Name = id.ToUpperInvariant(),
            Api = api,
            Format = format,
            Enabled = true,
            Primary = primary,
            Order = order
        };

        static VodItem Item(VodSite site, string vodId, string title, string year, long updateTicks = 0) => new()
        {
            SiteId = site.Id,
            SiteName = site.Name,
            SiteOrder = site.Order,
            IsPrimarySite = site.Primary,
            Format = site.Format,
            VodId = vodId,
            Title = title,
            Year = year,
            UpdateTicks = updateTicks,
            DetailApiUrl = "https://a.example/api?ac=detail&ids=" + vodId
        };

        sealed class FakeProvider : IVodProvider
        {
            readonly Func<VodSite, string, int, Task<IReadOnlyList<VodItem>>> _handler;

            public FakeProvider(Func<VodSite, string, int, Task<IReadOnlyList<VodItem>>> handler) => _handler = handler;

            public VodSiteFormat Format => VodSiteFormat.Json;

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
                => _handler(site, keyword, page);
        }

        [TestMethod]
        public async Task Aggregator_FiltersByYear()
        {
            var settings = Settings(Site("a", "https://a.example/api", VodSiteFormat.Json, true, 0));
            var current = DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var provider = new FakeProvider((site, keyword, page) => Task.FromResult<IReadOnlyList<VodItem>>(new[]
            {
                Item(site, "1", "旧片", "2018"),
                Item(site, "2", "新片", current),
                Item(site, "3", "无名年份", "")
            }));

            var fresh = await new VodAggregator(_ => provider).SearchAsync(
                settings, "片", false, CancellationToken.None, null, current);

            Assert.AreEqual(1, fresh.Items.Count);
            Assert.AreEqual("新片", fresh.Items[0].Title);
        }

        [TestMethod]
        public async Task Aggregator_CacheSeparatesYear()
        {
            var settings = Settings(Site("a", "https://a.example/api", VodSiteFormat.Json, true, 0));
            var calls = 0;
            var provider = new FakeProvider((site, keyword, page) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<IReadOnlyList<VodItem>>(new[] { Item(site, "1", "三体", "2023") });
            });
            var aggregator = new VodAggregator(_ => provider);
            var year = DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);

            await aggregator.SearchAsync(settings, "三体", false, CancellationToken.None, null, "");
            var sameAgain = await aggregator.SearchAsync(settings, "三体", false, CancellationToken.None, null, "");
            Assert.IsTrue(sameAgain.FromCache);
            Assert.AreEqual(1, calls);

            await aggregator.SearchAsync(settings, "三体", false, CancellationToken.None, null, year);
            Assert.AreEqual(2, calls, "a different year must not reuse the cache entry");
        }

        [TestMethod]
        public async Task Aggregator_FillsPosterAndCastFromSecondarySource()
        {
            var primary = Site("p", "https://p.example/api", VodSiteFormat.Json, true, 0);
            var secondary = Site("s", "https://s.example/api", VodSiteFormat.Json, false, 1);
            var settings = Settings(primary, secondary);
            var provider = new FakeProvider((site, keyword, page) => Task.FromResult<IReadOnlyList<VodItem>>(new[]
            {
                new VodItem
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    SiteOrder = site.Order,
                    IsPrimarySite = site.Primary,
                    Format = site.Format,
                    VodId = "1",
                    Title = "三体",
                    Year = "2023",
                    Pic = site.Id == "p" ? string.Empty : "https://img.example/santi.webp",
                    Actor = site.Id == "p" ? string.Empty : "张鲁一"
                }
            }));

            var result = await new VodAggregator(_ => provider)
                .SearchAsync(settings, "三体", false, CancellationToken.None);

            Assert.AreEqual(1, result.Items.Count);
            Assert.AreEqual("https://img.example/santi.webp", result.Items[0].Pic, "poster must fall back to the source that has one");
            Assert.AreEqual("张鲁一", result.Items[0].Actor, "cast must fall back too");
        }

        [TestMethod]
        public async Task Aggregator_MergesSameTitleWhenSitesDisagreeOnYear()
        {
            var primary = Site("p", "https://p.example/api", VodSiteFormat.Json, true, 0);
            var secondary = Site("s", "https://s.example/api", VodSiteFormat.Json, false, 1);
            var settings = Settings(primary, secondary);
            var provider = new FakeProvider((site, keyword, page) => Task.FromResult<IReadOnlyList<VodItem>>(new[]
            {
                new VodItem
                {
                    SiteId = site.Id,
                    SiteName = site.Name,
                    SiteOrder = site.Order,
                    IsPrimarySite = site.Primary,
                    Format = site.Format,
                    VodId = "1",
                    Title = "我是刑警",
                    Year = site.Primary ? "2024" : "2023",
                    Pic = site.Primary ? string.Empty : "https://img.example/xingjing.webp"
                }
            }));

            var result = await new VodAggregator(_ => provider)
                .SearchAsync(settings, "我是刑警", false, CancellationToken.None);

            Assert.AreEqual(1, result.Items.Count, "conflicting years must not split the card");
            Assert.AreEqual(2, result.Items[0].SourceCount);
            Assert.AreEqual("https://img.example/xingjing.webp", result.Items[0].Pic);
        }

        [TestMethod]
        public void Item_ResolveUrl_HandlesRelativePosterPaths()
        {
            Assert.AreEqual("https://cdn.example/pic.jpg", VodText.ResolveUrl("https://cdn.example/pic.jpg", "https://api.example/api.php"));
            Assert.AreEqual("https://cdn.example/pic.jpg", VodText.ResolveUrl("//cdn.example/pic.jpg", "https://api.example/api.php"));
            Assert.AreEqual("https://api.example/upload/pic.jpg", VodText.ResolveUrl("/upload/pic.jpg", "https://api.example/api.php"));
            Assert.AreEqual("https://api.example/upload/pic.jpg", VodText.ResolveUrl("upload/pic.jpg", "https://api.example/api.php"));
        }

        [TestMethod]
        public void SearchFilter_YearTokens()
        {
            var oldest = DateTime.Now.Year - 5;
            var fresh = new VodItem { Year = (oldest + 2).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            var old = new VodItem { Year = (oldest - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            var chinese = new VodItem { Year = (oldest + 2) + "年" };

            Assert.IsTrue(VodSearchFilter.MatchesYear(fresh, "", oldest));
            Assert.IsTrue(VodSearchFilter.MatchesYear(fresh, (oldest + 2).ToString(System.Globalization.CultureInfo.InvariantCulture), oldest));
            Assert.IsTrue(VodSearchFilter.MatchesYear(chinese, (oldest + 2).ToString(System.Globalization.CultureInfo.InvariantCulture), oldest));
            Assert.IsFalse(VodSearchFilter.MatchesYear(fresh, "older", oldest));
            Assert.IsTrue(VodSearchFilter.MatchesYear(old, "older", oldest));
            Assert.IsFalse(VodSearchFilter.MatchesYear(new VodItem(), "older", oldest));
        }

        [TestMethod]
        public void SearchFilter_RegionAndGenreTokens()
        {
            var cnAction = new VodItem { Area = "中国大陆", TypeName = "动作 / 犯罪", CategoryName = "动作片" };
            var usScifi = new VodItem { Area = "美国", TypeName = "科幻", CategoryName = "科幻片" };
            var hkDrama = new VodItem { Area = "", TypeName = "港台剧", CategoryName = "香港剧" };

            Assert.IsTrue(VodSearchFilter.MatchesRegion(cnAction, ""));
            Assert.IsTrue(VodSearchFilter.MatchesRegion(cnAction, "cn"));
            Assert.IsFalse(VodSearchFilter.MatchesRegion(cnAction, "us"));
            Assert.IsTrue(VodSearchFilter.MatchesRegion(usScifi, "us"));
            Assert.IsTrue(VodSearchFilter.MatchesRegion(hkDrama, "hk"), "site type/category names carry region hints too");
            Assert.IsTrue(VodSearchFilter.MatchesRegion(hkDrama, "tw"), "港台剧 matches both Hong Kong and Taiwan");
            Assert.IsFalse(VodSearchFilter.MatchesRegion(new VodItem(), "cn"));

            Assert.IsTrue(VodSearchFilter.MatchesGenre(cnAction, "动作"));
            Assert.IsTrue(VodSearchFilter.MatchesGenre(cnAction, "犯罪"));
            Assert.IsFalse(VodSearchFilter.MatchesGenre(cnAction, "科幻"));
            Assert.IsTrue(VodSearchFilter.MatchesGenre(usScifi, "科幻"));
            Assert.IsFalse(VodSearchFilter.MatchesGenre(new VodItem(), "动作"));

            var filtered = VodSearchFilter.Apply(new[] { cnAction, usScifi }, "", "us", "科幻", DateTime.Now.Year - 5).ToList();
            Assert.AreEqual(1, filtered.Count);
            Assert.AreEqual("美国", filtered[0].Area);
        }
    }
}
