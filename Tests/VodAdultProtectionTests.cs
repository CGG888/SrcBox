using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Services.WebRemote.VodWeb;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodAdultProtectionTests
    {
        const string Password = "OldPass!2026";
        const string NewPassword = "NewPass!2026";

        [TestMethod]
        public void Credential_IsSaltedHash_AndNeverStoresPlaintext()
        {
            var first = new VodSettings();
            var second = new VodSettings();
            VodAdultProtection.SetPassword(first, Password);
            VodAdultProtection.SetPassword(second, Password);

            Assert.IsTrue(VodAdultProtection.IsActive(first));
            Assert.IsTrue(VodAdultProtection.IsCredentialValid(first));
            Assert.AreEqual(VodAdultProtection.DefaultIterations, first.AdultPasswordIterations);
            Assert.IsTrue(VodAdultProtection.DefaultIterations >= 600_000);
            Assert.AreNotEqual(first.AdultPasswordSalt, second.AdultPasswordSalt, "every credential must use a fresh salt");
            Assert.AreNotEqual(first.AdultPasswordHash, second.AdultPasswordHash);
            StringAssert.DoesNotMatch(first.AdultPasswordHash, new System.Text.RegularExpressions.Regex(System.Text.RegularExpressions.Regex.Escape(Password)));
            Assert.IsFalse(JsonSerializer.Serialize(first).Contains(Password, StringComparison.Ordinal));
            Assert.IsTrue(VodAdultProtection.VerifyPassword(first, Password));
            Assert.IsFalse(VodAdultProtection.VerifyPassword(first, "Wr0ngPass!2026"));
            Assert.IsFalse(VodAdultProtection.VerifyPassword(first, new string('x', VodAdultProtection.MaxPasswordLength + 1)));
            Assert.IsTrue(VodAdultProtection.VerifyPassword(first.Clone(), Password), "clone/save must preserve the credential");
            Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
                VodAdultProtection.SetPassword(new VodSettings(), Password, VodAdultProtection.MinIterations - 1));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
                VodAdultProtection.SetPassword(new VodSettings(), Password, VodAdultProtection.MaxIterations + 1));
            var oversizedHash = first.Clone();
            oversizedHash.AdultPasswordHash = Convert.ToBase64String(new byte[33]);
            Assert.IsFalse(VodAdultProtection.IsCredentialValid(oversizedHash));

            VodAdultProtection.Disable(first);
            Assert.IsFalse(first.AdultFilterEnabled);
            Assert.AreEqual("", first.AdultPasswordSalt);
            Assert.AreEqual("", first.AdultPasswordHash);
            Assert.AreEqual(0, first.AdultPasswordIterations);
            Assert.IsFalse(VodAdultProtection.IsActive(first));
        }

        [TestMethod]
        public void SettingsViewModel_RequiresConfirmedStrongPassword_ToEnableDisableOrChange()
        {
            var vm = new SettingsVodViewModel();
            vm.LoadFrom(new VodSettings());
            Assert.IsFalse(vm.AdultFilterEnabled);
            Assert.IsFalse(vm.TryEnableAdultFilter("short", "short", out var error));
            Assert.IsNotNull(error);
            Assert.IsFalse(vm.AdultFilterEnabled);
            Assert.IsFalse(vm.TryEnableAdultFilter(Password, NewPassword, out error));
            Assert.IsNotNull(error);
            Assert.IsFalse(vm.AdultFilterEnabled);

            Assert.IsTrue(vm.TryEnableAdultFilter(Password, Password, out error));
            Assert.IsNull(error);
            Assert.IsTrue(vm.AdultFilterEnabled);
            Assert.IsTrue(vm.AdultFilterConfigured);
            Assert.IsNull(vm.Validate());
            Assert.IsTrue(VodAdultProtection.VerifyPassword(vm.BuildSaveConfig(), Password));

            Assert.IsFalse(vm.TryDisableAdultFilter("", out error));
            Assert.IsFalse(vm.TryDisableAdultFilter("Wr0ngPass!2026", out error));
            Assert.IsNotNull(error);
            Assert.IsTrue(vm.AdultFilterEnabled);
            Assert.IsFalse(vm.TryChangeAdultPassword("Wr0ngPass!2026", NewPassword, NewPassword, out error));
            Assert.IsTrue(vm.AdultFilterEnabled);
            Assert.IsFalse(vm.TryChangeAdultPassword(Password, "short", "short", out error));
            Assert.IsFalse(vm.TryChangeAdultPassword(Password, NewPassword, Password, out error));
            Assert.IsTrue(VodAdultProtection.VerifyPassword(vm.BuildSaveConfig(), Password), "failed changes must not alter the draft");
            Assert.IsTrue(vm.TryChangeAdultPassword(Password, NewPassword, NewPassword, out error));
            Assert.IsTrue(VodAdultProtection.VerifyPassword(vm.BuildSaveConfig(), NewPassword));
            Assert.IsFalse(VodAdultProtection.VerifyPassword(vm.BuildSaveConfig(), Password));

            Assert.IsFalse(vm.TryDisableAdultFilter(Password, out error));
            Assert.IsTrue(vm.AdultFilterEnabled);
            Assert.IsTrue(vm.TryDisableAdultFilter(NewPassword, out error));
            Assert.IsFalse(vm.AdultFilterEnabled);
            Assert.IsFalse(vm.BuildSaveConfig().AdultFilterEnabled);
            Assert.IsFalse(VodAdultProtection.IsActive(vm.BuildSaveConfig()));
        }

        [TestMethod]
        public void InvalidPersistedCredential_CannotBeSavedAsEnabled()
        {
            var vm = new SettingsVodViewModel();
            vm.LoadFrom(new VodSettings { AdultFilterEnabled = true, AdultPasswordIterations = 1000 });
            Assert.IsFalse(vm.AdultFilterConfigured);
            Assert.IsNotNull(vm.Validate());
        }

        [TestMethod]
        public void MetadataFilter_BlocksAdultMetadata_ButKeepsOrdinaryTitles()
        {
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "伦理片" }));
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "韩国伦理" }));
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "擦边短剧" }));
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "SWAG 合集" }));
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "某女优作品合集" }));
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "剧情 / 爱情", CategoryName = "伦理片" }),
                "the site category must be checked even when vod_class replaces the display genre");
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "剧情 / 爱情", CategoryName = "港台三级" }));
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "剧情 / 爱情", CategoryName = "写真热舞" }));
            Assert.IsTrue(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "剧情 / 爱情", CategoryName = "西方伦理" }));
            Assert.IsFalse(VodAdultContentFilter.IsAdult(new VodItem { Title = "普通标题", TypeName = "剧情 / 爱情", CategoryName = "剧情片" }));
            var ordinary = new VodItem { Title = "肖申克的救赎", TypeName = "剧情片", CategoryName = "剧情片", Remarks = "HD", Area = "美国", Description = "一部关于希望的电影" };
            Assert.IsFalse(VodAdultContentFilter.IsAdult(ordinary));
            Assert.IsFalse(VodAdultContentFilter.IsAdult(new VodItem { Title = "福利院的春天", TypeName = "剧情片", Actor = "Cosplay 爱好者" }),
                "broad category words must not hide ordinary titles or cast names");
            var filtered = VodAdultContentFilter.Filter(new[]
            {
                ordinary,
                new VodItem { Title = "被标记的内容", TypeName = "AV" }
            }, new VodSettings { AdultFilterEnabled = true });
            Assert.AreEqual(1, filtered.Count);
            Assert.AreEqual("肖申克的救赎", filtered[0].Title);
        }

        [TestMethod]
        public void Parsers_KeepSiteCategorySeparateFromDisplayGenre()
        {
            var site = new VodSite { Id = "a", Name = "片源 A", Api = "https://a.example/api", Format = VodSiteFormat.Json };
            const string json = "{\"list\":[{\"vod_id\":1,\"vod_name\":\"普通标题\",\"type_name\":\"伦理片\",\"vod_class\":\"剧情 / 爱情\"}]}";
            var jsonItem = AppleCmsJsonParser.Parse(json, site).Single();
            Assert.AreEqual("伦理片", jsonItem.CategoryName);
            Assert.AreEqual("剧情 / 爱情", jsonItem.TypeName);
            Assert.IsTrue(VodAdultContentFilter.IsAdult(jsonItem));

            const string xml = "<rss><list><video><vod_id>1</vod_id><vod_name>普通标题</vod_name><type_name>港台三级</type_name><vod_class>剧情 / 爱情</vod_class></video></list></rss>";
            var xmlItem = AppleCmsXmlParser.Parse(xml, site).Single();
            Assert.AreEqual("港台三级", xmlItem.CategoryName);
            Assert.IsTrue(VodAdultContentFilter.IsAdult(xmlItem));
        }

        [TestMethod]
        public async Task Aggregator_FiltersItemWhoseCategoryIsAdult_WhenDisplayGenreLooksNormal()
        {
            var settings = ActiveSettings(out var site);
            var provider = new ProtectionProvider { IncludeCategoryOnlyAdult = true };
            var aggregator = new VodAggregator(_ => provider);
            VodAdultProtection.SetPassword(settings, Password);

            var result = await aggregator.SearchAsync(settings, "测试", false, CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "正常影片" }, result.Items.Select(i => i.Title).ToArray());
            Assert.AreEqual("伦理片", provider.LastCategoryName, "parser/provider must expose the site category to the filter");
        }

        [TestMethod]
        public async Task CategoryBrowsing_HidesAdultSubCategoriesAndNeverQueriesThem()
        {
            var settings = ActiveSettings(out var site);
            var provider = new ProtectionProvider { IncludeAdultCategories = true };
            var aggregator = new VodAggregator(_ => provider);
            VodAdultProtection.SetPassword(settings, Password);

            var result = await aggregator.LoadCategoryAsync(settings, "movie", 1, CancellationToken.None, "伦理");
            Assert.AreEqual(0, result.Items.Count);
            Assert.AreEqual(0, provider.CategoryCalls);
            CollectionAssert.DoesNotContain(result.SubCategories.Select(s => s.Name).ToList(), "伦理片");
            CollectionAssert.DoesNotContain(result.SubCategories.Select(s => s.Name).ToList(), "港台三级");
            CollectionAssert.Contains(result.SubCategories.Select(s => s.Name).ToList(), "动作片");
        }

        [TestMethod]
        public void AdultSource_IsExcludedOnlyWhileProtectionIsActive()
        {
            var settings = ActiveSettings(out var site);
            site.IsAdult = true;
            Assert.IsTrue(settings.Clone().Sites[0].IsAdult, "the source flag must survive settings cloning");
            Assert.AreEqual(1, settings.GetAvailableSites().Count);

            var vm = new SettingsVodViewModel();
            vm.LoadFrom(settings);
            Assert.IsTrue(vm.Sites[0].IsAdult);
            Assert.IsTrue(vm.BuildSaveConfig().Sites[0].IsAdult);

            VodAdultProtection.SetPassword(settings, Password);
            Assert.AreEqual(0, settings.GetAvailableSites().Count, "an explicit adult source must not be queried while protection is active");
            Assert.AreEqual(1, settings.GetEnabledSites().Count, "the explicit flag must remain editable in settings");
        }

        [TestMethod]
        public async Task Aggregator_FiltersSearchCacheLatestAndDetail()
        {
            var settings = ActiveSettings(out var site);
            var provider = new ProtectionProvider();
            var aggregator = new VodAggregator(_ => provider);
            var ct = CancellationToken.None;

            var unfiltered = await aggregator.SearchAsync(settings, "测试", false, ct);
            CollectionAssert.AreEquivalent(new[] { "正常影片", "标记影片" }, unfiltered.Items.Select(i => i.Title).ToArray());

            VodAdultProtection.SetPassword(settings, Password);
            var filtered = await aggregator.SearchAsync(settings, "测试", false, ct);
            Assert.AreEqual("正常影片", string.Join("|", filtered.Items.Select(i => i.Title)), "an existing cache entry must never bypass filtering");
            var latest = await aggregator.LoadLatestAsync(settings, site.Id, ct);
            Assert.AreEqual("正常影片", string.Join("|", latest.Items.Select(i => i.Title)));
            var category = await aggregator.LoadCategoryAsync(settings, "movie", 1, ct);
            Assert.AreEqual("正常影片", string.Join("|", category.Items.Select(i => i.Title)));
            Assert.IsNull(await aggregator.LoadDetailAsync(settings, new VodSourceRef { SiteId = site.Id, SiteName = site.Name, VodId = "marked" }, ct));
            Assert.IsNotNull(await aggregator.LoadDetailAsync(settings, new VodSourceRef { SiteId = site.Id, SiteName = site.Name, VodId = "safe" }, ct));
            Assert.IsTrue(provider.DetailCalls > 0, "the detail check must exercise the provider");
        }

        [TestMethod]
        public async Task Aggregator_DoesNotQueryExplicitAdultSources_WhileProtectionIsActive()
        {
            var settings = ActiveSettings(out var normal);
            settings.Sites.Add(new VodSite { Id = "adult", Name = "成人源", Api = "https://adult.example/api", Enabled = true, IsAdult = true, Order = 1 });
            var provider = new ProtectionProvider();
            var aggregator = new VodAggregator(_ => provider);

            var unfiltered = await aggregator.SearchAsync(settings, "测试", false, CancellationToken.None);
            CollectionAssert.AreEquivalent(new[] { "a", "adult" }, provider.SearchSites.ToArray());
            CollectionAssert.AreEquivalent(new[] { "a", "adult" }, unfiltered.Statuses.Select(s => s.SiteId).ToArray());

            provider.SearchSites.Clear();
            VodAdultProtection.SetPassword(settings, Password);
            var filtered = await aggregator.SearchAsync(settings, "测试", false, CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "a" }, provider.SearchSites.ToArray(), "the adult site must never receive a search request");
            CollectionAssert.AreEqual(new[] { "a" }, filtered.Statuses.Select(s => s.SiteId).ToArray());
            Assert.AreEqual("正常影片", string.Join("|", filtered.Items.Select(i => i.Title)));

            provider.SearchSites.Clear();
            var latest = await aggregator.LoadLatestAsync(settings, null, CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "a" }, provider.SearchSites.ToArray());
            Assert.AreEqual("正常影片", string.Join("|", latest.Items.Select(i => i.Title)));
        }

        [TestMethod]
        public async Task WebController_HidesProtectedLibraryAndInvalidatesOldHandles()
        {
            var settings = ActiveSettings(out var site);
            var provider = new ProtectionProvider();
            var aggregator = new VodAggregator(_ => provider);
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-adult-protection-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var resume = new VodResumeStore(Path.Combine(dir, "resume.json"));
            var favorites = new VodFavoriteStore(Path.Combine(dir, "favorites.json"));
            resume.Save("标记历史", site.Id, site.Name, "marked", "https://a.example/detail/marked", 0, 0, 42, year: "2026", typeName: "伦理片");
            resume.Save("正常历史", site.Id, site.Name, "safe", "https://a.example/detail/safe", 0, 0, 12, year: "2026", typeName: "剧情片");
            var controller = new VodWebController(() => settings, aggregator, resumeStore: resume, favoritesStore: favorites, douban: new ProtectionDouban());

            var initialSearch = await Call(controller, new { action = "vodSearch", q = "测试", page = 1 });
            Assert.IsTrue(initialSearch.Ok, initialSearch.Code);
            var adults = initialSearch.Data!.Value.GetProperty("items").EnumerateArray().ToArray();
            Assert.AreEqual(2, adults.Length);
            var adultId = adults.Single(i => i.GetProperty("title").GetString() == "标记影片").GetProperty("id").GetString();
            var normalId = adults.Single(i => i.GetProperty("title").GetString() == "正常影片").GetProperty("id").GetString();
            var favoriteBefore = await Call(controller, new { action = "vodFavorite", id = adultId });
            Assert.IsTrue(favoriteBefore.Ok, favoriteBefore.Code);
            var normalFavoriteBefore = await Call(controller, new { action = "vodFavorite", id = normalId });
            Assert.IsTrue(normalFavoriteBefore.Ok, normalFavoriteBefore.Code);
            var stateBefore = await Call(controller, new { action = "vodState" });
            var revisionBefore = stateBefore.Data!.Value.GetProperty("filterRevision").GetInt64();

            VodAdultProtection.SetPassword(settings, Password);
            controller.RefreshProtection();

            var config = await Call(controller, new { action = "vodConfig" });
            Assert.IsTrue(config.Data!.Value.GetProperty("adultFilterEnabled").GetBoolean());
            var configJson = config.Data.Value.GetRawText();
            Assert.IsFalse(configJson.Contains(settings.AdultPasswordHash, StringComparison.Ordinal));
            Assert.IsFalse(configJson.Contains(settings.AdultPasswordSalt, StringComparison.Ordinal));
            Assert.IsFalse(configJson.Contains(Password, StringComparison.Ordinal));

            var library = await Call(controller, new { action = "vodLibrary" });
            Assert.IsTrue(library.Ok, library.Code);
            var favoritesTitles = library.Data!.Value.GetProperty("favorites").EnumerateArray().Select(x => x.GetProperty("title").GetString()).ToArray();
            var historyTitles = library.Data.Value.GetProperty("history").EnumerateArray().Select(x => x.GetProperty("title").GetString()).ToArray();
            CollectionAssert.AreEqual(new[] { "正常影片" }, favoritesTitles);
            CollectionAssert.AreEqual(new[] { "正常历史" }, historyTitles);

            var search = await Call(controller, new { action = "vodSearch", q = "测试", page = 1 });
            Assert.IsTrue(search.Ok, search.Code);
            CollectionAssert.AreEqual(new[] { "正常影片" }, search.Data!.Value.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("title").GetString()).ToArray());
            var oldHandle = await Call(controller, new { action = "vodOpen", id = adultId });
            Assert.IsFalse(oldHandle.Ok);
            Assert.IsTrue(oldHandle.Code == "item_expired" || oldHandle.Code == "content_blocked");
            var oldFavorite = await Call(controller, new { action = "vodFavorite", id = adultId });
            Assert.IsFalse(oldFavorite.Ok);
            var rank = await Call(controller, new { action = "vodRank", page = 1 });
            Assert.IsTrue(rank.Ok, rank.Code);
            CollectionAssert.AreEqual(new[] { "正常榜单影片" }, rank.Data!.Value.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("title").GetString()).ToArray());
            var state = await Call(controller, new { action = "vodState" });
            Assert.IsTrue(state.Data!.Value.GetProperty("adultFilterEnabled").GetBoolean());
            Assert.IsTrue(state.Data.Value.GetProperty("filterRevision").GetInt64() > revisionBefore);

            VodAdultProtection.Disable(settings);
            controller.RefreshProtection();
            var restored = await Call(controller, new { action = "vodSearch", q = "测试", page = 1 });
            Assert.IsTrue(restored.Ok, restored.Code);
            Assert.AreEqual(2, restored.Data!.Value.GetProperty("items").GetArrayLength(), "disabling must make ordinary discovery available again");
        }

        [TestMethod]
        public async Task WebController_AdultPrimarySource_FallsBackToAvailableSource()
        {
            var settings = ActiveSettings(out var primary);
            primary.IsAdult = true;
            var safe = new VodSite { Id = "safe", Name = "普通源", Api = "https://safe.example/api", Enabled = true, Order = 1 };
            settings.Sites.Add(safe);
            var aggregator = new VodAggregator(_ => new ProtectionProvider());
            var controller = new VodWebController(() => settings, aggregator);
            VodAdultProtection.SetPassword(settings, Password);
            controller.RefreshProtection();

            var config = await Call(controller, new { action = "vodConfig" });
            Assert.IsTrue(config.Ok, config.Code);
            Assert.AreEqual("safe", config.Data!.Value.GetProperty("primarySiteId").GetString());
            var catalog = await Call(controller, new { action = "vodCatalog" });
            Assert.IsTrue(catalog.Ok, catalog.Code);
            CollectionAssert.AreEqual(new[] { "普通源" }, catalog.Data!.Value.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("name").GetString()).ToArray());

            var adultSearch = await Call(controller, new { action = "vodSearch", q = "测试", siteIds = new[] { primary.Id } });
            Assert.IsFalse(adultSearch.Ok);
            Assert.AreEqual("source_unavailable", adultSearch.Code);

            var latest = await Call(controller, new { action = "vodHome" });
            Assert.IsTrue(latest.Ok, latest.Code);
            CollectionAssert.AreEqual(new[] { "safe" }, latest.Data!.Value.GetProperty("statuses").EnumerateArray().Select(s => s.GetProperty("siteId").GetString()).ToArray());
        }

        [TestMethod]
        public async Task WebController_RefreshProtection_DoesNotDeadlockWhileWorkerMarshalsToUiThread()
        {
            var settings = ActiveSettings(out _);
            VodAdultProtection.SetPassword(settings, Password);
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var host = new BlockingHost(entered, release);
            var controller = new VodWebController(() => settings, new VodAggregator(_ => new ProtectionProvider()), host: host, douban: new ProtectionDouban());

            // A WebSocket worker runs the first vod action: SyncAdultProtection marshals to the UI
            // thread (GetContext) and waits there.
            var request = Task.Run(() => Call(controller, new { action = "vodConfig" }));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)), "host GetContext should be invoked");
            try
            {
                // The UI thread saves settings at the same moment and pushes the protection state.
                // Holding _protectionGate across the dispatcher call used to deadlock this forever.
                var refresh = Task.Run(() => controller.RefreshProtection());
                Assert.IsTrue(refresh.Wait(TimeSpan.FromSeconds(5)), "RefreshProtection must not wait for the worker's UI marshaling");
            }
            finally
            {
                release.Set();
            }

            var config = await request;
            Assert.IsTrue(config.Ok, config.Code);
        }

        static VodSettings ActiveSettings(out VodSite site)
        {
            site = new VodSite { Id = "a", Name = "片源 A", Api = "https://a.example/api", Primary = true, Enabled = true, Order = 0, Format = VodSiteFormat.Json };
            var settings = new VodSettings
            {
                Enabled = true,
                LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
                PrimarySiteId = site.Id,
                PageSize = 10,
                TimeoutSeconds = 5,
                FallbackEnabled = false,
                Sort = VodSortMode.Relevance,
                Sites = new List<VodSite> { site }
            };
            return settings;
        }

        static async Task<(bool Ok, string? Code, JsonElement? Data)> Call(VodWebController controller, object request)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request));
            var reply = await controller.HandleAsync(doc.RootElement, CancellationToken.None);
            return (reply.Ok, reply.Code, reply.Ok && reply.Data != null
                ? JsonSerializer.SerializeToElement(reply.Data, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                : null);
        }

        sealed class ProtectionProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public int DetailCalls { get; private set; }
            public int CategoryCalls { get; private set; }
            public string LastCategoryName { get; private set; } = "";
            public List<string> SearchSites { get; } = new();
            public bool IncludeCategoryOnlyAdult { get; set; }
            public bool IncludeAdultCategories { get; set; }

            VodItem Item(VodSite site, string id, string title, string type) => new()
            {
                SiteId = site.Id, SiteName = site.Name, SiteOrder = site.Order, IsPrimarySite = site.Primary,
                VodId = id, Title = title, TypeName = type, Year = "2026", Format = VodSiteFormat.Json,
                DetailApiUrl = "https://a.example/detail/" + id, PlayUrl = "https://media.example/" + id + ".m3u8"
            };

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                SearchSites.Add(site.Id);
                var items = new List<VodItem>
                {
                    Item(site, "safe", "正常影片", "剧情片"),
                    Item(site, "marked", "标记影片", "伦理片")
                };
                if (IncludeCategoryOnlyAdult)
                {
                    var hidden = Item(site, "hidden", "普通标题", "剧情 / 爱情");
                    hidden = new VodItem
                    {
                        SiteId = hidden.SiteId, SiteName = hidden.SiteName, SiteOrder = hidden.SiteOrder, IsPrimarySite = hidden.IsPrimarySite,
                        VodId = hidden.VodId, Title = hidden.Title, TypeName = hidden.TypeName, CategoryName = "伦理片",
                        Year = hidden.Year, Format = hidden.Format, DetailApiUrl = hidden.DetailApiUrl, PlayUrl = hidden.PlayUrl
                    };
                    LastCategoryName = hidden.CategoryName;
                    items.Add(hidden);
                }
                return Task.FromResult<IReadOnlyList<VodItem>>(items);
            }

            public Task<IReadOnlyList<VodSiteCategory>> LoadCategoriesAsync(VodSite site, int timeoutSeconds, CancellationToken cancellationToken)
            {
                var list = new List<VodSiteCategory>
                {
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "1", Name = "电影" },
                    new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "101", Name = "动作片", ParentId = "1" }
                };
                if (IncludeAdultCategories)
                {
                    list.Add(new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "190", Name = "伦理片", ParentId = "1" });
                    list.Add(new VodSiteCategory { SiteId = site.Id, SiteName = site.Name, Id = "191", Name = "港台三级", ParentId = "1" });
                }
                return Task.FromResult<IReadOnlyList<VodSiteCategory>>(list);
            }

            public Task<IReadOnlyList<VodItem>> LoadCategoryAsync(VodSite site, string categoryId, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                CategoryCalls++;
                return SearchAsync(site, string.Empty, page, timeoutSeconds, cancellationToken);
            }

            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeoutSeconds, CancellationToken cancellationToken)
            {
                DetailCalls++;
                var item = vodId == "marked" ? Item(site, "marked", "标记影片", "伦理片") : Item(site, "safe", "正常影片", "剧情片");
                return Task.FromResult<VodItem?>(item);
            }
        }

        sealed class ProtectionDouban : IDoubanClient
        {
            public Task<DoubanSubject?> LookupAsync(VodSettings settings, string title, string year, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<DoubanSubject?>(null);

            public Task<IReadOnlyList<DoubanSubject>> LoadTop250Async(VodSettings settings, int start, int count, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<DoubanSubject>>(new[]
                {
                    new DoubanSubject { Id = "1", Rank = 1, Title = "标记影片", Year = "2026", Rating = "9.5", Type = "伦理片", Genres = "伦理片" },
                    new DoubanSubject { Id = "2", Rank = 2, Title = "正常榜单影片", Year = "2026", Rating = "9.4", Type = "movie" }
                });
        }

        sealed class BlockingHost : IVodDesktopHost
        {
            readonly ManualResetEventSlim _entered;
            readonly ManualResetEventSlim _release;

            public BlockingHost(ManualResetEventSlim entered, ManualResetEventSlim release)
            {
                _entered = entered;
                _release = release;
            }

            public VodDesktopSnapshot GetSnapshot() => new(false, false, 0, 0, "", 0, "", "", false);
            public bool Start(VodPlaybackResult result) => false;
            public bool Pause() => false;
            public bool Resume() => false;
            public bool Seek(double seconds) => false;
            public bool Stop() => false;
            public bool ToggleFullscreen() => false;
            public bool SetVolume(double volume) => false;
            public bool ToggleMute() => false;

            public VodDesktopContext? GetContext()
            {
                _entered.Set();
                _release.Wait(TimeSpan.FromSeconds(10));
                return null;
            }

            public Task<bool> StepEpisodeAsync(int delta, CancellationToken cancellationToken) => Task.FromResult(false);
        }
    }
}
