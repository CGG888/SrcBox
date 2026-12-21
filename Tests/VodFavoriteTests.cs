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
    /// Offline coverage for VOD favorites: sidecar persistence, star synchronisation across the
    /// search/category/history/favorites surfaces and playback keeping the resource area open.
    /// </summary>
    [TestClass]
    public class VodFavoriteTests
    {
        [TestMethod]
        public void FavoriteStore_AddPersistsAndReloadsFullDetail()
        {
            var path = TempPath();
            try
            {
                var site = Site("a", primary: true);
                var item = Item(site, "星际穿越", "2014");
                var store = new VodFavoriteStore(path);

                Assert.IsFalse(store.IsFavorite("星际穿越"));
                Assert.IsTrue(store.Add(item), "the favorite file should be writable in the temp folder");
                Assert.IsTrue(File.Exists(path));
                Assert.IsTrue(store.IsFavorite("星际穿越"));

                var reloaded = new VodFavoriteStore(path);
                var saved = reloaded.All().Single();
                Assert.AreEqual("星际穿越", saved.Title);
                Assert.AreEqual("a", saved.SiteId);
                Assert.AreEqual("2014", saved.Year);
                Assert.AreEqual(item.DetailApiUrl, saved.DetailApiUrl);
                Assert.AreEqual(item.Pic, saved.PosterUrl);
                Assert.AreEqual(1, saved.Sources.Count);
                Assert.AreEqual(item.DetailApiUrl, saved.Sources[0].DetailApiUrl);
                Assert.IsFalse(string.IsNullOrEmpty(saved.AddedAt));

                var rebuilt = VodFavoriteStore.ToItem(saved);
                Assert.AreEqual("星际穿越", rebuilt.Title);
                Assert.AreEqual(item.DetailApiUrl, rebuilt.DetailApiUrl);
                Assert.AreEqual(1, rebuilt.SourceCount);
                Assert.AreEqual(1, rebuilt.Sources.Count);

                Assert.IsTrue(reloaded.Remove("星际穿越"));
                Assert.IsFalse(new VodFavoriteStore(path).IsFavorite("星际穿越"));
                Assert.AreEqual(0, new VodFavoriteStore(path).All().Count);
            }
            finally
            {
                DeleteQuietly(path);
            }
        }

        [TestMethod]
        public void FavoriteStore_SameTitleReplacesAndMovesToFront()
        {
            var path = TempPath();
            try
            {
                var site = Site("a", primary: true);
                var store = new VodFavoriteStore(path);

                Assert.IsTrue(store.Add(Item(site, "星际穿越", "2014")));
                Assert.IsTrue(store.Add(Item(site, "盗梦空间", "2010")));
                Assert.IsTrue(store.Add(Item(site, "星际穿越", "2014 重映")));

                var all = new VodFavoriteStore(path).All();
                Assert.AreEqual(2, all.Count);
                Assert.AreEqual("星际穿越", all[0].Title);
                Assert.AreEqual("2014 重映", all[0].Year, "re-adding refreshes the saved payload");
                Assert.AreEqual("盗梦空间", all[1].Title);
            }
            finally
            {
                DeleteQuietly(path);
            }
        }

        [TestMethod]
        public void FavoriteStore_UnreadableFileFallsBackToEmptyAndRecovers()
        {
            var path = TempPath();
            try
            {
                File.WriteAllText(path, "{ this is not json");
                var store = new VodFavoriteStore(path);

                Assert.AreEqual(0, store.All().Count);
                Assert.IsFalse(store.IsFavorite("星际穿越"));

                Assert.IsTrue(store.Add(Item(Site("a", primary: true), "星际穿越", "2014")));
                Assert.IsTrue(new VodFavoriteStore(path).IsFavorite("星际穿越"));
            }
            finally
            {
                DeleteQuietly(path);
            }
        }

        [TestMethod]
        public void FavoriteStore_WriteFailureRollsBackInMemoryState()
        {
            var blocker = TempPath();
            try
            {
                File.WriteAllText(blocker, "a file where the favorites folder would go");
                var unwritable = Path.Combine(blocker, "vod_favorites.json");
                var store = new VodFavoriteStore(unwritable);

                Assert.IsFalse(store.Add(Item(Site("a", primary: true), "星际穿越", "2014")));
                Assert.IsFalse(store.IsFavorite("星际穿越"), "a failed save must not leave a phantom favorite");
                Assert.AreEqual(0, store.All().Count);
            }
            finally
            {
                DeleteQuietly(blocker);
            }
        }

        [TestMethod]
        public async Task Dock_FavoriteToggle_PersistsAndSyncsEveryList()
        {
            var path = TempPath();
            try
            {
                var site = Site("a", primary: true);
                var settings = Settings(new[] { site });
                var provider = new StubProvider((s, _) => new[] { Item(s, "星际穿越", "2014") });
                var store = new VodFavoriteStore(path);
                var vm = CreateVm(settings, provider, store);
                vm.SetHistory(new[] { HistoryEntry() });

                vm.SearchText = "星际";
                await vm.SearchNowAsync();
                Assert.AreEqual(1, vm.Cards.Count, "status: " + vm.StatusText);

                var card = vm.Cards[0];
                var history = vm.HistoryItems[0];
                Assert.IsFalse(card.IsFavorite);
                Assert.IsFalse(history.IsFavorite);
                var emptyTooltip = card.FavoriteToolTip;

                vm.ToggleFavoriteCommand.Execute(card);

                Assert.IsTrue(card.IsFavorite);
                Assert.IsTrue(history.IsFavorite, "history rows mirror the same title state");
                Assert.AreNotEqual(emptyTooltip, card.FavoriteToolTip);
                Assert.IsTrue(new VodFavoriteStore(path).IsFavorite("星际穿越"), "the toggle is persisted immediately");

                await vm.SearchNowAsync();
                card = vm.Cards[0];
                Assert.IsTrue(card.IsFavorite, "freshly loaded search cards read the stored state");

                vm.ShowFavoritesCommand.Execute(null);
                Assert.IsTrue(vm.IsFavoritesView);
                Assert.IsFalse(vm.IsSearchView);
                Assert.IsTrue(vm.HasFavorites);
                Assert.IsFalse(vm.ShowFavoritesEmpty);
                Assert.AreEqual(1, vm.FavoriteCards.Count);
                Assert.AreEqual("星际穿越", vm.FavoriteCards[0].Title);
                Assert.IsTrue(vm.FavoriteCards[0].IsFavorite);
                StringAssert.Contains(vm.StatusText, "1");

                vm.ToggleFavoriteCommand.Execute(vm.FavoriteCards[0]);

                Assert.AreEqual(0, vm.FavoriteCards.Count);
                Assert.IsFalse(vm.HasFavorites);
                Assert.IsTrue(vm.ShowFavoritesEmpty);
                Assert.IsFalse(card.IsFavorite);
                Assert.IsFalse(history.IsFavorite);
                Assert.IsFalse(new VodFavoriteStore(path).IsFavorite("星际穿越"));
                StringAssert.Contains(vm.StatusText, "0");
            }
            finally
            {
                DeleteQuietly(path);
            }
        }

        [TestMethod]
        public void Dock_FavoriteFromHistoryOpensSavedDetailAndRemoveRaisesRequest()
        {
            var path = TempPath();
            try
            {
                var settings = Settings(new[] { Site("a", primary: true) });
                var store = new VodFavoriteStore(path);
                var vm = CreateVm(settings, null, store);
                vm.SetHistory(new[] { HistoryEntry() });
                var row = vm.HistoryItems[0];

                VodHistoryItem? removed = null;
                vm.HistoryRemoveRequested += item => removed = item;
                vm.RemoveHistoryCommand.Execute(row);
                Assert.AreSame(row, removed);

                vm.ToggleFavoriteCommand.Execute(row);
                Assert.IsTrue(row.IsFavorite);
                var saved = new VodFavoriteStore(path).All().Single();
                Assert.AreEqual("星际穿越", saved.Title);
                Assert.AreEqual("a", saved.SiteId);
                Assert.AreEqual("2014", saved.Year);
                Assert.AreEqual("https://a.example/api.php/provide/vod?ac=detail&ids=a-1", saved.DetailApiUrl);
                Assert.AreEqual("https://img.example/poster.jpg", saved.PosterUrl);
                Assert.AreEqual(1, saved.Sources.Count);

                vm.ShowFavoritesCommand.Execute(null);
                VodDockCard? opened = null;
                vm.OpenDetailRequested += card => opened = card;
                vm.OpenCardCommand.Execute(vm.FavoriteCards[0]);
                Assert.IsNotNull(opened);
                Assert.AreEqual("星际穿越", opened!.Title);
                Assert.AreEqual(saved.DetailApiUrl, opened.Item.DetailApiUrl);
                Assert.AreEqual("https://img.example/poster.jpg", opened.Item.Pic);
            }
            finally
            {
                DeleteQuietly(path);
            }
        }

        [TestMethod]
        public void Dock_BottomMode_PlayingKeepsExpandedAreaAndRespectsUserCollapse()
        {
            var path = TempPath();
            try
            {
                var site = Site("a", primary: true);
                var vm = CreateVm(Settings(new[] { site }), null, new VodFavoriteStore(path));
                Assert.IsFalse(vm.IsDrawer);
                vm.ResourceCommand.Execute(null);
                Assert.IsTrue(vm.IsExpanded);
                Assert.IsTrue(vm.ShowBottomDock);
                Assert.AreEqual(410d, vm.DockHeight);

                vm.SetNowPlaying(Item(site, "星际穿越", "2014"), 1, "a");
                Assert.IsTrue(vm.IsVodPlaying);
                Assert.IsTrue(vm.IsExpanded, "starting playback must not collapse the bottom resource area");
                Assert.IsTrue(vm.ShowBottomDock);
                Assert.IsTrue(vm.IsBrowsingWhilePlaying);
                Assert.AreEqual(410d, vm.DockHeight);

                vm.CollapseCommand.Execute(null);
                Assert.IsFalse(vm.IsExpanded);
                Assert.IsFalse(vm.ShowBottomDock);
                Assert.IsFalse(vm.IsBrowsingWhilePlaying);
                Assert.IsTrue(vm.IsVodPlaying);
                Assert.AreEqual(0d, vm.DockHeight);

                vm.SetNowPlaying(Item(site, "星际穿越", "2014"), 2, "a");
                Assert.IsFalse(vm.IsExpanded, "a new episode must not reopen a panel the user collapsed");
                Assert.IsFalse(vm.ShowBottomDock);
                Assert.AreEqual(0d, vm.DockHeight);

                vm.ClearNowPlaying();
                Assert.IsFalse(vm.IsVodPlaying);
                Assert.IsFalse(vm.IsBrowsingWhilePlaying);
                Assert.IsFalse(vm.IsExpanded);
            }
            finally
            {
                DeleteQuietly(path);
            }
        }

        [TestMethod]
        public void Dock_DrawerPanel_LoadsXamlAndRendersFavoritesOnStaThread()
        {
            var path = TempPath();
            Exception? failure = null;
            using var done = new ManualResetEventSlim(false);
            try
            {
                var thread = new Thread(() =>
                {
                    try
                    {
                        var settings = Settings(new[] { Site("a", primary: true) });
                        settings.DockPosition = VodDockPosition.Drawer;
                        var store = new VodFavoriteStore(path);
                        store.Add(Item(Site("a", primary: true), "星际穿越", "2014"));
                        var vm = CreateVm(settings, null, store);
                        vm.IsExpanded = true;
                        vm.ShowFavoritesCommand.Execute(null);
                        Assert.AreEqual(1, vm.FavoriteCards.Count);

                        var panel = new LibmpvIptvClient.Controls.Vod.VodDrawerPanel { DataContext = vm };
                        panel.Measure(new System.Windows.Size(380, 720));
                        panel.Arrange(new System.Windows.Rect(0, 0, 380, 720));
                        panel.UpdateLayout();

                        var dock = new LibmpvIptvClient.Controls.Vod.VodDockView { DataContext = vm };
                        dock.Measure(new System.Windows.Size(1200, 410));
                        dock.Arrange(new System.Windows.Rect(0, 0, 1200, 410));
                        dock.UpdateLayout();
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                    finally
                    {
                        done.Set();
                    }
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.IsBackground = true;
                thread.Start();

                Assert.IsTrue(done.Wait(TimeSpan.FromSeconds(30)), "the WPF resource area did not finish loading");
                Assert.IsNull(failure, failure?.ToString());
            }
            finally
            {
                DeleteQuietly(path);
            }
        }

        static string TempPath()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-vod-fav-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "vod_favorites.json");
        }

        static void DeleteQuietly(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                    Directory.Delete(dir);
            }
            catch
            {
                // Best-effort cleanup only.
            }
        }

        static VodResumeEntry HistoryEntry() => new VodResumeEntry
        {
            Key = "xingjichuanyue",
            Title = "星际穿越",
            SiteId = "a",
            SiteName = "a",
            VodId = "a-1",
            DetailApiUrl = "https://a.example/api.php/provide/vod?ac=detail&ids=a-1",
            PosterUrl = "https://img.example/poster.jpg",
            Year = "2014",
            TypeName = "科幻",
            Remarks = "HD",
            Description = "宇航员穿越虫洞寻找新家园。",
            EpisodeIndex = 4,
            Seconds = 75,
            UpdatedAt = DateTime.UtcNow.ToString("O")
        };

        static VodDockViewModel CreateVm(VodSettings settings, StubProvider? provider = null, VodFavoriteStore? store = null)
        {
            provider ??= new StubProvider((_, _) => Array.Empty<VodItem>());
            var aggregator = new VodAggregator(_ => provider);
            store ??= new VodFavoriteStore(Path.Combine(Path.GetTempPath(), "srcbox-vod-fav-" + Guid.NewGuid().ToString("N") + ".json"));
            return new VodDockViewModel(() => settings, aggregator, TimeSpan.FromMilliseconds(1), null, store);
        }

        static VodSettings Settings(IEnumerable<VodSite> sites)
        {
            var list = sites.ToList();
            return new VodSettings
            {
                Enabled = true,
                LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
                PrimarySiteId = list.FirstOrDefault(s => s.Primary)?.Id ?? string.Empty,
                Sites = list
            };
        }

        static VodSite Site(string id, bool primary = false, int order = 0) => new VodSite
        {
            Id = id,
            Name = id,
            Api = "https://" + id + ".example/api.php/provide/vod",
            Format = VodSiteFormat.Json,
            Enabled = true,
            Primary = primary,
            Order = order
        };

        static VodItem Item(VodSite site, string title, string year) => new VodItem
        {
            SiteId = site.Id,
            SiteName = site.Name,
            SiteOrder = site.Order,
            IsPrimarySite = site.Primary,
            Format = site.Format,
            VodId = site.Id + "-" + title,
            Title = title,
            Year = year,
            TypeName = "科幻",
            Remarks = "HD",
            Pic = "https://img.example/" + site.Id + "-" + title + ".jpg",
            Description = "简介",
            DetailApiUrl = $"https://{site.Id}.example/api.php/provide/vod?ac=detail&ids={site.Id}-{title}"
        };

        sealed class StubProvider : IVodProvider
        {
            readonly Func<VodSite, string, IReadOnlyList<VodItem>> _respond;

            public StubProvider(Func<VodSite, string, IReadOnlyList<VodItem>> respond) => _respond = respond;

            public VodSiteFormat Format => VodSiteFormat.Json;

            public Task<IReadOnlyList<VodItem>> SearchAsync(
                VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult(_respond(site, keyword));
        }
    }
}
