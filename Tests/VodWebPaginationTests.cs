using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Services.WebRemote.VodWeb;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodWebPaginationTests
    {
        static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        sealed class PagedProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                var items = Enumerable.Range(0, 20)
                    .Select(i => new VodItem
                    {
                        SiteId = site.Id,
                        SiteName = site.Name,
                        VodId = "v" + page + "-" + i,
                        Title = "影片-" + page + "-" + i,
                        DetailApiUrl = site.Api
                    })
                    .ToArray();
                return Task.FromResult<IReadOnlyList<VodItem>>(items);
            }

            public Task<IReadOnlyList<VodSiteCategory>> LoadCategoriesAsync(VodSite site, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<VodSiteCategory>>(Array.Empty<VodSiteCategory>());

            public Task<IReadOnlyList<VodItem>> LoadCategoryAsync(VodSite site, string categoryId, int page, int timeoutSeconds, CancellationToken cancellationToken)
                => SearchAsync(site, string.Empty, page, timeoutSeconds, cancellationToken);

            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<VodItem?>(null);
        }

        sealed class NullDouban : IDoubanClient
        {
            public Task<DoubanSubject?> LookupAsync(VodSettings settings, string title, string year, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<DoubanSubject?>(null);
            public Task<IReadOnlyList<DoubanSubject>> LoadTop250Async(VodSettings settings, int start, int count, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<DoubanSubject>>(Array.Empty<DoubanSubject>());
        }

        static VodSettings Settings(int pageSize)
        {
            var site = new VodSite { Id = "a", Name = "片源 A", Api = "https://a.example/api", Primary = true, Order = 0 };
            return new VodSettings
            {
                Enabled = true,
                LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
                PrimarySiteId = site.Id,
                PageSize = pageSize,
                FallbackEnabled = false,
                Sites = new List<VodSite> { site }
            };
        }

        static async Task<JsonElement> Search(VodWebController controller, int page)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { action = "vodSearch", q = "影片", page }));
            var reply = await controller.HandleAsync(doc.RootElement, CancellationToken.None);
            Assert.IsTrue(reply.Ok, reply.Code);
            return JsonSerializer.SerializeToElement(reply.Data, Camel);
        }

        sealed class CountingCategoryProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public int CategoryPageCalls { get; private set; }
            public string TitlePrefix { get; set; } = "分类片";

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<VodItem>>(Array.Empty<VodItem>());

            public Task<IReadOnlyList<VodSiteCategory>> LoadCategoriesAsync(VodSite site, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<VodSiteCategory>>(new[]
                {
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影", Order = 0 }
                });

            public Task<IReadOnlyList<VodItem>> LoadCategoryAsync(VodSite site, string categoryId, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                CategoryPageCalls++;
                var items = Enumerable.Range(1, 20)
                    .Select(i => new VodItem
                    {
                        SiteId = site.Id,
                        SiteName = site.Name,
                        VodId = categoryId + "-" + page + "-" + i,
                        Title = TitlePrefix + "-" + page + "-" + i,
                        DetailApiUrl = site.Api
                    })
                    .ToArray();
                return Task.FromResult<IReadOnlyList<VodItem>>(items);
            }
        }

        sealed class GatedSearchProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public int SearchCalls;
            public readonly TaskCompletionSource<bool> Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public async Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref SearchCalls);
                await Gate.Task.ConfigureAwait(false);
                return new[]
                {
                    new VodItem { SiteId = site.Id, SiteName = site.Name, VodId = "v1", Title = "合并搜索片", DetailApiUrl = site.Api }
                };
            }
        }

        sealed class SparsePageProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public int PageCalls;

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref PageCalls);
                var items = Enumerable.Range(0, 3)
                    .Select(i => new VodItem
                    {
                        SiteId = site.Id,
                        SiteName = site.Name,
                        VodId = "s" + page + "-" + i,
                        Title = "稀疏片-" + page + "-" + i,
                        DetailApiUrl = site.Api
                    })
                    .ToArray();
                return Task.FromResult<IReadOnlyList<VodItem>>(items);
            }
        }

        sealed class FailingProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public int SearchCalls;
            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref SearchCalls);
                throw new TimeoutException("search timed out");
            }
        }

        sealed class ProgressiveProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            readonly TaskCompletionSource<bool> _slowGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void ReleaseSlow() => _slowGate.TrySetResult(true);

            public async Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                if (site.Id == "b") await _slowGate.Task.ConfigureAwait(false);
                var title = site.Id == "b" ? "慢片" : "快片";
                return new[]
                {
                    new VodItem { SiteId = site.Id, SiteName = site.Name, VodId = site.Id + "-1", Title = title, DetailApiUrl = site.Api }
                };
            }
        }

        [TestMethod]
        public async Task Search_ReturnsPartialBeforeSoftDeadlineThenPublishesPatch()
        {
            var settings = Settings(20);
            settings.Sites.Add(new VodSite { Id = "b", Name = "B", Api = "https://b.example/api", Order = 1 });
            var provider = new ProgressiveProvider();
            var aggregator = new VodAggregator(_ => provider);
            var patches = new List<VodSearchPatch>();
            aggregator.SearchPatched += p => { lock (patches) patches.Add(p); };

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var partial = await aggregator.SearchAsync(settings, "片", false, CancellationToken.None, softDeadline: TimeSpan.FromMilliseconds(150));
            Assert.IsTrue(partial.IsPartial, "the slow site must not hold the response past the soft deadline");
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(2));
            Assert.AreEqual(1, partial.Items.Count);
            Assert.AreEqual("快片", partial.Items[0].Title);
            CollectionAssert.Contains(partial.PendingSiteIds.ToList(), "b");

            provider.ReleaseSlow();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            VodSearchPatch? patch = null;
            while (DateTime.UtcNow < deadline)
            {
                lock (patches) patch = patches.FirstOrDefault();
                if (patch != null) break;
                await Task.Delay(20);
            }
            Assert.IsNotNull(patch, "slow-site completion must raise SearchPatched");
            Assert.AreEqual(2, patch!.Result.Items.Count);

            var final = await aggregator.SearchAsync(settings, "片", false, CancellationToken.None);
            Assert.IsTrue(final.FromCache, "the completed background result must populate the cache");
            Assert.AreEqual(2, final.Items.Count);
        }

        [TestMethod]
        public async Task CategoryPage_ServesStaleDiskSnapshotThenRefreshesInBackground()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srcbox-list-cache-tests", Guid.NewGuid().ToString("N"));
            var previous = VodListDiskCache.DirectoryOverride;
            var previousEnabled = VodListDiskCache.Enabled;
            VodListDiskCache.DirectoryOverride = dir;
            VodListDiskCache.Enabled = true;
            try
            {
                var settings = Settings(10);
                var firstProvider = new CountingCategoryProvider { TitlePrefix = "旧片" };
                var firstAggregator = new VodAggregator(_ => firstProvider);
                var first = await firstAggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
                Assert.IsTrue(first.Items.All(i => i.Title.StartsWith("旧片")));

                // A new aggregator simulates an app restart: memory cache is empty, disk snapshot remains.
                var secondProvider = new CountingCategoryProvider { TitlePrefix = "新片" };
                var secondAggregator = new VodAggregator(_ => secondProvider);
                var stale = await secondAggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
                Assert.IsTrue(stale.Stale, "the disk snapshot must be served first");
                Assert.IsTrue(stale.Items.All(i => i.Title.StartsWith("旧片")));

                // Background refresh replaces the memory cache; the next call returns fresh data.
                var deadline = DateTime.UtcNow.AddSeconds(3);
                VodCategoryResult? fresh = null;
                while (DateTime.UtcNow < deadline)
                {
                    fresh = await secondAggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
                    if (!fresh.Stale) break;
                    await Task.Delay(30);
                }
                Assert.IsNotNull(fresh);
                Assert.IsFalse(fresh!.Stale);
                Assert.IsTrue(fresh.Items.All(i => i.Title.StartsWith("新片")));
                Assert.IsTrue(secondProvider.CategoryPageCalls >= 1);

                // A different signature (page size) must not reuse the old snapshot.
                var otherSettings = Settings(20);
                var otherProvider = new CountingCategoryProvider { TitlePrefix = "另一片" };
                var otherAggregator = new VodAggregator(_ => otherProvider);
                var other = await otherAggregator.LoadCategoryAsync(otherSettings, "movie", 1, CancellationToken.None);
                Assert.IsFalse(other.Stale);
                Assert.IsTrue(other.Items.All(i => i.Title.StartsWith("另一片")));
            }
            finally
            {
                VodListDiskCache.Enabled = previousEnabled;
                VodListDiskCache.DirectoryOverride = previous;
                try { System.IO.Directory.Delete(dir, true); } catch { }
            }
        }

        [TestMethod]
        public async Task Search_CoalescesConcurrentIdenticalRequests()
        {
            var settings = Settings(10);
            var provider = new GatedSearchProvider();
            var aggregator = new VodAggregator(_ => provider);

            var first = aggregator.SearchAsync(settings, "片", false, CancellationToken.None);
            var second = aggregator.SearchAsync(settings, "片", false, CancellationToken.None);
            provider.Gate.SetResult(true);
            var results = await Task.WhenAll(first, second);

            Assert.AreEqual(1, provider.SearchCalls, "identical in-flight searches must share one fan-out");
            Assert.AreEqual("合并搜索片", results[0].Items[0].Title);
            Assert.AreEqual("合并搜索片", results[1].Items[0].Title);
        }

        [TestMethod]
        public async Task Search_CoolsDownRepeatedlyFailingSites()
        {
            var settings = Settings(10);
            var provider = new FailingProvider();
            var aggregator = new VodAggregator(_ => provider);

            var first = await aggregator.SearchAsync(settings, "片", false, CancellationToken.None, page: 1);
            var second = await aggregator.SearchAsync(settings, "片", false, CancellationToken.None, page: 2);
            var callsBeforeCooldown = provider.SearchCalls;
            var third = await aggregator.SearchAsync(settings, "片", false, CancellationToken.None, page: 3);

            Assert.AreEqual(2, callsBeforeCooldown);
            Assert.AreEqual(2, provider.SearchCalls, "a site that timed out twice must be skipped during cooldown");
            Assert.AreEqual("cooling down", third.Statuses[0].Message);
        }

        [TestMethod]
        public async Task SparseSearchPages_FillFixedPageSizeAcrossParallelPrefetch()
        {
            var settings = Settings(10);
            var provider = new SparsePageProvider();
            var controller = new VodWebController(() => settings, new VodAggregator(_ => provider), douban: new NullDouban());

            var first = await Search(controller, 1);
            Assert.AreEqual(10, first.GetProperty("items").GetArrayLength());
            Assert.IsTrue(first.GetProperty("hasMore").GetBoolean());
            var firstTitles = first.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).ToArray();

            var second = await Search(controller, 2);
            Assert.AreEqual(10, second.GetProperty("items").GetArrayLength());
            var secondTitles = second.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).ToArray();
            Assert.IsFalse(firstTitles.Intersect(secondTitles).Any(), "sparse pages must stay distinct across page boundaries");
        }

        [TestMethod]
        public async Task CategoryPage_IsCachedForRepeatNavigation()
        {
            var settings = Settings(10);
            var provider = new CountingCategoryProvider();
            var aggregator = new VodAggregator(_ => provider);

            var first = await aggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
            Assert.AreEqual(1, provider.CategoryPageCalls);
            var second = await aggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None);
            Assert.AreEqual(1, provider.CategoryPageCalls, "repeat category navigation must reuse the cached page");
            Assert.AreEqual(first.Items.Count, second.Items.Count);
        }

        [TestMethod]
        public async Task Search_PagesUseConfiguredPageSizeAndKeepDistinctItems()
        {
            var settings = Settings(10);
            var controller = new VodWebController(() => settings, new VodAggregator(_ => new PagedProvider()), douban: new NullDouban());

            var first = await Search(controller, 1);
            Assert.AreEqual(10, first.GetProperty("pageSize").GetInt32());
            Assert.AreEqual(10, first.GetProperty("items").GetArrayLength());
            Assert.IsTrue(first.GetProperty("hasMore").GetBoolean());
            var firstTitles = first.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).ToArray();

            var second = await Search(controller, 2);
            Assert.AreEqual(2, second.GetProperty("page").GetInt32());
            Assert.AreEqual(10, second.GetProperty("items").GetArrayLength());
            var secondTitles = second.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).ToArray();
            Assert.IsFalse(firstTitles.Intersect(secondTitles).Any(), "pages must not repeat items from earlier pages");

            settings.PageSize = 20;
            var resized = await Search(controller, 1);
            Assert.AreEqual(20, resized.GetProperty("pageSize").GetInt32(), "page size must follow the VOD setting");
            Assert.AreEqual(20, resized.GetProperty("items").GetArrayLength());
        }
    }
}
