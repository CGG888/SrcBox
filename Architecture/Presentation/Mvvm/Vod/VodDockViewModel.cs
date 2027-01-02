using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Vod;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod
{
    /// <summary>
    /// State and behaviour of the VOD aggregation dock that sits between the video surface and the
    /// transport bar. The view is a thin shell: every decision (debounce, site filter, primary-only,
    /// empty state) lives here so it can be unit tested without WPF.
    /// </summary>
    public sealed class VodDockViewModel : ViewModelBase
    {
        /// <summary>Optional site filter id; <c>null</c> means "all enabled sites".</summary>
        const string AllSites = "";

        readonly Func<VodSettings?> _settingsProvider;
        readonly VodAggregator _aggregator;
        readonly IDoubanClient? _douban;
        readonly VodFavoriteStore _favorites;
        readonly TimeSpan _debounce;

        internal VodFavoriteStore FavoriteStore => _favorites;

        readonly object _searchGate = new object();

        CancellationTokenSource? _debounceSearch;
        CancellationTokenSource? _runningSearch;
        int _searchGeneration;
        string _searchSignature = "";
        bool _settingsInitialized;
        bool _lastAutoExpand;

        bool _isVisible;
        bool _isExpanded;
        bool _isSearching;
        bool _isRefreshing;
        bool _hasSearched;
        string _statusText = string.Empty;
        string _searchStatus = string.Empty;
        string _searchText = string.Empty;
        string _categoryStatus = string.Empty;
        string _selectedCategoryKey = VodCategoryCatalog.All[0].Key;
        string _selectedSecondaryKey = string.Empty;
        int _categoryPage;
        bool _categoryHasMore;
        int _searchPage;
        bool _searchHasMore;
        bool _onlyPrimary;
        string _selectedSiteId = AllSites;
        bool _suppressSearch;
        int _yearIndex;
        int _regionIndex;
        int _genreIndex;
        readonly List<string> _yearTokens = new();
        readonly List<string> _regionTokens = new();
        readonly List<string> _genreTokens = new();

        public VodDockViewModel()
            : this(() => AppSettings.Current.Vod, VodAggregator.Instance, TimeSpan.FromMilliseconds(320), DoubanClient.Instance)
        {
        }

        public VodDockViewModel(Func<VodSettings?> settingsProvider, VodAggregator aggregator, TimeSpan? debounce = null, IDoubanClient? douban = null, VodFavoriteStore? favorites = null)
        {
            _settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
            _aggregator = aggregator ?? throw new ArgumentNullException(nameof(aggregator));
            _douban = douban;
            _favorites = favorites ?? new VodFavoriteStore();
            _debounce = debounce ?? TimeSpan.FromMilliseconds(320);
            _aggregator.SearchPatched += OnSearchPatched;

            Cards.CollectionChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(HasResults));
                OnPropertyChanged(nameof(ShowEmpty));
            };
            FavoriteCards.CollectionChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(HasFavorites));
                OnPropertyChanged(nameof(ShowFavoritesEmpty));
            };

            ExpandCommand = new RelayCommand(Expand, () => IsVisible);            CollapseCommand = new RelayCommand(Collapse);
            ClearSearchCommand = new RelayCommand(ClearSearch);
            SearchNowCommand = new RelayCommand(() => _ = SearchNowAsync());
            ManageSitesCommand = new RelayCommand(() =>
            {
                LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 打开采集站管理");
                ManageSitesRequested?.Invoke();
            });
            OpenPlaybackProxySettingsCommand = new RelayCommand(() =>
            {
                LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 打开点播代理设置");
                PlaybackProxySettingsRequested?.Invoke();
            });
            SelectSiteCommand = new RelayCommand<string?>(SelectSite);
            RefreshCommand = new RelayCommand(Refresh, () => !IsRefreshing);
            OpenCardCommand = new RelayCommand<VodDockCard?>(card =>
            {
                if (card == null) return;
                if (IsDoubanRankingItem(card.Item))
                {
                    OpenRankingInSearch(card);
                }
                else
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 打开点播详情 title={card.Title} site={card.Item.SiteName} siteId={card.Item.SiteId} sources={card.Item.SourceCount}");
                    OpenDetailRequested?.Invoke(card);
                }
            });
            NextEpisodeCommand = new RelayCommand(() =>
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 请求播放下一集 title={NowPlayingItem?.Title} episode={NowPlayingEpisode + 1}");
                NextEpisodeRequested?.Invoke();
            });
            BackToLiveCommand = new RelayCommand(() =>
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 请求返回直播 title={NowPlayingItem?.Title} episode={NowPlayingEpisode}");
                BackToLiveRequested?.Invoke();
            });
            ShowNowPlayingDetailCommand = new RelayCommand(() =>
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 请求查看正在播放详情 title={NowPlayingItem?.Title} episode={NowPlayingEpisode}");
                ShowNowPlayingDetailRequested?.Invoke();
            });
            ToggleBrowseCommand = new RelayCommand(ToggleBrowseWhilePlaying);
            OpenDrawerCommand = new RelayCommand(() =>
            {
                IsExpanded = true;
                _ = VodHttpClient.WarmupAsync(_settingsProvider());
            });
            CloseDrawerCommand = new RelayCommand(() => IsExpanded = false);
            ToggleDrawerCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
            ResourceCommand = new RelayCommand(() =>
            {
                var settings = _settingsProvider();
                if (settings == null || !settings.HasLegalConsent) return;
                IsExpanded = !IsExpanded;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 点击点播资源入口 layout={(IsDrawer ? "drawer" : "bottom")} expanded={IsExpanded} playing={IsVodPlaying}");
                if (IsExpanded && (IsCategoryView || !HasSearchText)) _ = LoadActiveViewAsync();
            });
            ShowSearchCommand = new RelayCommand(ShowSearch);
            ShowHistoryCommand = new RelayCommand(ShowHistory);
            ShowCategoryCommand = new RelayCommand(ShowCategory);
            ShowFavoritesCommand = new RelayCommand(ShowFavorites);
            ToggleFavoriteCommand = new RelayCommand<object?>(ToggleFavorite);
            SelectCategoryCommand = new RelayCommand<string?>(SelectCategory);
            SelectSecondaryCommand = new RelayCommand<string?>(SelectSecondary);
            LoadMoreCommand = new RelayCommand(LoadMore, () => CanLoadMore);
            FirstPageCommand = new RelayCommand(GoFirstPage, () => CanGoPrevPage);
            PrevPageCommand = new RelayCommand(GoPrevPage, () => CanGoPrevPage);
            NextPageCommand = new RelayCommand(GoNextPage, () => CanGoNextPage);
            HistoryOpenCommand = new RelayCommand<VodHistoryItem?>(item =>
            {
                if (item != null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 从观看历史打开 title={item.Title} site={item.Entry.SiteName} episode={item.Entry.EpisodeIndex + 1} seconds={item.Entry.Seconds:0.0}");
                    HistoryOpenRequested?.Invoke(item);
                }
            });
            RemoveHistoryCommand = new RelayCommand<VodHistoryItem?>(item =>
            {
                if (item != null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 从观看历史移除 title={item.Title} site={item.Entry.SiteName}");
                    HistoryRemoveRequested?.Invoke(item);
                }
            });

            // "全部" + the last six years + "更早"; the tokens are what the aggregator filters on.
            var yearTexts = new List<string>();
            foreach (var option in VodFilterCatalog.BuildYears(DateTime.Now.Year))
            {
                _yearTokens.Add(option.Key);
                yearTexts.Add(Localize(option.ResourceKey, option.FallbackName));
            }
            YearOptionTexts = yearTexts;

            var regionTexts = new List<string> { Localize("Vod_Filter_All", "全部") };
            _regionTokens.Add(string.Empty);
            foreach (var option in VodFilterCatalog.Regions)
            {
                _regionTokens.Add(option.Key);
                regionTexts.Add(Localize(option.ResourceKey, option.FallbackName));
            }
            RegionOptionTexts = regionTexts;

            var genreTexts = new List<string> { Localize("Vod_Filter_All", "全部") };
            _genreTokens.Add(string.Empty);
            foreach (var option in VodFilterCatalog.Genres)
            {
                _genreTokens.Add(option.Key);
                genreTexts.Add(Localize(option.ResourceKey, option.FallbackName));
            }
            GenreOptionTexts = genreTexts;

            foreach (var canonical in VodCategoryCatalog.All)
            {
                CategoryOptions.Add(new VodDockCategoryOption(
                    canonical.Key,
                    Localize(canonical.ResourceKey, canonical.Name),
                    string.Equals(canonical.Key, _selectedCategoryKey, StringComparison.Ordinal)));
            }
            CategoryOptions.Add(new VodDockCategoryOption(
                VodCategoryCatalog.RankingKey,
                Localize("Vod_Cat_Ranking", "排行榜"),
                false));

            OnSettingsChanged();
        }

        /// <summary>Human readable items of the year combo; paired with the private year tokens.</summary>
        public IReadOnlyList<string> YearOptionTexts { get; }

        /// <summary>Human readable items of the region combo; paired with the private region tokens.</summary>
        public IReadOnlyList<string> RegionOptionTexts { get; }

        /// <summary>Human readable items of the genre combo; paired with the private genre tokens.</summary>
        public IReadOnlyList<string> GenreOptionTexts { get; }

        /// <summary>Index into <see cref="YearOptionTexts"/>; 0 means "no year filter".</summary>
        public int YearIndex
        {
            get => _yearIndex;
            set
            {
                if (!SetProperty(ref _yearIndex, Math.Clamp(value, 0, _yearTokens.Count - 1))) return;
                OnFilterChanged();
            }
        }

        /// <summary>Index into <see cref="RegionOptionTexts"/>; 0 means "no region filter".</summary>
        public int RegionIndex
        {
            get => _regionIndex;
            set
            {
                if (!SetProperty(ref _regionIndex, Math.Clamp(value, 0, _regionTokens.Count - 1))) return;
                OnFilterChanged();
            }
        }

        /// <summary>Index into <see cref="GenreOptionTexts"/>; 0 means "no genre filter".</summary>
        public int GenreIndex
        {
            get => _genreIndex;
            set
            {
                if (!SetProperty(ref _genreIndex, Math.Clamp(value, 0, _genreTokens.Count - 1))) return;
                OnFilterChanged();
            }
        }

        string CurrentYearToken()
        {
            var index = Math.Clamp(_yearIndex, 0, _yearTokens.Count - 1);
            return _yearTokens[index];
        }

        string CurrentRegionToken()
        {
            var index = Math.Clamp(_regionIndex, 0, _regionTokens.Count - 1);
            return _regionTokens[index];
        }

        string CurrentGenreToken()
        {
            var index = Math.Clamp(_genreIndex, 0, _genreTokens.Count - 1);
            return _genreTokens[index];
        }

        void OnFilterChanged()
        {
            if (!IsVisible) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 筛选条件变更 year={CurrentYearToken()} region={CurrentRegionToken()} genre={CurrentGenreToken()} view={_view} category={_selectedCategoryKey} secondary={_selectedSecondaryKey}");
            if (IsCategoryView)
            {
                if (!IsRankingCategory) _ = LoadCategoryAsync(0, true);
                return;
            }
            if (IsSearchView && (HasSearchText || IsExpanded))
                _ = SearchNowAsync();
        }

        /// <summary>Raised when the footer link is clicked; the host opens Settings → VOD.</summary>
        public event Action? ManageSitesRequested;

        /// <summary>Raised from the VOD-only menu; the host opens Settings → VOD, where playback proxy lives.</summary>
        public event Action? PlaybackProxySettingsRequested;

        /// <summary>Raised when a result card is clicked; the host opens the detail dialog.</summary>
        public event Action<VodDockCard>? OpenDetailRequested;

        /// <summary>Raised by the now-playing strip; the host asks the coordinator for the next episode.</summary>
        public event Action? NextEpisodeRequested;

        /// <summary>Raised by the now-playing strip; the host stops the VOD and resumes the live channel.</summary>
        public event Action? BackToLiveRequested;

        /// <summary>Raised by the now-playing strip; the host reopens the detail dialog.</summary>
        public event Action? ShowNowPlayingDetailRequested;

        /// <summary>Raised when the history tab is selected; the host answers with <see cref="SetHistory"/>.</summary>
        public event Action? HistoryRefreshRequested;

        /// <summary>Raised when a history row is clicked; the host reopens that title at the saved episode.</summary>
        public event Action<VodHistoryItem>? HistoryOpenRequested;

        /// <summary>Raised when the user asks to forget one history row; the host owns the resume store.</summary>
        public event Action<VodHistoryItem>? HistoryRemoveRequested;

        /// <summary>Raised when the active list context changes and result scroll offset should reset.</summary>
        public event Action? ScrollResetRequested;

        public ObservableCollection<VodDockCard> Cards { get; } = new();

        public ObservableCollection<VodDockSiteFilter> SiteFilters { get; } = new();

        public ICommand ExpandCommand { get; }
        public ICommand CollapseCommand { get; }
        public ICommand ClearSearchCommand { get; }
        public ICommand SearchNowCommand { get; }
        public ICommand ManageSitesCommand { get; }
        public ICommand OpenPlaybackProxySettingsCommand { get; }
        public ICommand SelectSiteCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand OpenCardCommand { get; }
        public ICommand NextEpisodeCommand { get; }
        public ICommand BackToLiveCommand { get; }
        public ICommand ShowNowPlayingDetailCommand { get; }

        /// <summary>
        /// While a VOD episode is playing the search UI is normally hidden; this command lets the user
        /// browse (and search) the aggregation without stopping playback.
        /// </summary>
        public ICommand ToggleBrowseCommand { get; }

        /// <summary>Opens the right-hand drawer (drawer mode only).</summary>
        public ICommand OpenDrawerCommand { get; }

        /// <summary>Closes the right-hand drawer without touching playback.</summary>
        public ICommand CloseDrawerCommand { get; }

        /// <summary>Flips the right-hand drawer.</summary>
        public ICommand ToggleDrawerCommand { get; }

        /// <summary>
        /// The strip's "资源" action: in drawer mode it opens the side panel, in bottom mode it
        /// expands the dock in place, exactly as the two layouts expect.
        /// </summary>
        public ICommand ResourceCommand { get; }

        public ICommand ShowSearchCommand { get; }
        public ICommand ShowHistoryCommand { get; }
        public ICommand ShowCategoryCommand { get; }
        public ICommand ShowFavoritesCommand { get; }
        public ICommand ToggleFavoriteCommand { get; }
        public ICommand SelectCategoryCommand { get; }
        public ICommand SelectSecondaryCommand { get; }
        public ICommand LoadMoreCommand { get; }
        public ICommand FirstPageCommand { get; }
        public ICommand PrevPageCommand { get; }
        public ICommand NextPageCommand { get; }
        public ICommand HistoryOpenCommand { get; }
        public ICommand RemoveHistoryCommand { get; }

        // ---- watch history tab (sibling of the search view inside the expanded dock) ----

        enum DockView
        {
            Search,
            History,
            Category,
            Favorites
        }

        DockView _view = DockView.Search;

        public ObservableCollection<VodDockCategoryOption> CategoryOptions { get; } = new();

        /// <summary>Second-level filters of the selected canonical category ("全部" + observed sub types).</summary>
        public ObservableCollection<VodDockCategoryOption> SecondaryOptions { get; } = new();

        public bool HasSecondaryOptions =>
            SecondaryOptions.Count > 1
            || string.Equals(_selectedCategoryKey, VodCategoryCatalog.RankingKey, StringComparison.Ordinal);

        public string SelectedCategoryKey
        {
            get => _selectedCategoryKey;
            private set
            {
                if (!SetProperty(ref _selectedCategoryKey, value)) return;
                OnPropertyChanged(nameof(IsRankingCategory));
                OnPropertyChanged(nameof(ShowFilterBar));
                OnPropertyChanged(nameof(HasSecondaryOptions));
            }
        }

        public string SelectedSecondaryKey
        {
            get => _selectedSecondaryKey;
            private set
            {
                if (!SetProperty(ref _selectedSecondaryKey, value)) return;
                OnPropertyChanged(nameof(IsRankingCategory));
                OnPropertyChanged(nameof(ShowFilterBar));
            }
        }

        /// <summary>True when the ranking bucket is selected; its second-level chips are Douban lists.</summary>
        public bool IsRankingCategory =>
            string.Equals(_selectedCategoryKey, VodCategoryCatalog.RankingKey, StringComparison.Ordinal)
            && DoubanRankingCatalog.IsRankingKey(_selectedSecondaryKey);

        /// <summary>Time/region/genre filters only apply to search and site category pages, not rankings.</summary>
        public bool ShowFilterBar => !IsRankingCategory;

        public int CurrentPage =>
            IsCategoryView ? Math.Max(1, _categoryPage + 1)
            : (IsSearchView ? Math.Max(1, _searchPage) : 1);

        public string PageText => string.Format(Localize("Vod_Dock_PageNumber", "第 {0} 页"), CurrentPage);

        public bool CanLoadMore =>
            !IsSearching
            && ((IsCategoryView && _categoryHasMore) || (IsSearchView && _searchHasMore));

        public bool CanGoPrevPage =>
            !IsSearching
            && (IsCategoryView || IsSearchView)
            && CurrentPage > 1;

        public bool CanGoNextPage => CanLoadMore;

        public bool ShowPagination =>
            (IsCategoryView || IsSearchView)
            && (CurrentPage > 1 || (IsCategoryView && _categoryHasMore) || (IsSearchView && _searchHasMore));

        public ObservableCollection<VodHistoryItem> HistoryItems { get; } = new();

        /// <summary>Favourites newest first, rendered with the same poster-card language as the other tabs.</summary>
        public ObservableCollection<VodDockCard> FavoriteCards { get; } = new();

        /// <summary>
        /// Poster collage shown behind the VOD loading layer. Reuses already loaded posters only, so
        /// showing the loading screen never triggers extra downloads.
        /// </summary>
        public ObservableCollection<ImageSource> BackdropPosters { get; } = new();

        ImageSource? _nowPlayingPoster;

        const int BackdropPosterTargetCount = 18;

        /// <summary>
        /// Loads the poster of the episode that just started so the loading page already has a
        /// backdrop even when search results / favourites / history have no cached posters yet.
        /// </summary>
        async Task LoadNowPlayingPosterAsync(VodItem item)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(item.Pic)) return;
                var bitmap = await VodPosterLoader.GetAsync(item.Pic).ConfigureAwait(false);
                if (bitmap == null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 正在播放海报不可用 title={item.Title} pic={item.Pic}");
                    return;
                }
                void Apply()
                {
                    if (!ReferenceEquals(NowPlayingItem, item)) return;
                    _nowPlayingPoster = bitmap;
                    RefreshBackdropPosters();
                }
                // Poster loading runs off the UI thread; marshal back through the WPF dispatcher
                // (a plain SynchronizationContext may be absent for non-UI callers).
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                    dispatcher.BeginInvoke(new Action(Apply));
                else
                    Apply();
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 正在播放海报加载异常 title={item.Title} pic={item.Pic} error={ex.Message}");
            }
        }

        /// <summary>
        /// Rebuilds <see cref="BackdropPosters"/> from the now-playing poster plus the cached posters
        /// of search results, favourites and history. When fewer unique posters exist they are
        /// repeated so the collage still fills the wall; an empty pool keeps the previous collage
        /// instead of flashing to blank.
        /// </summary>
        public void RefreshBackdropPosters()
        {
            var unique = new List<ImageSource>();
            void Add(ImageSource? image)
            {
                if (image == null || unique.Count >= BackdropPosterTargetCount) return;
                if (unique.Any(existing => ReferenceEquals(existing, image))) return;
                unique.Add(image);
            }
            Add(_nowPlayingPoster);
            foreach (var card in Cards) Add(card.PosterImage);
            foreach (var fav in FavoriteCards) Add(fav.PosterImage);
            foreach (var row in HistoryItems) Add(row.PosterImage);
            if (unique.Count == 0) return;

            var next = new List<ImageSource>(BackdropPosterTargetCount);
            for (var i = 0; i < BackdropPosterTargetCount; i++)
                next.Add(unique[i % unique.Count]);

            if (BackdropPosters.Count == next.Count)
            {
                var same = true;
                for (var i = 0; i < next.Count; i++)
                {
                    if (!ReferenceEquals(BackdropPosters[i], next[i])) { same = false; break; }
                }
                if (same) return;
            }

            BackdropPosters.Clear();
            foreach (var image in next) BackdropPosters.Add(image);
        }

        /// <summary>True when the dock body shows watch history instead of search results.</summary>
        public bool IsHistoryView
        {
            get => _view == DockView.History;
        }

        public bool IsSearchView => _view == DockView.Search;

        /// <summary>True when the dock body shows the aggregated category page.</summary>
        public bool IsCategoryView => _view == DockView.Category;

        public bool IsFavoritesView => _view == DockView.Favorites;

        public bool HasHistory => HistoryItems.Count > 0;

        public bool ShowHistoryEmpty => IsHistoryView && HistoryItems.Count == 0;

        public bool HasFavorites => FavoriteCards.Count > 0;

        public bool ShowFavoritesEmpty => IsFavoritesView && FavoriteCards.Count == 0;

        public void SetHistory(IEnumerable<VodResumeEntry> entries)
        {
            // Reuse existing rows so reopening the history tab keeps loaded posters and avoids
            // rebuilding the whole collection when only progress or ordering changed.
            var existing = new Dictionary<string, VodHistoryItem>(StringComparer.Ordinal);
            foreach (var row in HistoryItems)
            {
                var key = HistoryKey(row.Entry);
                if (key.Length > 0) existing[key] = row;
            }

            var next = new List<VodHistoryItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Title)) continue;
                if (VodAdultProtection.IsActive(_settingsProvider()) && IsAdultEntry(entry)) continue;
                var key = HistoryKey(entry);
                if (key.Length > 0 && !seen.Add(key)) continue;
                if (existing.TryGetValue(key, out var row))
                {
                    row.Update(entry);
                    row.IsFavorite = _favorites.IsFavorite(entry.Title);
                    next.Add(row);
                }
                else
                {
                    next.Add(new VodHistoryItem(entry) { IsFavorite = _favorites.IsFavorite(entry.Title) });
                }
            }

            for (var i = 0; i < next.Count; i++)
            {
                var row = next[i];
                var current = HistoryItems.IndexOf(row);
                if (current < 0) HistoryItems.Insert(i, row);
                else if (current != i) HistoryItems.Move(current, i);
            }
            while (HistoryItems.Count > next.Count)
                HistoryItems.RemoveAt(HistoryItems.Count - 1);
            foreach (var row in next) _ = row.LoadPosterAsync();

            OnPropertyChanged(nameof(HasHistory));
            OnPropertyChanged(nameof(ShowHistoryEmpty));
            // The host pushes the snapshot when the history tab opens; it owns the status line then.
            SetHistoryStatus(string.Format(Localize("Vod_History_Count", "{0} 条观看记录"), HistoryItems.Count));
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 更新观看历史 count={HistoryItems.Count}");
        }

        static string HistoryKey(VodResumeEntry entry) =>
            string.IsNullOrWhiteSpace(entry.Key) ? VodResumeStore.KeyFor(entry.Title) : entry.Key;

        void ShowSearch()
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 打开搜索页签 from={_view}");
            var fromCategory = IsCategoryView;
            SetView(DockView.Search);
            if (fromCategory)
            {
                if (IsVisible) _ = SearchNowAsync();
                else SetDisplayedStatus(string.Empty);
            }
            else
            {
                SetDisplayedStatus(HasSearched
                    ? _searchStatus
                    : Localize("Vod_Dock_TypeHint", "输入关键词，搜索你添加的采集站"));
            }
        }

        void ShowHistory()
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 打开观看历史页签 from={_view}");
            SetView(DockView.History);
            HistoryRefreshRequested?.Invoke();
        }

        void ShowFavorites()
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 打开收藏页签 from={_view}");
            SetView(DockView.Favorites);
            RefreshFavorites();
        }

        /// <summary>Rebuilds the favourites tab from the store; called on tab entry and after each toggle.</summary>
        void RefreshFavorites()
        {
            var entries = _favorites.All();
            FavoriteCards.Clear();
            foreach (var entry in entries)
            {
                var item = VodFavoriteStore.ToItem(entry);
                if (VodAdultProtection.IsActive(_settingsProvider()) && VodAdultContentFilter.IsAdult(item)) continue;
                var card = new VodDockCard(item) { IsFavorite = true };
                FavoriteCards.Add(card);
                _ = card.LoadPosterAsync();
            }
            OnPropertyChanged(nameof(HasFavorites));
            OnPropertyChanged(nameof(ShowFavoritesEmpty));
            SetDisplayedStatus(string.Format(
                Localize("Vod_Dock_FavoritesCount", "已收藏 {0} 部"),
                FavoriteCards.Count));
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 收藏列表已刷新 count={FavoriteCards.Count}");
        }

        /// <summary>
        /// Stars or unstars a title from a result card or a history row. The sidecar is written
        /// before any UI state changes, so a failed save leaves every star exactly as it was.
        /// </summary>
        void ToggleFavorite(object? parameter)
        {
            var item = parameter switch
            {
                VodDockCard card => card.Item,
                VodHistoryItem history => BuildItem(history),
                _ => null
            };
            if (item == null || string.IsNullOrWhiteSpace(item.Title))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 收藏操作跳过 reason={(item == null ? "unsupported-source" : "empty-title")}");
                return;
            }
            if (VodAdultProtection.IsActive(_settingsProvider()) && VodAdultContentFilter.IsAdult(item))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 收藏操作被成人保护拦截 title={item.Title} site={item.SiteName}");
                return;
            }

            var wasFavorite = _favorites.IsFavorite(item.Title);
            var saved = wasFavorite ? _favorites.Remove(item.Title) : _favorites.Add(item);
            if (!saved)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 收藏操作失败 title={item.Title} site={item.SiteName} action={(wasFavorite ? "remove" : "add")} reason=save-failed");
                SetDisplayedStatus(Localize("Vod_Favorite_SaveFailed", "收藏保存失败，请检查写入权限"));
                return;
            }
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 收藏操作成功 title={item.Title} site={item.SiteName} action={(wasFavorite ? "remove" : "add")}");

            foreach (var card in Cards) card.IsFavorite = _favorites.IsFavorite(card.Title);
            foreach (var row in HistoryItems) row.IsFavorite = _favorites.IsFavorite(row.Title);
            foreach (var fav in FavoriteCards) fav.IsFavorite = true;
            if (IsFavoritesView) RefreshFavorites();
        }

        /// <summary>Removes protected cards already on screen; new searches are filtered in the aggregator.</summary>
        public void RefreshAdultProtection()
        {
            if (!VodAdultProtection.IsActive(_settingsProvider())) return;
            var removed = 0;
            foreach (var card in Cards.Where(c => VodAdultContentFilter.IsAdult(c.Item)).ToList())
            {
                Cards.Remove(card);
                removed++;
            }
            SetHistory(HistoryItems.Select(row => row.Entry).ToList());
            RefreshFavorites();
            OnPropertyChanged(nameof(HasHistory));
            OnPropertyChanged(nameof(HasFavorites));
            OnPropertyChanged(nameof(ShowHistoryEmpty));
            OnPropertyChanged(nameof(ShowFavoritesEmpty));
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 成人保护生效，已过滤内容 removedCards={removed} history={HistoryItems.Count} favorites={FavoriteCards.Count}");
        }

        static bool IsAdultEntry(VodResumeEntry entry) => VodAdultContentFilter.IsAdult(new VodItem
        {
            Title = entry.Title ?? string.Empty,
            TypeName = entry.TypeName ?? string.Empty,
            CategoryName = entry.CategoryName ?? string.Empty,
            Remarks = entry.Remarks ?? string.Empty,
            Description = entry.Description ?? string.Empty
        });

        static VodItem BuildItem(VodHistoryItem row)
        {
            var entry = row.Entry;
            return new VodItem
            {
                SiteId = entry.SiteId ?? string.Empty,
                SiteName = entry.SiteName ?? string.Empty,
                SiteOrder = 0,
                IsPrimarySite = true,
                VodId = entry.VodId ?? string.Empty,
                Title = entry.Title ?? string.Empty,
                Year = entry.Year ?? string.Empty,
                TypeName = entry.TypeName ?? string.Empty,
                CategoryName = entry.CategoryName ?? string.Empty,
                Remarks = entry.Remarks ?? string.Empty,
                Description = entry.Description ?? string.Empty,
                Pic = entry.PosterUrl ?? string.Empty,
                DetailApiUrl = entry.DetailApiUrl ?? string.Empty,
                SourceCount = 1,
                Sources = new[]
                {
                    new VodSourceRef
                    {
                        SiteId = entry.SiteId ?? string.Empty,
                        SiteName = entry.SiteName ?? string.Empty,
                        VodId = entry.VodId ?? string.Empty,
                        DetailApiUrl = entry.DetailApiUrl ?? string.Empty,
                        IsPrimarySite = true
                    }
                }
            };
        }

        void ShowCategory()
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 打开分类页签 from={_view}");
            SetView(DockView.Category);
            if (IsVisible) _ = LoadCategoryAsync(0, true);
        }

        void SelectCategory(string? key)
        {
            if (string.IsNullOrEmpty(key)) return;
            var isCanonical = VodCategoryCatalog.All.Any(c => string.Equals(c.Key, key, StringComparison.Ordinal));
            var isRanking = string.Equals(key, VodCategoryCatalog.RankingKey, StringComparison.Ordinal);
            if (!isCanonical && !isRanking) return;
            var changed = !string.Equals(_selectedCategoryKey, key, StringComparison.Ordinal);
            if (changed)
            {
                SelectedCategoryKey = key!;
                SelectedSecondaryKey = string.Empty;
                SecondaryOptions.Clear();
                if (isRanking)
                {
                    var first = true;
                    foreach (var ranking in DoubanRankingCatalog.All)
                    {
                        SecondaryOptions.Add(new VodDockCategoryOption(
                            ranking.Key,
                            Localize(ranking.ResourceKey, ranking.FallbackName),
                            first));
                        first = false;
                    }
                    SelectedSecondaryKey = DoubanRankingCatalog.Default.Key;
                }
                OnPropertyChanged(nameof(HasSecondaryOptions));
                foreach (var option in CategoryOptions)
                    option.IsSelected = string.Equals(option.Key, key, StringComparison.Ordinal);
            }
            var wasCategory = IsCategoryView;
            SetView(DockView.Category);
            if (!wasCategory || changed)
            {
                RequestScrollReset();
                if (IsVisible) _ = LoadCategoryAsync(0, true);
            }
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 切换分类 category={_selectedCategoryKey} secondary={_selectedSecondaryKey} changed={changed} page={CurrentPage}");
        }

        void SelectSecondary(string? key)
        {
            var next = key ?? string.Empty;
            if (string.Equals(_selectedCategoryKey, VodCategoryCatalog.RankingKey, StringComparison.Ordinal)
                && !DoubanRankingCatalog.IsRankingKey(next))
                return;
            if (next.Length > 0 && !SecondaryOptions.Any(o => string.Equals(o.Key, next, StringComparison.Ordinal)))
                return;
            if (string.Equals(_selectedSecondaryKey, next, StringComparison.Ordinal)) return;
            SelectedSecondaryKey = next;
            foreach (var option in SecondaryOptions)
                option.IsSelected = string.Equals(option.Key, next, StringComparison.Ordinal);
            RequestScrollReset();
            if (IsVisible && IsCategoryView)
                _ = LoadCategoryAsync(0, true);
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 切换二级分类 category={_selectedCategoryKey} secondary={_selectedSecondaryKey}");
        }

        void ApplySubCategories(IReadOnlyList<VodCategorySubOption> subs, bool reset)
        {
            if (!reset) return;
            if (string.Equals(_selectedCategoryKey, VodCategoryCatalog.RankingKey, StringComparison.Ordinal)) return;
            var keep = _selectedSecondaryKey;
            SecondaryOptions.Clear();
            SecondaryOptions.Add(new VodDockCategoryOption(
                string.Empty,
                Localize("Vod_Cat_All", "全部"),
                keep.Length == 0));
            foreach (var sub in subs)
            {
                if (string.IsNullOrEmpty(sub.Key)) continue;
                if (SecondaryOptions.Any(o => string.Equals(o.Key, sub.Key, StringComparison.Ordinal))) continue;
                SecondaryOptions.Add(new VodDockCategoryOption(
                    sub.Key,
                    sub.Name,
                    string.Equals(sub.Key, keep, StringComparison.Ordinal)));
            }
            if (keep.Length > 0 && !SecondaryOptions.Any(o => string.Equals(o.Key, keep, StringComparison.Ordinal)))
                SelectedSecondaryKey = string.Empty;
            OnPropertyChanged(nameof(HasSecondaryOptions));
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 更新二级分类 category={_selectedCategoryKey} count={SecondaryOptions.Count}");
        }

        void SetView(DockView view)
        {
            if (_view == view) return;
            var previous = _view;
            var leftCategory = _view == DockView.Category;
            _view = view;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 切换点播视图 from={previous} to={view}");
            OnPropertyChanged(nameof(IsSearchView));
            OnPropertyChanged(nameof(IsHistoryView));
            OnPropertyChanged(nameof(IsCategoryView));
            OnPropertyChanged(nameof(IsFavoritesView));
            OnPropertyChanged(nameof(RefreshTooltip));
            OnPropertyChanged(nameof(HasFavorites));
            OnPropertyChanged(nameof(ShowHistoryEmpty));
            OnPropertyChanged(nameof(ShowFavoritesEmpty));
            RaiseLoadMore();
            RequestScrollReset();
            if (leftCategory)
            {
                lock (_searchGate)
                {
                    CancelDebounce();
                    CancelRunningSearch();
                    _searchGeneration++;
                    IsSearching = false;
                }
            }
        }

        void SetDisplayedStatus(string value)
        {
            _statusText = value;
            OnPropertyChanged(nameof(StatusText));
        }

        void SetCategoryStatus(string value)
        {
            _categoryStatus = value;
            if (IsCategoryView) SetDisplayedStatus(value);
        }

        void RequestScrollReset() => ScrollResetRequested?.Invoke();

        void RaiseLoadMore()
        {
            OnPropertyChanged(nameof(CurrentPage));
            OnPropertyChanged(nameof(PageText));
            OnPropertyChanged(nameof(CanLoadMore));
            OnPropertyChanged(nameof(CanGoPrevPage));
            OnPropertyChanged(nameof(CanGoNextPage));
            OnPropertyChanged(nameof(ShowPagination));
            (LoadMoreCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (FirstPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (PrevPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (NextPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        /// <summary>
        /// True when VOD aggregation is switched on and at least one site is enabled. When this is
        /// false the host collapses the whole dock so a user who never configured VOD sees no change.
        /// </summary>
        public bool IsVisible
        {
            get => _isVisible;
            private set
            {
                if (SetProperty(ref _isVisible, value))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 点播面板可见性变更 visible={value} layout={(IsDrawer ? "drawer" : "bottom")} expanded={IsExpanded} playing={IsVodPlaying}");
                    if (value) _ = VodHttpClient.WarmupAsync(_settingsProvider());
                    (ExpandCommand as RelayCommand)?.RaiseCanExecuteChanged();
                    OnPropertyChanged(nameof(DrawerVisible));
                    OnPropertyChanged(nameof(ShowDock));
                    OnPropertyChanged(nameof(ShowBottomDock));
                    RaiseLoadMore();
                }
            }
        }

        /// <summary>
        /// True when the toolbar entry can be clicked to open the VOD panel. A configured but not yet
        /// consented setup still keeps the button clickable so the host can show the consent notice.
        /// </summary>
        public bool CanShowEntry
        {
            get
            {
                var settings = _settingsProvider();
                return settings?.Enabled == true && settings.HasEnabledSites;
            }
        }

        /// <summary>
        /// True when the VOD resource area (bottom dock or right drawer) should be shown. Both layouts
        /// are driven by the same expanded state and the same toolbar toggle.
        /// </summary>
        public bool ShowDock => IsVisible && IsExpanded;

        /// <summary>True only when the bottom dock should be in the visual tree.</summary>
        public bool ShowBottomDock => IsVisible && !IsDrawer && IsExpanded;

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (!SetProperty(ref _isExpanded, value)) return;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 点播面板{(value ? "展开" : "收起")} layout={(IsDrawer ? "drawer" : "bottom")} playing={IsVodPlaying}");
                if (IsVodPlaying) IsBrowsingWhilePlaying = value;
                OnPropertyChanged(nameof(DockHeight));
                OnPropertyChanged(nameof(ShowDock));
                OnPropertyChanged(nameof(ShowBottomDock));
                OnPropertyChanged(nameof(DrawerVisible));
            }
        }

        /// <summary>
        /// Settings → VOD → Display position. In drawer mode the resource area is a full-height
        /// panel on the right of the video instead of a bar below it.
        /// </summary>
        public bool IsDrawer =>
            (_settingsProvider()?.DockPosition ?? VodDockPosition.Bottom) == VodDockPosition.Drawer;

        /// <summary>True only when the side panel should be in the visual tree.</summary>
        public bool DrawerVisible => IsDrawer && IsVisible && IsExpanded;

        /// <summary>Fixed drawer width; NaN lets the bottom dock stretch across the video column.</summary>
        public double DockWidth => IsDrawer ? 380 : double.NaN;

        /// <summary>
        /// Bottom dock height in DIPs. Drawer mode never reserves space below the player; the side
        /// panel owns its own area.
        /// </summary>
        public double DockHeight => IsDrawer ? 0 : (IsExpanded ? 410 : 0);

        public bool IsSearching
        {
            get => _isSearching;
            private set
            {
                if (SetProperty(ref _isSearching, value))
                {
                    OnPropertyChanged(nameof(ShowEmpty));
                    RaiseLoadMore();
                }
            }
        }

        /// <summary>True while an explicit refresh of the active tab is in flight; the shared button spins and blocks duplicates.</summary>
        public bool IsRefreshing
        {
            get => _isRefreshing;
            private set
            {
                if (!SetProperty(ref _isRefreshing, value)) return;
                OnPropertyChanged(nameof(CanRefresh));
                (RefreshCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        public bool CanRefresh => !IsRefreshing;

        /// <summary>Tooltip/accessible name for the shared refresh button, scoped to the active tab.</summary>
        public string RefreshTooltip => _view switch
        {
            DockView.Search => Localize("Vod_Dock_RefreshSearch", "刷新搜索资源"),
            DockView.History => Localize("Vod_Dock_RefreshHistory", "刷新观看历史"),
            DockView.Category => Localize("Vod_Dock_RefreshCategory", "刷新分类"),
            DockView.Favorites => Localize("Vod_Dock_RefreshFavorites", "刷新我的收藏"),
            _ => Localize("Vod_Menu_Refresh", "刷新")
        };

        public bool HasSearched
        {
            get => _hasSearched;
            private set
            {
                if (SetProperty(ref _hasSearched, value))
                    OnPropertyChanged(nameof(ShowEmpty));
            }
        }

        public bool HasResults => Cards.Count > 0;

        /// <summary>
        /// Finds the merged card that produced <paramref name="item"/>. Items coming from the playback
        /// coordinator describe one site only; the card still knows every source and the best poster.
        /// </summary>
        public VodItem? FindMergedItem(VodItem? item)
        {
            if (item == null) return null;
            foreach (var card in Cards)
            {
                if (string.Equals(card.Item.MergeKey, item.MergeKey, StringComparison.Ordinal))
                    return card.Item;
            }
            return null;
        }

        /// <summary>Search finished and produced nothing: show the "no hits" hint instead of cards.</summary>
        public bool ShowEmpty => HasSearched && !IsSearching && !HasResults;

        public string StatusText
        {
            get => _statusText;
            private set
            {
                // Search updates arrive in the background; while the history tab owns the status
                // line those updates must not leak into it. Remember the search line so switching
                // back to the search tab restores the last search summary.
                if (!IsSearchView) return;
                _searchStatus = value;
                SetProperty(ref _statusText, value);
            }
        }

        void SetHistoryStatus(string value)
        {
            _statusText = value;
            OnPropertyChanged(nameof(StatusText));
        }

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (!SetProperty(ref _searchText, value)) return;
                OnPropertyChanged(nameof(HasSearchText));
                if (!IsSearchView) SetView(DockView.Search);
                if (!_suppressSearch)
                {
                    // Drawer mode: typing anywhere opens the side panel so the hits are visible.
                    if (IsDrawer && !string.IsNullOrWhiteSpace(value)) IsExpanded = true;
                    ScheduleSearch();
                }
            }
        }

        public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

        public bool OnlyPrimary
        {
            get => _onlyPrimary;
            set
            {
                if (!SetProperty(ref _onlyPrimary, value)) return;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 切换仅主站筛选 primaryOnly={value}");
                _ = SearchNowAsync();
            }
        }

        /// <summary>True when the "all sites" chip is active; the primary-only switch is only meaningful then.</summary>
        public bool IsAllSitesSelected => string.IsNullOrEmpty(SelectedSiteId);

        /// <summary>Site filter id, or empty for "all sites". Kept in sync with the chip selection.</summary>
        public string SelectedSiteId
        {
            get => _selectedSiteId;
            set
            {
                if (!SetProperty(ref _selectedSiteId, value)) return;
                OnPropertyChanged(nameof(IsAllSitesSelected));
                foreach (var filter in SiteFilters)
                    filter.IsSelected = string.Equals(filter.Id, value, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Re-reads the settings, rebuilds the site chips and either refreshes the current keyword or
        /// resets the panel. Called at construction, when settings are applied and when the dock is
        /// first shown.
        /// </summary>
        public void OnSettingsChanged()
        {
            var settings = _settingsProvider();
            var enabled = settings?.GetAvailableSites() ?? (IReadOnlyList<VodSite>)Array.Empty<VodSite>();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 应用点播设置 enabled={settings?.Enabled} consent={settings?.HasLegalConsent} sites={enabled.Count} siteNames={string.Join(",", enabled.Select(s => s.Name))} onlyPrimary={settings?.OnlyPrimary} drawer={(settings?.DockPosition == VodDockPosition.Drawer)} autoExpand={settings?.AutoExpand} playMode={settings?.DefaultPlayMode} showPrimaryWhenEmpty={settings?.ShowPrimaryWhenEmpty}");

            _suppressSearch = true;
            try
            {
                var previous = SelectedSiteId;
                SiteFilters.Clear();
                SiteFilters.Add(new VodDockSiteFilter(AllSites, Localize("Vod_Dock_AllSources", "全部源"), false));
                foreach (var site in enabled)
                    SiteFilters.Add(new VodDockSiteFilter(site.Id, site.Name, site.Primary));

                SelectedSiteId = enabled.Any(s => s.Id == previous) ? previous : AllSites;
                _onlyPrimary = settings?.OnlyPrimary ?? false;
                // Both positions share the same expanded state; the toolbar toggle opens whichever
                // layout the position setting selects. AutoExpand only seeds the state initially or
                // when that setting itself changes, so saving unrelated settings keeps the user's
                // current open/closed choice.
                var autoExpand = settings?.AutoExpand ?? false;
                if (!_settingsInitialized || autoExpand != _lastAutoExpand)
                {
                    IsExpanded = autoExpand;
                }
                _settingsInitialized = true;
                _lastAutoExpand = autoExpand;
            }
            finally
            {
                _suppressSearch = false;
            }

            OnPropertyChanged(nameof(IsDrawer));
            OnPropertyChanged(nameof(DrawerVisible));
            OnPropertyChanged(nameof(DockWidth));
            OnPropertyChanged(nameof(DockHeight));
            OnPropertyChanged(nameof(ShowDock));
            OnPropertyChanged(nameof(ShowBottomDock));
            OnPropertyChanged(nameof(CanShowEntry));

            IsVisible = settings?.HasLegalConsent == true
                && (_isVodPlaying || (settings.Enabled && enabled.Count > 0));
            OnPropertyChanged(nameof(OnlyPrimary));
            OnPropertyChanged(nameof(RefreshTooltip));

            if (!IsVisible)
            {
                lock (_searchGate)
                {
                    CancelDebounce();
                    CancelRunningSearch();
                    _searchGeneration++;
                    IsSearching = false;
                }
                Cards.Clear();
                HasSearched = false;
                _searchStatus = string.Empty;
                _categoryStatus = string.Empty;
                SetDisplayedStatus(string.Empty);
                return;
            }

            _aggregator.ClearCache();
            if (IsCategoryView)
            {
                _ = LoadCategoryAsync(0, true);
            }
            else if (HasSearchText)
            {
                _ = SearchNowAsync();
            }
            else if (IsExpanded)
            {
                // No keyword: the expanded panel shows the primary site's latest releases.
                _ = SearchNowAsync();
            }
            else
            {
                // Collapsed: do not hit the network for a list nobody can see yet.
                Cards.Clear();
                HasSearched = false;
                StatusText = Localize("Vod_Dock_TypeHint", "输入关键词，搜索你添加的采集站");
            }
        }

        /// <summary>Runs the search immediately, bypassing the debounce (Enter key, expand, refresh).</summary>
        public Task SearchNowAsync() => StartSearchAsync(null);

        /// <summary>
        /// Claims a generation token and runs the aggregation. A scheduled (debounced) search passes
        /// the generation it was scheduled under: if any newer search was claimed after it, the
        /// scheduled run stands down instead of stealing the panel from the awaiting caller.
        /// </summary>
        async Task StartSearchAsync(int? scheduledGeneration)
        {
            var watch = Stopwatch.StartNew();
            var settings = _settingsProvider();
            var keyword = (SearchText ?? string.Empty).Trim();
            if (settings == null || !settings.Enabled || !settings.HasLegalConsent || !IsVisible)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 搜索跳过 keyword={keyword} reason={(settings == null ? "settings-null" : !settings.Enabled ? "vod-disabled" : !settings.HasLegalConsent ? "no-legal-consent" : "not-visible")}");
                Cards.Clear();
                HasSearched = false;
                StatusText = Localize("Vod_Dock_TypeHint", "输入关键词，搜索你添加的采集站");
                return;
            }

            if (keyword.Length == 0 && !settings.ShowPrimaryWhenEmpty)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 搜索跳过 keyword=empty reason=primary-when-empty-disabled");
                lock (_searchGate)
                {
                    CancelDebounce();
                    CancelRunningSearch();
                    _searchGeneration++;
                }
                Cards.Clear();
                HasSearched = false;
                IsSearching = false;
                StatusText = Localize("Vod_Dock_TypeHint", "输入关键词，搜索你添加的采集站");
                return;
            }

            CancellationToken token;
            int generation;
            bool expandDrawer;
            lock (_searchGate)
            {
                // Check and claim under the same lock: a debounce that elapsed earlier may not
                // claim a generation that a newer explicit search already owns.
                if (scheduledGeneration.HasValue && scheduledGeneration.Value != _searchGeneration)
                    return;

                CancelDebounce();
                CancelRunningSearch();
                _runningSearch = new CancellationTokenSource();
                token = _runningSearch.Token;
                generation = ++_searchGeneration;
                expandDrawer = IsDrawer && keyword.Length > 0 && IsVisible;
                _searchPage = 0;
                _searchHasMore = false;

                IsSearching = true;
                StatusText = keyword.Length == 0
                    ? Localize("Vod_Dock_LatestLoading", "载入主源最新资源…")
                    : Localize("Vod_Dock_Searching", "搜索中…");
            }
            if (expandDrawer) IsExpanded = true;
            RequestScrollReset();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 开始{(keyword.Length == 0 ? "载入主源最新" : "搜索")} keyword={keyword} page={_searchPage + 1} siteId={(string.IsNullOrEmpty(SelectedSiteId) ? "all" : SelectedSiteId)} primaryOnly={settings.OnlyPrimary} filters=year:{CurrentYearToken()}|region:{CurrentRegionToken()}|genre:{CurrentGenreToken()} generation={generation}");

            if (keyword.Length == 0)
            {
                var idleSite = string.IsNullOrEmpty(SelectedSiteId) ? null : SelectedSiteId;
                try
                {
                    Cards.Clear();
                    var page = 0;
                    var addedCards = new List<VodDockCard>();
                    var hasMore = false;
                    for (var attempt = 0; attempt < 3; attempt++)
                    {
                        page++;
                        var latest = await _aggregator.LoadLatestAsync(
                            settings,
                            idleSite,
                            token,
                            page,
                            CurrentYearToken(),
                            CurrentRegionToken(),
                            CurrentGenreToken()).ConfigureAwait(true);
                        if (generation != _searchGeneration) return;
                        var added = AppendUniqueItems(latest.Items);
                        addedCards.AddRange(added);
                        hasMore = latest.HasMore;
                        _searchPage = page;
                        _searchHasMore = hasMore;
                        if (added.Count > 0 || !hasMore) break;
                    }
                    _searchHasMore = hasMore && addedCards.Count > 0;
                    HasSearched = false;
                    StatusText = Cards.Count > 0
                        ? string.Format(Localize("Vod_Dock_Latest", "主源最新 · {0} 部"), Cards.Count)
                        : Localize("Vod_Dock_LatestEmpty", "主源暂时没有可展示的资源");
                    if (Cards.Count > 0)
                        LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 载入主源最新完成 keyword=empty siteId={(idleSite ?? "all")} page={_searchPage + 1} items={Cards.Count} hasMore={_searchHasMore} elapsed={watch.ElapsedMilliseconds}ms");
                    else
                        LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 主源最新无结果 siteId={(idleSite ?? "all")} page={_searchPage + 1} elapsed={watch.ElapsedMilliseconds}ms");
                    _ = EnrichCardsAsync(addedCards, settings, generation, token);
                }
                catch (OperationCanceledException)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 载入主源最新已取消 siteId={(idleSite ?? "all")} elapsed={watch.ElapsedMilliseconds}ms");
                }
                catch (Exception ex)
                {
                    if (generation != _searchGeneration) return;
                    Cards.Clear();
                    HasSearched = false;
                    StatusText = string.Format(Localize("Vod_Dock_Error", "搜索失败：{0}"), ex.Message);
                    LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 载入主源最新失败 siteId={(idleSite ?? "all")} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
                }
                finally
                {
                    if (generation == _searchGeneration)
                    {
                        IsSearching = false;
                        RaiseLoadMore();
                    }
                }
                return;
            }

            var siteIds = string.IsNullOrEmpty(SelectedSiteId) ? null : new[] { SelectedSiteId };
            var primaryOnly = settings.OnlyPrimary && siteIds == null;

            try
            {
                Cards.Clear();
                _searchSignature = "";
                var page = 0;
                var addedCards = new List<VodDockCard>();
                VodSearchResult? result = null;
                var hasMore = false;
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    page++;
                    result = await _aggregator.SearchAsync(
                        settings,
                        keyword,
                        primaryOnly,
                        token,
                        siteIds,
                        CurrentYearToken(),
                        page,
                        CurrentRegionToken(),
                        CurrentGenreToken(),
                        softDeadline: TimeSpan.FromSeconds(2)).ConfigureAwait(true);
                    if (generation != _searchGeneration) return;
                    var added = AppendUniqueItems(result.Items);
                    addedCards.AddRange(added);
                    hasMore = result.HasMore;
                    _searchPage = page;
                    _searchHasMore = hasMore;
                    if (added.Count > 0 || !hasMore) break;
                }
                _searchHasMore = hasMore && addedCards.Count > 0;
                if (result == null) return;
                _searchSignature = result.QuerySignature;

                HasSearched = true;
                StatusText = BuildResultStatus(result, Cards.Count);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 搜索完成 keyword={keyword} page={_searchPage + 1} items={Cards.Count} okSites={result.Statuses.Count(s => s.Ok)} failedSites={result.Statuses.Count(s => !s.Ok)} hasMore={_searchHasMore} partial={result.IsPartial} elapsed={watch.ElapsedMilliseconds}ms");
                _ = EnrichCardsAsync(addedCards, settings, generation, token);
            }
            catch (OperationCanceledException)
            {
                // A newer keystroke owns the panel now; leave its state untouched.
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 搜索已取消 keyword={keyword} elapsed={watch.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                if (generation != _searchGeneration) return;
                Cards.Clear();
                HasSearched = true;
                _searchHasMore = false;
                StatusText = string.Format(
                    Localize("Vod_Dock_Error", "搜索失败：{0}"),
                    ex.Message);
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 搜索失败 keyword={keyword} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
            }
            finally
            {
                if (generation == _searchGeneration)
                {
                    IsSearching = false;
                    RaiseLoadMore();
                }
            }
        }

        /// <summary>Merges slow-site cards that arrive after a partial soft-deadline search response.</summary>
        void OnSearchPatched(VodSearchPatch patch)
        {
            void Apply()
            {
                if (patch?.Result?.Items == null || patch.Result.Items.Count == 0) return;
                if (!IsSearchView) return;
                var keyword = (SearchText ?? string.Empty).Trim();
                if (keyword.Length == 0 || !string.Equals(keyword, patch.Keyword, StringComparison.OrdinalIgnoreCase)) return;
                if (!string.IsNullOrEmpty(_searchSignature) && !string.IsNullOrEmpty(patch.QueryKey)
                    && !string.Equals(_searchSignature, patch.QueryKey, StringComparison.Ordinal))
                    return; // slow-site result from an older filter/page must not leak into the new search
                var added = AppendUniqueItems(patch.Result.Items);
                if (added.Count == 0) return;
                foreach (var card in added) _ = card.LoadPosterAsync();
                HasSearched = true;
                if (!IsSearching) StatusText = BuildResultStatus(patch.Result, Cards.Count);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 合并慢站点搜索结果 keyword={keyword} added={added.Count} total={Cards.Count} okSites={patch.Result.Statuses.Count(s => s.Ok)}");
            }
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.BeginInvoke(new Action(Apply));
            else
                Apply();
        }

        List<VodDockCard> AppendUniqueItems(IEnumerable<VodItem> items)
        {
            var known = new HashSet<string>(Cards.Select(c => c.Item.MergeKey), StringComparer.Ordinal);
            var added = new List<VodDockCard>();
            foreach (var item in items)
            {
                if (item == null || !known.Add(item.MergeKey)) continue;
                var card = new VodDockCard(item) { IsFavorite = _favorites.IsFavorite(item.Title) };
                Cards.Add(card);
                added.Add(card);
                _ = card.LoadPosterAsync();
            }
            return added;
        }

        static string BuildResultStatus(VodSearchResult result, int count, string resourceKey = "Vod_Dock_Results", string fallback = "{0} 条结果 · {1} 个采集站")
        {
            var okSites = result.Statuses.Count(s => s.Ok);
            var failedSites = result.Statuses.Count - okSites;
            var status = string.Format(Localize(resourceKey, fallback), count, okSites);
            if (failedSites > 0)
            {
                status += " · " + string.Format(
                    Localize("Vod_Dock_Failed", "{0} 个站点失败"),
                    failedSites);
            }
            return status;
        }

        /// <summary>
        /// Enriches displayed cards with Douban metadata in the background. Source-site fields stay
        /// authoritative; a failed lookup simply leaves the original card untouched.
        /// </summary>
        async Task EnrichCardsAsync(IReadOnlyList<VodDockCard> cards, VodSettings settings, int generation, CancellationToken token)
        {
            if (_douban == null || cards.Count == 0) return;
            var watch = Stopwatch.StartNew();
            // Let the first cards render before enrichment starts and keep only two lookups in
            // flight, so Douban metadata does not compete with the collection-site search fan-out.
            try { await Task.Delay(180, token).ConfigureAwait(true); } catch (OperationCanceledException) { return; }
            if (generation != _searchGeneration || token.IsCancellationRequested) return;
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 开始豆瓣信息补全 count={cards.Count} generation={generation}");
            using var gate = new SemaphoreSlim(2, 2);
            var missed = 0;
            var tasks = cards.Select(async card =>
            {
                try
                {
                    await gate.WaitAsync(token).ConfigureAwait(true);
                    try
                    {
                        if (generation != _searchGeneration || token.IsCancellationRequested) return;
                        var subject = await _douban.LookupAsync(
                            settings,
                            card.Item.Title,
                            card.Item.Year,
                            Math.Min(settings.TimeoutSeconds, 8),
                            token).ConfigureAwait(true);
                        if (generation != _searchGeneration) return;
                        if (subject == null)
                        {
                            Interlocked.Increment(ref missed);
                            return;
                        }
                        card.ApplyDouban(subject);
                        if (card.PosterImage == null && !string.IsNullOrWhiteSpace(subject.Poster))
                            _ = card.LoadPosterAsync();
                    }
                    finally
                    {
                        gate.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                    // Enrichment is best-effort.
                }
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(true);
            if (missed > 0)
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 豆瓣信息补全部分缺失 count={cards.Count} missed={missed} elapsed={watch.ElapsedMilliseconds}ms");
            else
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣信息补全结束 count={cards.Count} elapsed={watch.ElapsedMilliseconds}ms");
        }

        public void ClearSearch()
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 清空搜索关键词 keyword={SearchText}");
            lock (_searchGate)
            {
                CancelDebounce();
                CancelRunningSearch();
                _searchGeneration++;
            }
            SearchText = string.Empty;
            _ = SearchNowAsync();
        }

        async Task LoadCategoryAsync(int page, bool reset, bool replacePage = false)
        {
            var watch = Stopwatch.StartNew();
            var settings = _settingsProvider();
            if (settings == null || !settings.Enabled || !settings.HasLegalConsent || !IsVisible)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 分类加载跳过 category={_selectedCategoryKey} secondary={_selectedSecondaryKey} page={page + 1} reason={(settings == null ? "settings-null" : !settings.Enabled ? "vod-disabled" : !settings.HasLegalConsent ? "no-legal-consent" : "not-visible")}");
                if (reset && !replacePage)
                {
                    Cards.Clear();
                    HasSearched = false;
                    _categoryHasMore = false;
                    RaiseLoadMore();
                }
                return;
            }

            var ranking = IsRankingCategory ? DoubanRankingCatalog.Find(_selectedSecondaryKey) : null;
            if (reset && !replacePage) RequestScrollReset();
            CancellationToken token;
            int generation;
            lock (_searchGate)
            {
                CancelDebounce();
                CancelRunningSearch();
                _runningSearch = new CancellationTokenSource();
                token = _runningSearch.Token;
                generation = ++_searchGeneration;
                if (reset && !replacePage)
                {
                    _categoryPage = 0;
                    _categoryHasMore = false;
                }
                IsSearching = true;
                SetCategoryStatus(ranking != null
                    ? Localize("Vod_Dock_RankingLoading", "正在载入豆瓣榜单…")
                    : Localize("Vod_Dock_CategoryLoading", "正在载入分类…"));
                RaiseLoadMore();
            }
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 开始加载{(ranking != null ? "豆瓣榜单" : "分类")} category={_selectedCategoryKey} secondary={_selectedSecondaryKey} page={page + 1} reset={reset} replacePage={replacePage} generation={generation}");

            var newCards = new List<VodDockCard>();
            try
            {
                if (ranking != null)
                {
                    if (_douban == null)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 豆瓣榜单加载跳过 ranking={ranking.Key} reason=douban-client-unavailable");
                        if (reset && !replacePage) Cards.Clear();
                        HasSearched = true;
                        SetCategoryStatus(string.Format(
                            Localize("Vod_Dock_Error", "搜索失败：{0}"),
                            "豆瓣客户端不可用"));
                        return;
                    }

                    var rankingPageSize = settings.EffectivePageSize;
                    var subjects = await _douban.LoadRankingAsync(
                        settings,
                        ranking.Key,
                        page * rankingPageSize,
                        rankingPageSize,
                        Math.Min(settings.TimeoutSeconds, 8),
                        token).ConfigureAwait(true);
                    if (generation != _searchGeneration || !IsCategoryView
                        || !string.Equals(_selectedSecondaryKey, ranking.Key, StringComparison.Ordinal))
                        return;

                    if (replacePage && page > 0 && subjects.Count == 0)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣榜单翻页无结果 ranking={ranking.Key} page={page + 1}");
                        _categoryHasMore = false;
                        return;
                    }

                    if (reset || replacePage) Cards.Clear();
                    foreach (var subject in subjects)
                    {
                        var card = BuildRankingCard(ranking, subject);
                        card.IsFavorite = _favorites.IsFavorite(card.Title);
                        Cards.Add(card);
                        newCards.Add(card);
                        _ = card.LoadPosterAsync();
                    }
                    _categoryPage = page;
                    _categoryHasMore = subjects.Count >= rankingPageSize
                        && (ranking.MaxItems == null || (page + 1) * rankingPageSize < ranking.MaxItems);
                    HasSearched = true;
                    if (replacePage) RequestScrollReset();
                    SetCategoryStatus(string.Format(
                        Localize("Vod_Dock_RankingResults", "{0} · 已加载 {1} 部"),
                        Localize(ranking.ResourceKey, ranking.FallbackName),
                        Cards.Count));
                    if (Cards.Count > 0)
                        LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 豆瓣榜单加载完成 ranking={ranking.Key} name={ranking.FallbackName} page={page + 1} added={subjects.Count} total={Cards.Count} hasMore={_categoryHasMore} elapsed={watch.ElapsedMilliseconds}ms");
                    else
                        LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 豆瓣榜单无结果 ranking={ranking.Key} page={page + 1} elapsed={watch.ElapsedMilliseconds}ms");
                    return;
                }

                var secondary = string.IsNullOrEmpty(_selectedSecondaryKey) ? null : _selectedSecondaryKey;
                var nextPage = Math.Max(0, page);
                var attempts = 0;
                VodCategoryResult? result = null;
                var replacedCards = false;
                for (; attempts < 3; attempts++)
                {
                    var requestedPage = nextPage + 1;
                    result = await _aggregator.LoadCategoryAsync(
                        settings,
                        _selectedCategoryKey,
                        requestedPage,
                        token,
                        secondary,
                        CurrentYearToken(),
                        CurrentRegionToken(),
                        CurrentGenreToken()).ConfigureAwait(true);
                    if (generation != _searchGeneration || !IsCategoryView || IsRankingCategory) return;

                    if (replacePage)
                    {
                        if (result.Items.Count == 0)
                        {
                            if (!result.HasMore) break;
                            nextPage++;
                            continue;
                        }
                        if (!replacedCards)
                        {
                            Cards.Clear();
                            if (nextPage == 0) ApplySubCategories(result.SubCategories, true);
                            replacedCards = true;
                        }
                    }
                    else if (reset && attempts == 0)
                    {
                        Cards.Clear();
                        ApplySubCategories(result.SubCategories, true);
                    }
                    var added = AppendUniqueItems(result.Items);
                    newCards.AddRange(added);
                    _categoryPage = nextPage;
                    _categoryHasMore = result.HasMore;
                    nextPage++;
                    if (added.Count > 0 || !result.HasMore) break;
                }
                if (result == null) return;
                if (replacePage && !replacedCards)
                {
                    // Keep the previous page intact when the requested page has no results.
                    // Only clear the first page, and preserve HasMore so a transient empty
                    // probe never permanently disables Next.
                    if (page == 0)
                    {
                        Cards.Clear();
                        ApplySubCategories(result.SubCategories, true);
                        _categoryPage = 0;
                        HasSearched = true;
                    }
                    _categoryHasMore = result.HasMore;
                    SetCategoryStatus(BuildResultStatus(
                        new VodSearchResult { Items = result.Items, Statuses = result.Statuses },
                        Cards.Count,
                        "Vod_Dock_CategoryResults",
                        "{0} 条结果 · {1} 个采集站"));
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 分类翻页无结果 category={_selectedCategoryKey} page={page + 1} cards={Cards.Count} hasMore={_categoryHasMore} elapsed={watch.ElapsedMilliseconds}ms");
                    return;
                }
                _categoryHasMore = _categoryHasMore && newCards.Count > 0;
                HasSearched = true;
                if (replacePage) RequestScrollReset();
                SetCategoryStatus(BuildResultStatus(
                    new VodSearchResult { Items = result.Items, Statuses = result.Statuses },
                    Cards.Count,
                    "Vod_Dock_CategoryResults",
                    "{0} 条结果 · {1} 个采集站"));
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 分类加载完成 category={_selectedCategoryKey} secondary={_selectedSecondaryKey} page={_categoryPage + 1} items={Cards.Count} okSites={result.Statuses.Count(s => s.Ok)} failedSites={result.Statuses.Count(s => !s.Ok)} hasMore={_categoryHasMore} elapsed={watch.ElapsedMilliseconds}ms");
                _ = EnrichCardsAsync(newCards, settings, generation, token);
            }
            catch (OperationCanceledException)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 分类加载已取消 category={_selectedCategoryKey} page={page + 1} elapsed={watch.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                if (generation != _searchGeneration || !IsCategoryView) return;
                if (reset && !replacePage) Cards.Clear();
                HasSearched = true;
                _categoryHasMore = false;
                SetCategoryStatus(string.Format(
                    Localize("Vod_Dock_Error", "搜索失败：{0}"),
                    ex.Message));
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 分类加载失败 category={_selectedCategoryKey} secondary={_selectedSecondaryKey} page={page + 1} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
            }
            finally
            {
                if (generation == _searchGeneration)
                {
                    IsSearching = false;
                    RaiseLoadMore();
                }
            }
        }

        static bool IsDoubanRankingItem(VodItem item) =>
            DoubanRankingCatalog.IsRankingKey(item.SiteId);

        static VodDockCard BuildRankingCard(DoubanRankingDefinition ranking, DoubanSubject subject)
        {
            var item = new VodItem
            {
                SiteId = ranking.Key,
                SiteName = "豆瓣",
                SiteOrder = 0,
                IsPrimarySite = false,
                Format = VodSiteFormat.Json,
                VodId = subject.Id,
                Title = subject.Title,
                Year = subject.Year,
                TypeName = subject.Genres,
                CategoryName = ranking.FallbackName,
                Area = subject.Area,
                Pic = subject.Poster,
                Remarks = subject.Rank > 0 ? "No." + subject.Rank : string.Empty,
                Description = subject.Summary
            };
            var card = new VodDockCard(item);
            card.ApplyDouban(subject);
            return card;
        }

        /// <summary>
        /// A ranking row only knows the Douban id. Never open a playable copy automatically: prefill
        /// the search tab with the title so the user can pick a collection site and card explicitly.
        /// </summary>
        void OpenRankingInSearch(VodDockCard card)
        {
            lock (_searchGate)
            {
                CancelDebounce();
                _searchGeneration++;
            }
            _suppressSearch = true;
            try
            {
                SearchText = card.Title;
            }
            finally
            {
                _suppressSearch = false;
            }
            SetView(DockView.Search);
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 榜单条目转入搜索 title={card.Title} ranking={card.Item.SiteId}");
            if (IsVisible) _ = SearchNowAsync();
        }

        void LoadMore()
        {
            if (!CanLoadMore) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 加载更多 view={_view} targetPage={CurrentPage + 1}");
            if (IsCategoryView) _ = LoadCategoryAsync(_categoryPage + 1, false);
            else if (IsSearchView) _ = LoadMoreSearchAsync();
        }

        void GoFirstPage()
        {
            if (!CanGoPrevPage) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 跳转第一页 view={_view}");
            if (IsCategoryView) _ = LoadCategoryAsync(0, true, replacePage: true);
            else if (IsSearchView) _ = GoToSearchPageAsync(1);
        }

        void GoPrevPage()
        {
            if (!CanGoPrevPage) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 上一页 view={_view} targetPage={Math.Max(1, CurrentPage - 1)}");
            if (IsCategoryView) _ = LoadCategoryAsync(Math.Max(0, _categoryPage - 1), true, replacePage: true);
            else if (IsSearchView) _ = GoToSearchPageAsync(Math.Max(1, _searchPage - 1));
        }

        void GoNextPage()
        {
            if (!CanGoNextPage) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 下一页 view={_view} targetPage={CurrentPage + 1}");
            if (IsCategoryView) _ = LoadCategoryAsync(_categoryPage + 1, true, replacePage: true);
            else if (IsSearchView) _ = GoToSearchPageAsync(Math.Max(1, _searchPage) + 1);
        }

        async Task GoToSearchPageAsync(int targetPage)
        {
            var watch = Stopwatch.StartNew();
            var settings = _settingsProvider();
            var keyword = (SearchText ?? string.Empty).Trim();
            if (settings == null || !settings.Enabled || !settings.HasLegalConsent || !IsVisible || !IsSearchView) return;
            if (keyword.Length == 0 && !settings.ShowPrimaryWhenEmpty) return;

            var page = Math.Max(1, targetPage);
            CancellationToken token;
            int generation;
            lock (_searchGate)
            {
                CancelDebounce();
                CancelRunningSearch();
                _runningSearch = new CancellationTokenSource();
                token = _runningSearch.Token;
                generation = ++_searchGeneration;
                IsSearching = true;
                RaiseLoadMore();
            }

            try
            {
                var addedCards = new List<VodDockCard>();
                var hasMore = false;
                if (keyword.Length == 0)
                {
                    var idleSite = string.IsNullOrEmpty(SelectedSiteId) ? null : SelectedSiteId;
                    var loadedPage = page;
                    IReadOnlyList<VodItem> pageItems = Array.Empty<VodItem>();
                    for (var attempt = 0; attempt < 3; attempt++)
                    {
                        var latest = await _aggregator.LoadLatestAsync(
                            settings,
                            idleSite,
                            token,
                            loadedPage,
                            CurrentYearToken(),
                            CurrentRegionToken(),
                            CurrentGenreToken()).ConfigureAwait(true);
                        if (generation != _searchGeneration || !IsSearchView) return;
                        pageItems = latest.Items;
                        hasMore = latest.HasMore;
                        if (pageItems.Count > 0 || !hasMore) break;
                        loadedPage++;
                    }
                    if (pageItems.Count == 0 && page > 1)
                    {
                        // Keep the current page visible; only mirror the latest HasMore so an
                        // empty probe with more pages remaining can be retried instead of being
                        // permanently stuck.
                        _searchHasMore = hasMore;
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 主源最新翻页无结果，保留当前页 targetPage={page} elapsed={watch.ElapsedMilliseconds}ms");
                        return;
                    }
                    Cards.Clear();
                    addedCards.AddRange(AppendUniqueItems(pageItems));
                    _searchPage = loadedPage;
                    _searchHasMore = hasMore && addedCards.Count > 0;
                    RequestScrollReset();
                    StatusText = Cards.Count > 0
                        ? string.Format(Localize("Vod_Dock_Latest", "主源最新 · {0} 部"), Cards.Count)
                        : Localize("Vod_Dock_LatestEmpty", "主源暂时没有可展示的资源");
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 主源最新翻页完成 page={loadedPage + 1} items={Cards.Count} hasMore={_searchHasMore} elapsed={watch.ElapsedMilliseconds}ms");
                    _ = EnrichCardsAsync(addedCards, settings, generation, token);
                    return;
                }

                var siteIds = string.IsNullOrEmpty(SelectedSiteId) ? null : new[] { SelectedSiteId };
                var primaryOnly = settings.OnlyPrimary && siteIds == null;
                var currentPage = page;
                VodSearchResult? result = null;
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    result = await _aggregator.SearchAsync(
                        settings,
                        keyword,
                        primaryOnly,
                        token,
                        siteIds,
                        CurrentYearToken(),
                        currentPage,
                        CurrentRegionToken(),
                        CurrentGenreToken()).ConfigureAwait(true);
                    if (generation != _searchGeneration || !IsSearchView) return;
                    hasMore = result.HasMore;
                    if (result.Items.Count > 0 || !hasMore) break;
                    currentPage++;
                }
                if (result == null) return;
                if (result.Items.Count == 0 && page > 1)
                {
                    _searchHasMore = hasMore;
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 搜索翻页无结果，保留当前页 targetPage={page} elapsed={watch.ElapsedMilliseconds}ms");
                    return;
                }
                Cards.Clear();
                addedCards.AddRange(AppendUniqueItems(result.Items));
                _searchPage = currentPage;
                _searchHasMore = hasMore && addedCards.Count > 0;
                HasSearched = true;
                RequestScrollReset();
                StatusText = BuildResultStatus(result, Cards.Count);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 搜索翻页完成 keyword={keyword} page={currentPage} items={Cards.Count} okSites={result.Statuses.Count(s => s.Ok)} failedSites={result.Statuses.Count(s => !s.Ok)} hasMore={_searchHasMore} elapsed={watch.ElapsedMilliseconds}ms");
                _ = EnrichCardsAsync(addedCards, settings, generation, token);
            }
            catch (OperationCanceledException)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 搜索翻页已取消 keyword={keyword} targetPage={page} elapsed={watch.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                if (generation == _searchGeneration)
                    StatusText = string.Format(Localize("Vod_Dock_Error", "搜索失败：{0}"), ex.Message);
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 搜索翻页失败 keyword={keyword} targetPage={page} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
            }
            finally
            {
                if (generation == _searchGeneration)
                {
                    IsSearching = false;
                    RaiseLoadMore();
                }
            }
        }

        async Task LoadMoreSearchAsync()
        {
            var watch = Stopwatch.StartNew();
            var settings = _settingsProvider();
            var keyword = (SearchText ?? string.Empty).Trim();
            if (settings == null || !settings.Enabled || !settings.HasLegalConsent || !IsVisible || !IsSearchView) return;
            if (keyword.Length == 0 && !settings.ShowPrimaryWhenEmpty) return;

            CancellationToken token;
            int generation;
            lock (_searchGate)
            {
                CancelDebounce();
                CancelRunningSearch();
                _runningSearch = new CancellationTokenSource();
                token = _runningSearch.Token;
                generation = ++_searchGeneration;
                IsSearching = true;
            }

            try
            {
                var page = _searchPage;
                var addedCards = new List<VodDockCard>();
                var hasMore = false;
                if (keyword.Length == 0)
                {
                    var idleSite = string.IsNullOrEmpty(SelectedSiteId) ? null : SelectedSiteId;
                    for (var attempt = 0; attempt < 3; attempt++)
                    {
                        page++;
                        var latest = await _aggregator.LoadLatestAsync(
                            settings,
                            idleSite,
                            token,
                            page,
                            CurrentYearToken(),
                            CurrentRegionToken(),
                            CurrentGenreToken()).ConfigureAwait(true);
                        if (generation != _searchGeneration || !IsSearchView) return;
                        var added = AppendUniqueItems(latest.Items);
                        addedCards.AddRange(added);
                        hasMore = latest.HasMore;
                        _searchPage = page;
                        _searchHasMore = hasMore;
                        if (added.Count > 0 || !hasMore) break;
                    }
                    _searchHasMore = hasMore && addedCards.Count > 0;
                    StatusText = Cards.Count > 0
                        ? string.Format(Localize("Vod_Dock_Latest", "主源最新 · {0} 部"), Cards.Count)
                        : Localize("Vod_Dock_LatestEmpty", "主源暂时没有可展示的资源");
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 主源最新加载更多完成 page={_searchPage + 1} items={Cards.Count} hasMore={_searchHasMore} elapsed={watch.ElapsedMilliseconds}ms");
                    _ = EnrichCardsAsync(addedCards, settings, generation, token);
                    return;
                }

                var siteIds = string.IsNullOrEmpty(SelectedSiteId) ? null : new[] { SelectedSiteId };
                var primaryOnly = settings.OnlyPrimary && siteIds == null;
                VodSearchResult? result = null;
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    page++;
                    result = await _aggregator.SearchAsync(
                        settings,
                        keyword,
                        primaryOnly,
                        token,
                        siteIds,
                        CurrentYearToken(),
                        page,
                        CurrentRegionToken(),
                        CurrentGenreToken()).ConfigureAwait(true);
                    if (generation != _searchGeneration || !IsSearchView) return;
                    var added = AppendUniqueItems(result.Items);
                    addedCards.AddRange(added);
                    hasMore = result.HasMore;
                    _searchPage = page;
                    _searchHasMore = hasMore;
                    if (added.Count > 0 || !hasMore) break;
                }
                _searchHasMore = hasMore && addedCards.Count > 0;
                if (result != null)
                {
                    HasSearched = true;
                    StatusText = BuildResultStatus(result, Cards.Count);
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 搜索加载更多完成 keyword={keyword} page={_searchPage + 1} items={Cards.Count} okSites={result.Statuses.Count(s => s.Ok)} failedSites={result.Statuses.Count(s => !s.Ok)} hasMore={_searchHasMore} elapsed={watch.ElapsedMilliseconds}ms");
                    _ = EnrichCardsAsync(addedCards, settings, generation, token);
                }
            }
            catch (OperationCanceledException)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 搜索加载更多已取消 keyword={keyword} elapsed={watch.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                if (generation == _searchGeneration)
                    StatusText = string.Format(Localize("Vod_Dock_Error", "搜索失败：{0}"), ex.Message);
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 搜索加载更多失败 keyword={keyword} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
            }
            finally
            {
                if (generation == _searchGeneration)
                {
                    IsSearching = false;
                    RaiseLoadMore();
                }
            }
        }

        async void Refresh()
        {
            if (IsRefreshing) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 刷新点播视图 view={_view}");
            IsRefreshing = true;
            try
            {
                if (IsHistoryView)
                {
                    // History rows are owned by the host's resume store. The event makes it re-read
                    // the store and push a fresh snapshot back through SetHistory.
                    HistoryRefreshRequested?.Invoke();
                    RequestScrollReset();
                    // A short acknowledgement so an instant local reload still gives visible feedback.
                    await Task.Delay(300);
                    return;
                }
                if (IsFavoritesView)
                {
                    // Refresh must also see edits made by another SrcBox instance, so bypass the
                    // store's one-time load cache before rebuilding the cards.
                    _favorites.ReloadFromDisk();
                    RefreshFavorites();
                    RequestScrollReset();
                    await Task.Delay(300);
                    return;
                }
                _aggregator.ClearCache();
                if (IsCategoryView)
                {
                    await LoadCategoryAsync(0, true);
                    return;
                }
                await SearchNowAsync();
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 刷新点播视图失败 view={_view} error={ex.Message}");
            }
            finally
            {
                IsRefreshing = false;
            }
        }

        void SelectSite(string? id)
        {
            SelectedSiteId = string.IsNullOrEmpty(id) ? AllSites : id;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 切换站点筛选 siteId={(string.IsNullOrEmpty(id) ? "all" : id)}");
            _ = SearchNowAsync();
        }

        void ScheduleSearch()
        {
            CancelDebounce();
            if (!HasSearchText)
            {
                // Clearing the box falls back to the primary site's latest releases (unless the
                // setting turns that off), so the panel never goes blank.
                _ = SearchNowAsync();
                return;
            }
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 搜索输入防抖排队 keyword={SearchText} delayMs={_debounce.TotalMilliseconds:0}");

            var settings = _settingsProvider();
            if (settings?.AutoExpand == true) IsExpanded = true;

            // The schedule owns a generation token: if any other search starts before the timer
            // elapses (explicit SearchNow, a newer keystroke), this debounce must stand down.
            var generation = ++_searchGeneration;
            _debounceSearch = new CancellationTokenSource();
            var token = _debounceSearch.Token;
            _ = DebounceAsync(token, generation);
        }

        async Task DebounceAsync(CancellationToken token, int generation)
        {
            try
            {
                await Task.Delay(_debounce, token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested || generation != _searchGeneration)
                return;

            await StartSearchAsync(generation).ConfigureAwait(true);
        }

        /// <summary>Cancels only the debounce timer; an explicitly started search must survive it.</summary>
        void CancelDebounce()
        {
            var pending = _debounceSearch;
            _debounceSearch = null;
            if (pending == null) return;
            try { pending.Cancel(); } catch { }
        }

        /// <summary>Cancels an in-flight aggregation; its results would be stale anyway.</summary>
        void CancelRunningSearch()
        {
            var running = _runningSearch;
            _runningSearch = null;
            if (running == null) return;
            try { running.Cancel(); } catch { }
        }

        // ---- "now playing" strip (third dock state, 56px) ----------------------------------

        bool _isVodPlaying;
        bool _isBrowsingWhilePlaying;
        string _nowTitle = string.Empty;
        string _nowMeta = string.Empty;
        string _nowSourceName = string.Empty;

        /// <summary>True while a VOD episode owns the dock. Presentation state alone never collapses it.</summary>
        public bool IsVodPlaying
        {
            get => _isVodPlaying;
            private set
            {
                if (!SetProperty(ref _isVodPlaying, value)) return;
                OnPropertyChanged(nameof(DockHeight));
                OnPropertyChanged(nameof(ShowDock));
            }
        }

        /// <summary>True while the resource area is expanded during VOD playback (browsing never stops playback).</summary>
        public bool IsBrowsingWhilePlaying
        {
            get => _isBrowsingWhilePlaying;
            private set
            {
                if (!SetProperty(ref _isBrowsingWhilePlaying, value)) return;
                OnPropertyChanged(nameof(DockHeight));
            }
        }

        /// <summary>
        /// Header action: expands the bottom dock in bottom mode, or reveals the standalone side
        /// panel in drawer mode, so the same button always does the thing the layout implies.
        /// </summary>
        void Expand()
        {
            IsExpanded = true;
            // First reveal with no keyword: fill the panel with the primary site's latest releases.
            if (IsCategoryView || !HasSearchText) _ = LoadActiveViewAsync();
        }

        void Collapse()
        {
            IsExpanded = false;
            IsBrowsingWhilePlaying = false;
        }

        /// <summary>While playing: opens or closes the browse/search area without interrupting playback.</summary>
        void ToggleBrowseWhilePlaying()
        {
            if (!IsVodPlaying)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug("[Vod] 播放中浏览切换跳过 reason=not-playing");
                return;
            }
            IsBrowsingWhilePlaying = !IsBrowsingWhilePlaying;
            IsExpanded = IsBrowsingWhilePlaying;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 播放中切换浏览面板 browsing={IsBrowsingWhilePlaying} title={NowPlayingItem?.Title}");
            if (IsBrowsingWhilePlaying)
                _ = LoadActiveViewAsync();
        }

        Task LoadActiveViewAsync() =>
            IsCategoryView ? LoadCategoryAsync(0, true) : SearchNowAsync();

        public string NowTitle
        {
            get => _nowTitle;
            private set => SetProperty(ref _nowTitle, value);
        }

        public string NowMeta
        {
            get => _nowMeta;
            private set => SetProperty(ref _nowMeta, value);
        }

        /// <summary>Display name of the site currently supplying the VOD playback.</summary>
        public string NowSourceName
        {
            get => _nowSourceName;
            private set => SetProperty(ref _nowSourceName, value);
        }

        string _vodBufferingText = string.Empty;

        /// <summary>
        /// One-line buffering/retry hint shown in the now-playing strip while the first frames are
        /// still being buffered. Empty hides it; the host owns the wording and lifetime.
        /// </summary>
        public string VodBufferingText
        {
            get => _vodBufferingText;
            set => SetProperty(ref _vodBufferingText, value ?? string.Empty);
        }

        public VodItem? NowPlayingItem { get; private set; }

        public int NowPlayingEpisode { get; private set; }

        /// <summary>
        /// Updates the now-playing metadata without touching the expanded state: a resource panel the
        /// user opened before pressing play stays open, in both the bottom dock and the right drawer.
        /// </summary>
        public void SetNowPlaying(VodItem item, int episodeNumber, string sourceName)
        {
            if (item == null) return;
            // Switching to another title: drop the previous title's poster and collage so the
            // loading page never shows the old show's artwork while the new poster downloads.
            if (!ReferenceEquals(NowPlayingItem, item))
            {
                _nowPlayingPoster = null;
                BackdropPosters.Clear();
            }
            NowPlayingItem = item;
            NowPlayingEpisode = episodeNumber;
            NowSourceName = string.IsNullOrWhiteSpace(sourceName) ? item.SiteName : sourceName;
            NowTitle = item.Title;
            NowMeta = string.Format(
                Localize("Vod_Dock_NowMeta", "第 {0} 集 · {1}"),
                episodeNumber,
                NowSourceName);
            IsVisible = _settingsProvider()?.HasLegalConsent == true;
            IsVodPlaying = true;
            IsBrowsingWhilePlaying = IsExpanded;
            RefreshBackdropPosters();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 点播播放开始 title={item.Title} site={NowSourceName} siteId={item.SiteId} episode={episodeNumber}");
            _ = LoadNowPlayingPosterAsync(item);
        }

        /// <summary>
        /// Leaves the VOD strip. The resource panel's expanded state is kept on purpose: a bottom
        /// dock or right drawer the user opened stays open after VOD playback stops.
        /// </summary>
        public void ClearNowPlaying()
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 点播播放结束 title={NowPlayingItem?.Title} site={NowSourceName} episode={NowPlayingEpisode}");
            NowPlayingItem = null;
            _nowPlayingPoster = null;
            BackdropPosters.Clear();
            NowPlayingEpisode = 0;
            IsVodPlaying = false;
            IsBrowsingWhilePlaying = false;
            NowTitle = string.Empty;
            NowMeta = string.Empty;
            NowSourceName = string.Empty;
        }

        /// <summary>Shows a one-line status message (used by the host when playback fails).</summary>
        public void Notify(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 界面提示 message={message}");
            StatusText = message;
        }

        static string Localize(string key, string fallback) =>
            ResxLocalizer.Get(key, fallback);
    }

    /// <summary>One merged title rendered as a card. Immutable once constructed.</summary>
    public sealed class VodDockCard : ObservableObject
    {
        string _metaLine;
        string _toolTipText;
        bool _isFavorite;
        DoubanSubject? _douban;

        public VodDockCard(VodItem item)
        {
            Item = item;
            Title = item.Title;
            _metaLine = item.MetaLine;
            Remarks = item.Remarks ?? string.Empty;
            var ranking = DoubanRankingCatalog.Find(item.SiteId);
            SourceCountText = ranking != null
                ? ranking.Badge
                : string.Format(
                    ResxLocalizer.Get("Vod_Dock_SourceCount", "{0} 源"),
                    Math.Max(1, item.SourceCount));
            IsPrimary = item.IsPrimarySite || item.GroupIndex == 0 && item.SourceCount > 0;
            PosterInitial = string.IsNullOrEmpty(item.Title) ? "?" : item.Title.Substring(0, 1);
            SourceName = item.SiteName;
            _toolTipText = BuildToolTip(item, null);
        }

        public VodItem Item { get; }
        public string Title { get; }
        public string MetaLine
        {
            get => _metaLine;
            private set => SetProperty(ref _metaLine, value);
        }
        public string ToolTipText
        {
            get => _toolTipText;
            private set => SetProperty(ref _toolTipText, value);
        }
        public string Synopsis
        {
            get
            {
                var text = !string.IsNullOrWhiteSpace(_douban?.Summary)
                    ? _douban!.Summary
                    : Item.Description;
                if (string.IsNullOrWhiteSpace(text))
                    return ResxLocalizer.Get("Vod_Dock_NoSynopsis", "暂无简介");
                return text!.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            }
        }
        public string RatingText => _douban?.Rating ?? string.Empty;
        public bool HasRating => !string.IsNullOrWhiteSpace(RatingText);
        public string Remarks { get; }
        public string SourceCountText { get; }
        public bool IsPrimary { get; }
        public string PosterInitial { get; }
        public string SourceName { get; }
        public bool HasRemarks => !string.IsNullOrWhiteSpace(Remarks);

        /// <summary>Decoded poster; null until it loads (or forever when the site has none).</summary>
        public ImageSource? PosterImage
        {
            get => _posterImage;
            private set
            {
                _posterImage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasPoster));
            }
        }

        public bool HasPoster => _posterImage != null;

        /// <summary>True when the title is in the favourite sidecar; drives the star glyph on every surface.</summary>
        public bool IsFavorite
        {
            get => _isFavorite;
            set
            {
                if (!SetProperty(ref _isFavorite, value)) return;
                OnPropertyChanged(nameof(FavoriteToolTip));
            }
        }

        public string FavoriteToolTip => IsFavorite
            ? ResxLocalizer.Get("Vod_Menu_FavoriteRemove", "取消收藏")
            : ResxLocalizer.Get("Vod_Menu_FavoriteAdd", "收藏");

        /// <summary>Applies best-effort Douban metadata; source title/remarks remain intact.</summary>
        public void ApplyDouban(DoubanSubject? subject)
        {
            if (subject == null) return;
            _douban = subject;
            var parts = new List<string>();
            var genres = !string.IsNullOrWhiteSpace(subject.Genres) ? subject.Genres : Item.TypeName;
            if (!string.IsNullOrWhiteSpace(genres)) parts.Add(genres.Trim());
            var year = !string.IsNullOrWhiteSpace(Item.Year) ? Item.Year : subject.Year;
            if (!string.IsNullOrWhiteSpace(year)) parts.Add(year.Trim());
            if (!string.IsNullOrWhiteSpace(Remarks)) parts.Add(Remarks.Trim());
            MetaLine = string.Join(" · ", parts);
            ToolTipText = BuildToolTip(Item, subject);
            OnPropertyChanged(nameof(RatingText));
            OnPropertyChanged(nameof(HasRating));
            OnPropertyChanged(nameof(Synopsis));
            if (PosterImage == null && !string.IsNullOrWhiteSpace(subject.Poster))
                _posterRequested = false;
        }

        static string BuildToolTip(VodItem item, DoubanSubject? subject)
        {
            if (subject == null) return item.Title;
            var parts = new List<string> { item.Title };
            if (!string.IsNullOrWhiteSpace(subject.Rating)) parts.Add("豆瓣 " + subject.Rating);
            if (!string.IsNullOrWhiteSpace(subject.Genres)) parts.Add(subject.Genres);
            var year = !string.IsNullOrWhiteSpace(item.Year) ? item.Year : subject.Year;
            if (!string.IsNullOrWhiteSpace(year)) parts.Add(year);
            if (!string.IsNullOrWhiteSpace(subject.Area)) parts.Add(subject.Area);
            if (!string.IsNullOrWhiteSpace(subject.Directors)) parts.Add(subject.Directors);
            if (!string.IsNullOrWhiteSpace(subject.Summary)) parts.Add(subject.Summary);
            return string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        }

        ImageSource? _posterImage;
        bool _posterRequested;

        /// <summary>
        /// Starts the poster download. Must be called on the UI thread: the completed bitmap is
        /// posted back through the captured synchronization context so the binding stays single
        /// threaded.
        /// </summary>
        public async Task LoadPosterAsync()
        {
            if (_posterRequested) return;
            _posterRequested = true;
            var urls = new List<string>();
            if (!string.IsNullOrWhiteSpace(Item.Pic)) urls.Add(Item.Pic);
            var doubanPoster = _douban?.Poster;
            if (!string.IsNullOrWhiteSpace(doubanPoster) && !urls.Contains(doubanPoster!, StringComparer.Ordinal))
                urls.Add(doubanPoster!);

            var context = SynchronizationContext.Current;
            foreach (var url in urls)
            {
                var bitmap = await VodPosterLoader.GetAsync(url).ConfigureAwait(false);
                if (bitmap == null) continue;
                void Apply() => PosterImage = bitmap;
                if (context != null) context.Post(_ => Apply(), null);
                else Apply();
                return;
            }
        }
    }

    /// <summary>A chip in the site filter row ("全部源" plus one entry per enabled site).</summary>
    public sealed class VodDockSiteFilter : ObservableObject
    {
        bool _isSelected;

        public VodDockSiteFilter(string id, string name, bool isPrimary)
        {
            Id = id ?? string.Empty;
            Name = string.IsNullOrWhiteSpace(name) ? "?" : name;
            IsPrimary = isPrimary;
        }

        public string Id { get; }
        public string Name { get; }
        public bool IsPrimary { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetProperty(ref _isSelected, value) && IsPrimary)
                    OnPropertyChanged(nameof(PrimaryBadgeVisibility));
            }
        }

        public System.Windows.Visibility PrimaryBadgeVisibility =>
            IsPrimary ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    /// <summary>One canonical category chip shown in the category tab.</summary>
    public sealed class VodDockCategoryOption : ObservableObject
    {
        bool _isSelected;

        public VodDockCategoryOption(string key, string name, bool isSelected)
        {
            Key = key ?? string.Empty;
            Name = name ?? string.Empty;
            _isSelected = isSelected;
        }

        public string Key { get; }
        public string Name { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }

    /// <summary>One row of the dock's watch-history tab, built from a persisted resume entry.</summary>
    public sealed class VodHistoryItem : ViewModelBase
    {
        ImageSource? _posterImage;
        string? _posterUrlRequested;
        bool _isFavorite;

        public VodHistoryItem(VodResumeEntry entry)
        {
            Entry = entry ?? new VodResumeEntry();
        }

        public VodResumeEntry Entry { get; private set; }
        public new string Title => Entry.Title;
        public string PosterInitial => string.IsNullOrEmpty(Title) ? "?" : Title.Substring(0, 1);
        public string Remarks => Entry.Remarks ?? string.Empty;
        public bool HasRemarks => !string.IsNullOrWhiteSpace(Entry.Remarks);

        /// <summary>Mirrors the favourite sidecar so the history row and its context menu agree.</summary>
        public bool IsFavorite
        {
            get => _isFavorite;
            set
            {
                if (!SetProperty(ref _isFavorite, value)) return;
                OnPropertyChanged(nameof(FavoriteToolTip));
            }
        }

        public string FavoriteToolTip => IsFavorite
            ? ResxLocalizer.Get("Vod_Menu_FavoriteRemove", "取消收藏")
            : ResxLocalizer.Get("Vod_Menu_FavoriteAdd", "收藏");

        public string Synopsis
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Entry.Description))
                    return ResxLocalizer.Get("Vod_Dock_NoSynopsis", "暂无简介");
                return Entry.Description.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            }
        }

        /// <summary>Applies a newer snapshot in place without dropping the already loaded poster.</summary>
        public void Update(VodResumeEntry entry)
        {
            var previousPoster = Entry.PosterUrl;
            Entry = entry ?? new VodResumeEntry();
            if (!string.Equals(previousPoster, Entry.PosterUrl, StringComparison.Ordinal))
            {
                _posterUrlRequested = null;
                PosterImage = null;
            }
            OnPropertyChanged(nameof(Entry));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(PosterInitial));
            OnPropertyChanged(nameof(Remarks));
            OnPropertyChanged(nameof(HasRemarks));
            OnPropertyChanged(nameof(MetaLine));
            OnPropertyChanged(nameof(UpdatedText));
            OnPropertyChanged(nameof(UpdatedShortText));
            OnPropertyChanged(nameof(ResumeHint));
            OnPropertyChanged(nameof(Synopsis));
        }

        /// <summary>Poster saved with the resume entry; falls back to the letter tile when absent.</summary>
        public ImageSource? PosterImage
        {
            get => _posterImage;
            private set => SetProperty(ref _posterImage, value);
        }

        public async Task LoadPosterAsync()
        {
            var url = Entry.PosterUrl;
            if (string.IsNullOrWhiteSpace(url)) return;
            if (string.Equals(_posterUrlRequested, url, StringComparison.Ordinal)) return;
            _posterUrlRequested = url;
            try
            {
                var context = SynchronizationContext.Current;
                var bitmap = await VodPosterLoader.GetAsync(url).ConfigureAwait(false);
                if (bitmap == null)
                {
                    _posterUrlRequested = null;
                    return;
                }
                void Apply()
                {
                    if (!string.Equals(Entry.PosterUrl, url, StringComparison.Ordinal)) return;
                    PosterImage = bitmap;
                }
                if (context != null) context.Post(_ => Apply(), null);
                else Apply();
            }
            catch
            {
                _posterUrlRequested = null;
            }
        }

        public string MetaLine => string.Format(
            ResxLocalizer.Get("Vod_History_Meta", "第 {0} 集 · {1} · {2}"),
            Entry.EpisodeIndex + 1,
            FormatPosition(Entry.Seconds),
            string.IsNullOrWhiteSpace(Entry.SiteName) ? "?" : Entry.SiteName);

        public string UpdatedText => Entry.UpdatedUtc == DateTime.MinValue
            ? string.Empty
            : Entry.UpdatedUtc.ToLocalTime().ToString("MM-dd HH:mm", System.Globalization.CultureInfo.CurrentCulture);

        /// <summary>Compact timestamp for the poster card: time today, month-day this year, else date.</summary>
        public string UpdatedShortText
        {
            get
            {
                if (Entry.UpdatedUtc == DateTime.MinValue) return string.Empty;
                var local = Entry.UpdatedUtc.ToLocalTime();
                var now = DateTime.Now;
                if (local.Date == now.Date)
                    return local.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture);
                return local.Year == now.Year
                    ? local.ToString("MM-dd", System.Globalization.CultureInfo.CurrentCulture)
                    : local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.CurrentCulture);
            }
        }

        public string ResumeHint => Entry.Seconds >= 5
            ? string.Format(ResxLocalizer.Get("Vod_History_Resume", "看到 {0}"), FormatPosition(Entry.Seconds))
            : ResxLocalizer.Get("Vod_History_NotStarted", "尚未开始");

        static string FormatPosition(double seconds)
        {
            var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"mm\:ss");
        }
    }
}
