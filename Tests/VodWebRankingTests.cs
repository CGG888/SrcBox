using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Services.WebRemote.VodWeb;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodWebRankingTests
    {
        static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        [TestMethod]
        public async Task RankedTitle_IsDiscoveryOnly_AndNeverResolvesToASource()
        {
            var (controller, provider) = CreateController();
            var ranked = await Call(controller, new { action = "vodRank", page = 1 });
            Assert.IsTrue(ranked.Ok);
            var id = ranked.Data!.Value.GetProperty("items")[0].GetProperty("id").GetString();
            Assert.IsFalse(string.IsNullOrEmpty(id));

            var opened = await Call(controller, new { action = "vodOpen", id });

            Assert.IsFalse(opened.Ok);
            Assert.AreEqual("detail_failed", opened.Code);
            Assert.AreEqual(0, provider.Searched.Count, "opening a ranking entry must not search configured sites");
            Assert.AreEqual(0, provider.DetailCalls, "opening a ranking entry must not load source details");
        }

        [TestMethod]
        public async Task RankingPoster_FollowsConfiguredDoubanImageProxyAndSendsReferer()
        {
            Uri? requestedUri = null;
            Uri? requestedReferer = null;
            var handler = new StubHttpMessageHandler(request =>
            {
                requestedUri = request.RequestUri;
                requestedReferer = request.Headers.Referrer;
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                return response;
            });
            using var poster = new VodPosterProxy(handler, useDiskCache: false);
            var (controller, _) = CreateController(poster, "https://imgproxy.example/fetch?u={url}");
            var ranked = await Call(controller, new { action = "vodRank", page = 1 });
            Assert.IsTrue(ranked.Ok);
            var ticket = ranked.Data!.Value.GetProperty("items")[0].GetProperty("poster").GetString();
            StringAssert.StartsWith(ticket, "/vod/poster/");

            using var output = new MemoryStream();
            await controller.Poster.ServeAsync(output, ticket!.Substring("/vod/poster/".Length), false, CancellationToken.None);

            StringAssert.Contains(System.Text.Encoding.ASCII.GetString(output.ToArray()), "HTTP/1.1 200 OK");
            Assert.AreEqual("https://imgproxy.example/fetch?u=https%3A%2F%2Fimg3.doubanio.com%2Fview%2Fphoto%2Fm_ratio_poster%2Fpublic%2Fp1.jpg", requestedUri?.AbsoluteUri);
            Assert.AreEqual("https://imgproxy.example/", requestedReferer?.AbsoluteUri);
        }

        [TestMethod]
        public async Task RankSelection_LoadsRequestedListAndKeepsRankingEntriesDiscoveryOnly()
        {
            var (controller, provider) = CreateController();
            var ranked = await Call(controller, new { action = "vodRank", rankingId = "douban_tv_domestic", page = 1 });
            Assert.IsTrue(ranked.Ok);
            Assert.AreEqual("douban_tv_domestic", ranked.Data!.Value.GetProperty("rankingId").GetString());
            Assert.AreEqual("近期热门国产剧", ranked.Data!.Value.GetProperty("rankingName").GetString());
            Assert.AreEqual("豆瓣", ranked.Data!.Value.GetProperty("badge").GetString());
            var first = ranked.Data!.Value.GetProperty("items")[0];
            Assert.AreEqual("繁花", first.GetProperty("title").GetString());
            Assert.AreEqual("No.1", first.GetProperty("remarks").GetString());

            var opened = await Call(controller, new { action = "vodOpen", id = first.GetProperty("id").GetString() });
            Assert.IsFalse(opened.Ok);
            Assert.AreEqual("detail_failed", opened.Code);
            Assert.AreEqual(0, provider.DetailCalls);
        }

        [TestMethod]
        public async Task UnknownRanking_ReturnsError()
        {
            var (controller, _) = CreateController();
            var ranked = await Call(controller, new { action = "vodRank", rankingId = "no_such_list", page = 1 });
            Assert.IsFalse(ranked.Ok);
            Assert.AreEqual("unknown_ranking", ranked.Code);
        }

        [TestMethod]
        public async Task Catalog_ExposesRankingsAndSharedFilterOptions()
        {
            var (controller, _) = CreateController();
            var catalog = await Call(controller, new { action = "vodCatalog" });
            Assert.IsTrue(catalog.Ok);
            var rankings = catalog.Data!.Value.GetProperty("rankings");
            Assert.AreEqual(DoubanRankingCatalog.All.Count, rankings.GetArrayLength());
            Assert.AreEqual("douban_top250", rankings[0].GetProperty("key").GetString());
            Assert.AreEqual("豆瓣电影 Top250", rankings[0].GetProperty("name").GetString());
            var filters = catalog.Data!.Value.GetProperty("filters");
            Assert.IsTrue(filters.GetProperty("years").GetArrayLength() >= 8);
            Assert.AreEqual(VodFilterCatalog.Regions.Count + 1, filters.GetProperty("regions").GetArrayLength());
            Assert.AreEqual(VodFilterCatalog.Genres.Count + 1, filters.GetProperty("genres").GetArrayLength());
            Assert.AreEqual("全部", filters.GetProperty("regions")[0].GetProperty("name").GetString());
        }

        [TestMethod]
        public async Task Search_AppliesTimeRegionAndGenreFilters()
        {
            var (controller, _) = CreateController();
            var all = await Call(controller, new { action = "vodSearch", q = "片", page = 1 });
            Assert.IsTrue(all.Ok);
            Assert.AreEqual(2, all.Data!.Value.GetProperty("items").GetArrayLength());

            var us = await Call(controller, new { action = "vodSearch", q = "片", page = 1, region = "us" });
            Assert.AreEqual(1, us.Data!.Value.GetProperty("items").GetArrayLength());
            Assert.AreEqual("肖申克的救赎", us.Data!.Value.GetProperty("items")[0].GetProperty("title").GetString());

            var action = await Call(controller, new { action = "vodSearch", q = "片", page = 1, genre = "动作" });
            Assert.AreEqual(1, action.Data!.Value.GetProperty("items").GetArrayLength());
            Assert.AreEqual("国产动作片", action.Data!.Value.GetProperty("items")[0].GetProperty("title").GetString());

            var year = await Call(controller, new { action = "vodSearch", q = "片", page = 1, year = "1994" });
            Assert.AreEqual(1, year.Data!.Value.GetProperty("items").GetArrayLength());

            var category = await Call(controller, new { action = "vodCategory", key = "movie", page = 1, region = "cn", genre = "动作" });
            Assert.IsTrue(category.Ok);
            Assert.AreEqual(1, category.Data!.Value.GetProperty("items").GetArrayLength());
            Assert.AreEqual("国产动作片", category.Data!.Value.GetProperty("items")[0].GetProperty("title").GetString());
        }

        static async Task<(bool Ok, string? Code, JsonElement? Data)> Call(VodWebController controller, object request)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request));
            var reply = await controller.HandleAsync(doc.RootElement, CancellationToken.None);
            return (reply.Ok, reply.Code, reply.Ok && reply.Data != null ? JsonSerializer.SerializeToElement(reply.Data, Camel) : null);
        }

        static (VodWebController Controller, RankProvider Provider) CreateController(VodPosterProxy? poster = null, string imageProxyUrl = "")
        {
            var settings = new VodSettings
            {
                Enabled = true,
                LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
                PrimarySiteId = "a",
                Sort = VodSortMode.Latest,
                PageSize = 10,
                FallbackEnabled = false,
                DoubanImageProxy = imageProxyUrl.Length > 0 ? DoubanImageProxy.Custom : DoubanImageProxy.Direct,
                DoubanImageProxyUrl = imageProxyUrl,
                Sites = new List<VodSite>
                {
                    new() { Id = "a", Name = "片源 A", Api = "https://a.example/api", Primary = true, Order = 0 },
                    new() { Id = "b", Name = "片源 B", Api = "https://b.example/api", Order = 1 }
                }
            };
            var provider = new RankProvider();
            var aggregator = new VodAggregator(_ => provider);
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-vod-web-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var controller = new VodWebController(
                () => settings,
                aggregator,
                resumeStore: new VodResumeStore(Path.Combine(dir, "resume.json")),
                favoritesStore: new VodFavoriteStore(Path.Combine(dir, "favorites.json")),
                douban: new RankDouban(),
                poster: poster);
            return (controller, provider);
        }

        sealed class RankProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public HashSet<string> Searched { get; } = new(StringComparer.Ordinal);
            public int DetailCalls { get; private set; }

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                Searched.Add(site.Id);
                IReadOnlyList<VodItem> items = new[]
                {
                    new VodItem
                    {
                        SiteId = site.Id, SiteName = site.Name, SiteOrder = site.Order, IsPrimarySite = site.Primary,
                        VodId = site.Id + "-movie", Title = "肖申克的救赎", Year = "1994", TypeName = "剧情", Area = "美国", Format = VodSiteFormat.Json
                    },
                    new VodItem
                    {
                        SiteId = site.Id, SiteName = site.Name, SiteOrder = site.Order, IsPrimarySite = site.Primary,
                        VodId = site.Id + "-action", Title = "国产动作片", Year = "2024", TypeName = "动作 / 犯罪", CategoryName = "动作片", Area = "中国大陆", Format = VodSiteFormat.Json
                    }
                };
                return Task.FromResult(items);
            }

            public Task<IReadOnlyList<VodSiteCategory>> LoadCategoriesAsync(VodSite site, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<VodSiteCategory>>(new[]
                {
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 }
                });

            public Task<IReadOnlyList<VodItem>> LoadCategoryAsync(VodSite site, string categoryId, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                IReadOnlyList<VodItem> items = new[]
                {
                    new VodItem
                    {
                        SiteId = site.Id, SiteName = site.Name, SiteOrder = site.Order, IsPrimarySite = site.Primary,
                        VodId = site.Id + "-movie", Title = "肖申克的救赎", Year = "1994", TypeName = "剧情", Area = "美国", Format = VodSiteFormat.Json
                    },
                    new VodItem
                    {
                        SiteId = site.Id, SiteName = site.Name, SiteOrder = site.Order, IsPrimarySite = site.Primary,
                        VodId = site.Id + "-action", Title = "国产动作片", Year = "2024", TypeName = "动作 / 犯罪", CategoryName = "动作片", Area = "中国大陆", Format = VodSiteFormat.Json
                    }
                };
                return Task.FromResult(items);
            }

            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeoutSeconds, CancellationToken cancellationToken)
            {
                DetailCalls++;
                return Task.FromResult<VodItem?>(null);
            }
        }

        sealed class RankDouban : IDoubanClient
        {
            public List<string> RankingCalls { get; } = new();
            public Task<DoubanSubject?> LookupAsync(VodSettings settings, string title, string year, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<DoubanSubject?>(null);

            public Task<IReadOnlyList<DoubanSubject>> LoadTop250Async(VodSettings settings, int start, int count, int timeoutSeconds, CancellationToken cancellationToken)
                => LoadRankingAsync(settings, DoubanRankingCatalog.Top250Key, start, count, timeoutSeconds, cancellationToken);

            public Task<IReadOnlyList<DoubanSubject>> LoadRankingAsync(VodSettings settings, string rankingId, int start, int count, int timeoutSeconds, CancellationToken cancellationToken)
            {
                RankingCalls.Add(rankingId);
                IReadOnlyList<DoubanSubject> items = rankingId == "douban_tv_domestic"
                    ? new[]
                    {
                        new DoubanSubject { Id = "35267208", Rank = 1, Title = "繁花", Year = "2023", Rating = "8.7", Type = "tv", Area = "中国大陆", Genres = "剧情" }
                    }
                    : new[]
                    {
                        new DoubanSubject
                        {
                            Id = "1292052", Rank = 1, Title = "肖申克的救赎", Year = "1994", Rating = "9.7", Type = "movie",
                            Poster = "https://img3.doubanio.com/view/photo/m_ratio_poster/public/p1.jpg"
                        }
                    };
                return Task.FromResult(items);
            }
        }
    }
}
