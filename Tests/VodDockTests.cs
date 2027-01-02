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
    /// Offline coverage for the dock view model: visibility gating, site filtering, primary-only,
    /// empty states and failure reporting. Providers are stubs, so no network is touched.
    /// </summary>
    [TestClass]
    public class VodDockTests
    {
        [TestMethod]
        public void Dock_IsHiddenWhenDisabled()
        {
            var settings = Settings(new VodSite[0]);
            var vm = NewDock(settings);

            Assert.IsFalse(vm.IsVisible);
            Assert.IsFalse(vm.HasSearchText);
        }

        [TestMethod]
        public void Dock_IsHiddenWhenNoSiteIsEnabled()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.Sites.ForEach(s => s.Enabled = false);
            var vm = NewDock(settings);

            Assert.IsFalse(vm.IsVisible);
        }

        [TestMethod]
        public void Dock_WithoutConsent_IsHiddenAndResourceCommandIsIgnored()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.LegalConsentVersion = 0;
            var vm = NewDock(settings);

            Assert.IsFalse(vm.IsVisible, "without consent the VOD UI must stay hidden");
            Assert.IsTrue(vm.CanShowEntry, "the toolbar button must stay clickable so the host can show the consent notice");

            vm.ResourceCommand.Execute(null);
            Assert.IsFalse(vm.IsExpanded);
            Assert.IsFalse(vm.ShowDock);
        }

        [TestMethod]
        public async Task Dock_Search_MergesSameTitleAcrossSites()
        {
            var a = Site("a", primary: true);
            var b = Site("b");
            var settings = Settings(new[] { a, b });
            var provider = new StubProvider((site, _) => new[] { Item(site, "星际穿越", "2014") });
            var vm = NewDock(settings, provider);

            vm.SearchText = "星际";
            await vm.SearchNowAsync();

            Assert.IsTrue(vm.IsVisible);
            Assert.AreEqual(1, vm.Cards.Count, "状态：" + vm.StatusText);
            Assert.AreEqual(2, vm.Cards[0].Item.SourceCount);
            Assert.IsTrue(vm.HasResults);
            Assert.IsTrue(vm.HasSearched);
            Assert.IsTrue(vm.StatusText.Contains("1"));
        }

        [TestMethod]
        public void Dock_DrawerMode_UsesToolbarResourceButtonAndReservesNoBottomBar()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.DockPosition = VodDockPosition.Drawer;
            var vm = NewDock(settings);

            Assert.IsTrue(vm.IsDrawer);
            Assert.IsTrue(vm.IsVisible);
            Assert.IsFalse(vm.IsExpanded);
            Assert.IsFalse(vm.ShowDock);
            Assert.IsFalse(vm.ShowBottomDock);
            Assert.IsFalse(vm.DrawerVisible);
            Assert.AreEqual(0d, vm.DockHeight, "drawer mode has no compact bar below the player");
            Assert.AreEqual(380d, vm.DockWidth, "the standalone panel width is fixed");

            vm.ResourceCommand.Execute(null);
            Assert.IsTrue(vm.IsExpanded, "the toolbar VOD resources button opens the drawer");
            Assert.IsTrue(vm.DrawerVisible);
            Assert.IsTrue(vm.ShowDock);
            Assert.IsFalse(vm.ShowBottomDock, "drawer mode never shows the bottom dock view");
            Assert.AreEqual(0d, vm.DockHeight);

            vm.ResourceCommand.Execute(null);
            Assert.IsFalse(vm.IsExpanded);
            Assert.IsFalse(vm.DrawerVisible);
            Assert.IsFalse(vm.ShowDock);

            vm.ExpandCommand.Execute(null);
            Assert.IsTrue(vm.IsExpanded, "the header Expand action still works in the drawer");
            Assert.IsTrue(vm.DrawerVisible);
            Assert.AreEqual(0d, vm.DockHeight);

            vm.CollapseCommand.Execute(null);
            Assert.IsFalse(vm.IsExpanded);
            Assert.IsFalse(vm.DrawerVisible);

            settings.DockPosition = VodDockPosition.Bottom;
            vm.OnSettingsChanged();
            Assert.IsFalse(vm.IsDrawer);
            Assert.IsFalse(vm.DrawerVisible, "switching back to the bottom layout hides the side panel");
            Assert.IsTrue(double.IsNaN(vm.DockWidth));
            Assert.IsFalse(double.IsNaN(vm.DockHeight));
            Assert.AreEqual(0d, vm.DockHeight, "a closed bottom resource panel occupies no space");
            Assert.IsFalse(vm.ShowBottomDock);
        }

        [TestMethod]
        public void Dock_DrawerMode_SearchTextOpensPanelAndPlayingKeepsItOpen()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.DockPosition = VodDockPosition.Drawer;
            var vm = NewDock(settings);

            vm.SearchText = "星际";
            Assert.IsTrue(vm.IsExpanded, "typing in the search box reveals the side panel");
            Assert.IsTrue(vm.DrawerVisible);

            vm.SetNowPlaying(Item(Site("a", primary: true), "星际穿越", "2014"), 1, "巨量资源站");
            Assert.IsTrue(vm.IsExpanded, "starting playback must not collapse the resource area");
            Assert.IsTrue(vm.DrawerVisible);
            Assert.IsTrue(vm.IsBrowsingWhilePlaying);
            Assert.IsTrue(vm.IsVodPlaying);
            Assert.AreEqual(0d, vm.DockHeight, "drawer mode keeps no bottom state bar while playing");

            vm.ResourceCommand.Execute(null);
            Assert.IsFalse(vm.IsExpanded, "the toolbar button still closes the drawer on demand while playing");
            Assert.IsFalse(vm.DrawerVisible);
            Assert.IsFalse(vm.IsBrowsingWhilePlaying);
            Assert.IsFalse(vm.ShowBottomDock);
            Assert.AreEqual(0d, vm.DockHeight);

            vm.ResourceCommand.Execute(null);
            Assert.IsTrue(vm.DrawerVisible, "the toolbar button can reopen the drawer while playing");
            Assert.IsTrue(vm.IsVodPlaying);
        }

        [TestMethod]
        public void Dock_DrawerMode_AutoExpandOpensDrawerAndPositionSwitchReusesExpandedState()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.DockPosition = VodDockPosition.Drawer;
            settings.AutoExpand = true;
            var vm = NewDock(settings);

            Assert.IsTrue(vm.IsExpanded);
            Assert.IsTrue(vm.DrawerVisible);
            Assert.IsTrue(vm.ShowDock);
            Assert.IsFalse(vm.ShowBottomDock);
            Assert.AreEqual(0d, vm.DockHeight);

            settings.DockPosition = VodDockPosition.Bottom;
            vm.OnSettingsChanged();

            Assert.IsFalse(vm.IsDrawer);
            Assert.IsFalse(vm.DrawerVisible);
            Assert.IsTrue(vm.ShowBottomDock);
            Assert.IsTrue(vm.ShowDock);
            Assert.AreEqual(410d, vm.DockHeight, "auto-expand opens the resource area at the newly selected position");
        }

        [TestMethod]
        public void Dock_SettingsChange_KeepsUserExpandedStateWhenAutoExpandUnchanged()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            var vm = NewDock(settings);

            vm.ResourceCommand.Execute(null);
            Assert.IsTrue(vm.IsExpanded);

            settings.OnlyPrimary = true;
            vm.OnSettingsChanged();
            Assert.IsTrue(vm.IsExpanded, "saving unrelated settings must not reset the panel state");

            settings.AutoExpand = true;
            vm.OnSettingsChanged();
            vm.ResourceCommand.Execute(null);
            Assert.IsFalse(vm.IsExpanded);
            vm.OnSettingsChanged();
            Assert.IsFalse(vm.IsExpanded, "AutoExpand only applies when the setting itself changes");
        }

        [TestMethod]
        public void Dock_Notify_DoesNotForcePanelOpen()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.DockPosition = VodDockPosition.Drawer;
            var vm = NewDock(settings);
            vm.SetNowPlaying(Item(Site("a", primary: true), "漫长的季节", "2023"), 3, "量子资源");

            vm.Notify("请先设置片头或片尾");

            Assert.AreEqual("请先设置片头或片尾", vm.StatusText);
            Assert.IsFalse(vm.IsExpanded);
            Assert.IsFalse(vm.DrawerVisible);
        }

        [TestMethod]
        public async Task Dock_SiteFilter_QueriesOnlySelectedSite()
        {
            var a = Site("a", primary: true);
            var b = Site("b");
            var settings = Settings(new[] { a, b });
            var provider = new StubProvider((site, _) => new[] { Item(site, site.Id + " 标题", "2020") });
            var vm = NewDock(settings, provider);

            vm.SearchText = "标题";
            vm.SelectedSiteId = "b";
            await vm.SearchNowAsync();

            CollectionAssert.AreEqual(new[] { "b" }, provider.Calls.ToArray());
            Assert.AreEqual(1, vm.Cards.Count);
            Assert.AreEqual("b", vm.Cards[0].Item.SiteId);
        }

        [TestMethod]
        public async Task Dock_PrimaryOnly_DropsTitlesThePrimarySiteDoesNotHave()
        {
            var a = Site("a", primary: true);
            var b = Site("b");
            var settings = Settings(new[] { a, b });
            settings.OnlyPrimary = true;
            var provider = new StubProvider((site, _) =>
                site.Id == "a" ? Array.Empty<VodItem>() : new[] { Item(site, "只有副源有", "2021") });
            var vm = NewDock(settings, provider);

            vm.SearchText = "副源";
            await vm.SearchNowAsync();

            Assert.AreEqual(0, vm.Cards.Count);
            Assert.IsTrue(vm.HasSearched);
            Assert.IsTrue(vm.ShowEmpty);
        }

        [TestMethod]
        public async Task Dock_EmptyKeyword_LoadsPrimarySiteLatest()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.ShowPrimaryWhenEmpty = true;
            var vm = NewDock(settings, new StubProvider((site, _) => new[] { Item(site, "x", "2000") }));

            vm.ExpandCommand.Execute(null);
            await vm.SearchNowAsync();

            Assert.AreEqual(1, vm.Cards.Count, "空关键词时应有主源最新资源");
            Assert.IsFalse(vm.HasSearched, "最新列表不算搜索结果");
            Assert.IsFalse(string.IsNullOrEmpty(vm.StatusText));
        }

        [TestMethod]
        public async Task Dock_EmptyKeyword_ShowsTypeHintWhenLatestDisabled()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.ShowPrimaryWhenEmpty = false;
            var vm = NewDock(settings, new StubProvider((site, _) => new[] { Item(site, "x", "2000") }));

            vm.ExpandCommand.Execute(null);
            await vm.SearchNowAsync();

            Assert.AreEqual(0, vm.Cards.Count);
            Assert.IsFalse(vm.HasSearched);
            Assert.IsFalse(string.IsNullOrEmpty(vm.StatusText));
        }

        [TestMethod]
        public async Task Dock_FailedSite_IsReportedInsteadOfThrowing()
        {
            var a = Site("a", primary: true);
            var b = Site("b");
            var settings = Settings(new[] { a, b });
            var provider = new StubProvider((site, _) =>
            {
                if (site.Id == "b") throw new InvalidOperationException("boom");
                return new[] { Item(site, "可用的结果", "2019") };
            });
            var vm = NewDock(settings, provider);

            vm.SearchText = "结果";
            await vm.SearchNowAsync();

            Assert.AreEqual(1, vm.Cards.Count);
            StringAssert.Contains(vm.StatusText, "1");
        }

        [TestMethod]
        public void Dock_ManageCommand_RaisesManageSitesRequested()
        {
            var vm = NewDock(Settings(new[] { Site("a", primary: true) }));
            var raised = false;
            vm.ManageSitesRequested += () => raised = true;

            vm.ManageSitesCommand.Execute(null);

            Assert.IsTrue(raised);
        }

        [TestMethod]
        public async Task Dock_DisableSites_ClearsCardsAndHides()
        {
            var a = Site("a", primary: true);
            var settings = Settings(new[] { a });
            var vm = NewDock(settings, new StubProvider((site, _) => new[] { Item(site, "缓存结果", "2018") }));
            vm.SearchText = "缓存";
            await vm.SearchNowAsync();
            Assert.AreEqual(1, vm.Cards.Count);

            settings.Enabled = false;
            vm.OnSettingsChanged();

            Assert.IsFalse(vm.IsVisible);
            Assert.AreEqual(0, vm.Cards.Count);
            Assert.IsFalse(vm.HasSearched);
        }

        [TestMethod]
        public void Dock_Selection_ExposesAllSitesPlusOneChipPerSite()
        {
            var settings = Settings(new[] { Site("a", primary: true), Site("b") });
            var vm = NewDock(settings);

            Assert.AreEqual(3, vm.SiteFilters.Count);
            Assert.IsTrue(vm.IsAllSitesSelected);
            Assert.AreEqual("a", vm.SiteFilters[1].Id);
            Assert.IsTrue(vm.SiteFilters[1].IsPrimary);
        }

        [TestMethod]
        public void Dock_View_LoadsXamlAndFocusSearchSurvivesHiddenState()
        {
            Exception? failure = null;
            using var done = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                try
                {
                    var settings = Settings(new[] { Site("a", primary: true) });
                    var vm = NewDock(settings);
                    var view = new LibmpvIptvClient.Controls.Vod.VodDockView { DataContext = vm };
                    vm.IsExpanded = true;
                    view.FocusSearch();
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
            thread.Start();
            Assert.IsTrue(done.Wait(TimeSpan.FromSeconds(30)), "the dock view did not finish loading");
            thread.Join();
            Assert.IsNull(failure, failure?.ToString());
        }

        [TestMethod]
        public void Dock_ToggleBrowse_IsIgnoredWhileIdle()
        {
            var vm = NewDock(Settings(new[] { Site("a", primary: true) }));

            vm.ToggleBrowseCommand.Execute(null);
            vm.ToggleBrowseCommand.Execute(null);

            Assert.IsFalse(vm.IsBrowsingWhilePlaying);
            Assert.IsFalse(vm.IsExpanded);
        }

        [TestMethod]
        public void Dock_BottomResourcePanel_StartsClosedAndTogglesWithoutOccupyingSpace()
        {
            var vm = NewDock(Settings(new[] { Site("a", primary: true) }));

            Assert.IsTrue(vm.IsVisible);
            Assert.IsFalse(vm.ShowDock);
            Assert.IsFalse(vm.ShowBottomDock);
            Assert.AreEqual(0d, vm.DockHeight, "closed resource panel takes no space below the progress bar");

            vm.ResourceCommand.Execute(null);
            Assert.IsTrue(vm.IsExpanded);
            Assert.IsTrue(vm.ShowDock);
            Assert.IsTrue(vm.ShowBottomDock);
            Assert.AreEqual(410d, vm.DockHeight);

            vm.ResourceCommand.Execute(null);
            Assert.IsFalse(vm.IsExpanded);
            Assert.IsFalse(vm.ShowDock);
            Assert.IsFalse(vm.ShowBottomDock);
            Assert.AreEqual(0d, vm.DockHeight);
        }

        [TestMethod]
        public void Dock_ToggleBrowse_KeepsPlaybackAndCollapseResetsIt()
        {
            var site = Site("a", primary: true);
            var vm = NewDock(Settings(new[] { site }));
            vm.SetNowPlaying(Item(site, "星际穿越", "2014"), 3, "巨量资源站");

            vm.ToggleBrowseCommand.Execute(null);
            Assert.IsTrue(vm.IsBrowsingWhilePlaying);
            Assert.IsTrue(vm.IsExpanded);
            Assert.IsTrue(vm.IsVodPlaying, "browsing must not stop VOD playback");

            vm.ToggleBrowseCommand.Execute(null);
            Assert.IsFalse(vm.IsBrowsingWhilePlaying);
            Assert.IsFalse(vm.IsExpanded);
            Assert.IsTrue(vm.IsVodPlaying);

            vm.ToggleBrowseCommand.Execute(null);
            vm.CollapseCommand.Execute(null);
            Assert.IsFalse(vm.IsBrowsingWhilePlaying);
            Assert.IsFalse(vm.IsExpanded);

            vm.ToggleBrowseCommand.Execute(null);
            vm.ClearNowPlaying();
            Assert.IsFalse(vm.IsVodPlaying);
            Assert.IsFalse(vm.IsBrowsingWhilePlaying);
            Assert.IsTrue(vm.IsExpanded, "stopping VOD keeps the resource panel open");
            Assert.IsTrue(vm.ShowBottomDock);
            Assert.IsTrue(vm.ShowDock);
        }

        [TestMethod]
        public void Dock_DrawerMode_ClearNowPlayingKeepsOpenDrawer()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            settings.DockPosition = VodDockPosition.Drawer;
            var vm = NewDock(settings);

            vm.ResourceCommand.Execute(null);
            Assert.IsTrue(vm.DrawerVisible);

            vm.ClearNowPlaying();
            Assert.IsFalse(vm.IsVodPlaying);
            Assert.IsTrue(vm.IsExpanded, "stopping VOD must not close the right drawer");
            Assert.IsTrue(vm.DrawerVisible);
        }

        [TestMethod]
        public void Dock_HistoryTab_RefreshesOpensAndSearchTypingSwitchesBack()
        {
            var vm = NewDock(Settings(new[] { Site("a", primary: true) }));
            var refreshed = 0;
            VodHistoryItem? opened = null;
            vm.HistoryRefreshRequested += () => refreshed++;
            vm.HistoryOpenRequested += item => opened = item;

            vm.ShowHistoryCommand.Execute(null);
            Assert.IsTrue(vm.IsHistoryView);
            Assert.AreEqual(1, refreshed);
            Assert.IsTrue(vm.ShowHistoryEmpty);

            vm.SetHistory(new[]
            {
                new VodResumeEntry
                {
                    Title = "星际穿越", SiteId = "a", SiteName = "A", EpisodeIndex = 4,
                    Seconds = 75, UpdatedAt = DateTime.UtcNow.ToString("O")
                }
            });
            Assert.IsTrue(vm.HasHistory);
            Assert.IsFalse(vm.ShowHistoryEmpty);
            StringAssert.Contains(vm.HistoryItems[0].MetaLine, "第 5 集");
            StringAssert.Contains(vm.HistoryItems[0].MetaLine, "01:15");

            vm.HistoryOpenCommand.Execute(vm.HistoryItems[0]);
            Assert.IsNotNull(opened);
            Assert.AreEqual("星际穿越", opened!.Title);

            vm.SearchText = "星际";
            Assert.IsFalse(vm.IsHistoryView);
        }

        [TestMethod]
        public void Dock_HistoryRefresh_ReusesRowsAndRefreshesCardMetadata()
        {
            var vm = NewDock(Settings(new[] { Site("a", primary: true) }));
            var entry = new VodResumeEntry
            {
                Key = "xingjichuanyue", Title = "星际穿越", SiteId = "a", SiteName = "A",
                EpisodeIndex = 4, Seconds = 75, Remarks = "更新至 12 集",
                Description = "宇航员穿越虫洞寻找新家园。",
                UpdatedAt = DateTime.UtcNow.ToString("O")
            };

            vm.SetHistory(new[] { entry });
            var row = vm.HistoryItems[0];
            Assert.IsTrue(row.HasRemarks);
            Assert.AreEqual("更新至 12 集", row.Remarks);
            Assert.IsFalse(string.IsNullOrEmpty(row.ResumeHint));
            Assert.IsFalse(string.IsNullOrEmpty(row.UpdatedShortText));
            Assert.AreEqual("宇航员穿越虫洞寻找新家园。", row.Synopsis);

            var updated = new VodResumeEntry
            {
                Key = entry.Key, Title = entry.Title, SiteId = "a", SiteName = "A",
                EpisodeIndex = 5, Seconds = 610, Remarks = "全 30 集",
                Description = "更新后的简介。",
                UpdatedAt = DateTime.UtcNow.ToString("O")
            };
            vm.SetHistory(new[] { updated });

            Assert.AreEqual(1, vm.HistoryItems.Count);
            Assert.AreSame(row, vm.HistoryItems[0], "refresh should reuse the existing row instance");
            Assert.AreEqual("全 30 集", vm.HistoryItems[0].Remarks);
            Assert.AreEqual("更新后的简介。", vm.HistoryItems[0].Synopsis);
            StringAssert.Contains(vm.HistoryItems[0].MetaLine, "第 6 集");
            StringAssert.Contains(vm.HistoryItems[0].MetaLine, "10:10");
        }

        [TestMethod]
        public async Task Dock_RefreshCommand_HistoryViewReloadsHistoryInsteadOfSearching()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            var provider = new StubProvider((_, _) => Array.Empty<VodItem>());
            var vm = NewDock(settings, provider);
            vm.ShowHistoryCommand.Execute(null);

            var historyRefreshes = 0;
            var scrollResets = 0;
            vm.HistoryRefreshRequested += () => historyRefreshes++;
            vm.ScrollResetRequested += () => scrollResets++;
            StringAssert.Contains(vm.RefreshTooltip, "观看历史");

            vm.RefreshCommand.Execute(null);

            Assert.IsTrue(vm.IsRefreshing, "the shared button must enter its spinning state immediately");
            Assert.IsFalse(vm.CanRefresh);
            Assert.IsFalse(vm.RefreshCommand.CanExecute(null), "the command must block duplicate refreshes");
            Assert.AreEqual(1, historyRefreshes, "history refresh must ask the host to reload the resume store");
            Assert.IsTrue(scrollResets > 0, "history refresh must return to the top of the list");
            await WaitUntilAsync(() => !vm.IsRefreshing);
            Assert.IsTrue(vm.CanRefresh);
            Assert.AreEqual(0, provider.Calls.Count, "history refresh must not fall through to a search");
        }

        [TestMethod]
        public async Task Dock_RefreshCommand_SearchViewRunsTheSearchAgain()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            var provider = new StubProvider((site, _) => new[] { Item(site, "星际穿越", "2014") });
            var vm = NewDock(settings, provider);
            vm.IsExpanded = true;
            vm.SearchText = "星际";
            await vm.SearchNowAsync();
            await WaitUntilAsync(() => !vm.IsSearching && vm.Cards.Count == 1);
            var before = provider.Calls.Count;
            var scrollResets = 0;
            vm.ScrollResetRequested += () => scrollResets++;

            vm.RefreshCommand.Execute(null);

            // A fast runner can finish the whole refresh before Execute returns, so probe the
            // rerun instead of the transient busy flag (already covered by the delayed-view tests).
            await WaitUntilAsync(() => !vm.IsRefreshing && provider.Calls.Count > before);
            Assert.IsTrue(provider.Calls.Count > before, "search refresh must query the enabled sites again");
            Assert.AreEqual(1, vm.Cards.Count);
            Assert.IsTrue(scrollResets > 0, "search refresh must return to the first page at the top");
        }

        [TestMethod]
        public async Task Dock_RefreshCommand_FavoritesReloadsFromDisk()
        {
            var settings = Settings(new[] { Site("a", primary: true) });
            var path = Path.Combine(Path.GetTempPath(), "srcbox-vod-fav-refresh-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var site = Site("a", primary: true);
                var store = new VodFavoriteStore(path);
                var provider = new StubProvider((_, _) => Array.Empty<VodItem>());
                var vm = new VodDockViewModel(() => settings, new VodAggregator(_ => provider), TimeSpan.FromMilliseconds(1), null, store);
                vm.ShowFavoritesCommand.Execute(null);
                Assert.AreEqual(0, vm.FavoriteCards.Count);

                // Another SrcBox instance writes a favorite after this store cached its empty list.
                var other = new VodFavoriteStore(path);
                Assert.IsTrue(other.Add(Item(site, "星际穿越", "2014")));

                vm.RefreshCommand.Execute(null);
                Assert.IsTrue(vm.IsRefreshing);
                await WaitUntilAsync(() => vm.FavoriteCards.Count == 1);
                await WaitUntilAsync(() => !vm.IsRefreshing);
                Assert.AreEqual("星际穿越", vm.FavoriteCards[0].Title);
                Assert.IsTrue(vm.CanRefresh);
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }

        [TestMethod]
        public void Dock_RefreshTooltip_FollowsActiveTab()
        {
            var vm = NewDock(Settings(new[] { Site("a", primary: true) }));
            StringAssert.Contains(vm.RefreshTooltip, "搜索资源");

            vm.ShowHistoryCommand.Execute(null);
            StringAssert.Contains(vm.RefreshTooltip, "观看历史");

            vm.ShowFavoritesCommand.Execute(null);
            StringAssert.Contains(vm.RefreshTooltip, "收藏");

            vm.ShowCategoryCommand.Execute(null);
            StringAssert.Contains(vm.RefreshTooltip, "分类");
        }

        [TestMethod]
        public void Dock_OverflowingFilterRow_ShowsRailArrowsBesideNotOverTheChips()
        {
            Exception? failure = null;
            using var done = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                try
                {
                    var sites = Enumerable.Range(0, 12).Select(i => Site("s" + i, primary: i == 0)).ToArray();
                    var vm = NewDock(Settings(sites));
                    vm.IsExpanded = true;
                    var view = new LibmpvIptvClient.Controls.Vod.VodDockView { DataContext = vm, Width = 560, Height = 410 };
                    // Let the style triggers and item bindings settle on this bare STA thread.
                    var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    view.Measure(new System.Windows.Size(560, 410));
                    view.Arrange(new System.Windows.Rect(0, 0, 560, 410));
                    view.UpdateLayout();
                    dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    view.UpdateLayout();

                    var scroll = (System.Windows.Controls.ScrollViewer)view.FindName("SiteFiltersScroll");
                    var left = (System.Windows.Controls.Button)view.FindName("SiteFiltersScrollLeft");
                    var right = (System.Windows.Controls.Button)view.FindName("SiteFiltersScrollRight");
                    var rowGrid = (System.Windows.FrameworkElement)scroll.Parent;
                    Assert.IsTrue(scroll.ExtentWidth > scroll.ViewportWidth,
                        $"the 13 site chips should overflow at this width: extent={scroll.ExtentWidth} viewport={scroll.ViewportWidth} " +
                        $"scrollActual={scroll.ActualWidth} scrollVis={scroll.Visibility} viewVis={view.Visibility} " +
                        $"rowActual={rowGrid.ActualWidth} rowVis={rowGrid.Visibility} items={(scroll.Content as System.Windows.Controls.ItemsControl)?.Items.Count ?? -1} " +
                        $"vmVisible={vm.IsVisible} vmExpanded={vm.IsExpanded} showBottom={vm.ShowBottomDock} drawer={vm.IsDrawer} dockHeight={vm.DockHeight}");
                    Assert.AreEqual(System.Windows.Visibility.Visible, left.Visibility, "the left rail must appear for an overflowing row");
                    Assert.AreEqual(System.Windows.Visibility.Visible, right.Visibility, "the right rail must appear for an overflowing row");
                    Assert.IsFalse(left.IsEnabled, "the left arrow must be disabled at the start of the row");
                    Assert.IsTrue(right.IsEnabled, "the right arrow must be enabled while more chips are hidden");

                    var leftBounds = left.TransformToAncestor(view).TransformBounds(new System.Windows.Rect(0, 0, left.ActualWidth, left.ActualHeight));
                    var rightBounds = right.TransformToAncestor(view).TransformBounds(new System.Windows.Rect(0, 0, right.ActualWidth, right.ActualHeight));
                    var scrollBounds = scroll.TransformToAncestor(view).TransformBounds(new System.Windows.Rect(0, 0, scroll.ActualWidth, scroll.ActualHeight));
                    Assert.IsTrue(leftBounds.Right <= scrollBounds.Left + 0.5,
                        $"left rail {leftBounds} must end before the scroll viewport {scrollBounds}");
                    Assert.IsTrue(rightBounds.Left >= scrollBounds.Right - 0.5,
                        $"right rail {rightBounds} must start after the scroll viewport {scrollBounds}");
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
            thread.Start();
            Assert.IsTrue(done.Wait(TimeSpan.FromSeconds(30)), "the VOD view did not lay out");
            thread.Join();
            Assert.IsNull(failure, failure?.ToString());
        }

        static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (var i = 0; i < 300; i++)
            {
                if (condition()) return;
                await Task.Delay(10);
            }
            Assert.Fail("condition was not reached in time");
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
            DetailApiUrl = $"https://{site.Id}.example/api.php/provide/vod?ac=detail&ids={site.Id}-{title}"
        };

        static VodDockViewModel NewDock(VodSettings settings, StubProvider? provider = null)
        {
            provider ??= new StubProvider((site, _) => Array.Empty<VodItem>());
            var aggregator = new VodAggregator(_ => provider);
            return new VodDockViewModel(() => settings, aggregator, TimeSpan.FromMilliseconds(1));
        }

        sealed class StubProvider : IVodProvider
        {
            readonly Func<VodSite, string, IReadOnlyList<VodItem>> _respond;

            public StubProvider(Func<VodSite, string, IReadOnlyList<VodItem>> respond) => _respond = respond;

            public VodSiteFormat Format => VodSiteFormat.Json;

            public List<string> Calls { get; } = new();

            public Task<IReadOnlyList<VodItem>> SearchAsync(
                VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
            {
                Calls.Add(site.Id);
                return Task.FromResult(_respond(site, keyword));
            }
        }
    }
}
