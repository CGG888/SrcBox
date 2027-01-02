using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Fans one keyword out to every enabled collection site, merges the hits and reports one status
    /// per site. Designed to be UI-free and fully offline testable: providers are injected through a
    /// factory, and the network is never touched by the unit tests.
    /// </summary>
    public sealed class VodAggregator
    {
        public static VodAggregator Instance { get; } = new VodAggregator();

        /// <summary>
        /// Raised on a background thread when a slow-site search finishes after a partial result was
        /// already returned. Subscribers must marshal to their UI thread.
        /// </summary>
        public event Action<VodSearchPatch>? SearchPatched;

        public const int MaxPage = 200;
        const int MaxConcurrency = 8;
        const int MaxMergedPageItems = 120;
        static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
        /// <summary>Home / category pages change slowly; a short cache makes back-and-forth browsing instant.</summary>
        static readonly TimeSpan ListCacheTtl = TimeSpan.FromMinutes(3);
        const int MaxCacheEntries = 24;
        const int MaxListCacheEntries = 48;

        static readonly IVodProvider JsonProvider = new AppleCmsJsonProvider();
        static readonly IVodProvider XmlProvider = new AppleCmsXmlProvider();

        readonly ConcurrentDictionary<string, CacheEntry> _cache = new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, CategoryCacheEntry> _categoryCache = new ConcurrentDictionary<string, CategoryCacheEntry>(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, ListCacheEntry> _listCache = new ConcurrentDictionary<string, ListCacheEntry>(StringComparer.Ordinal);
        /// <summary>Coalesces identical searches that are already running so rapid triggers share one fan-out.</summary>
        readonly ConcurrentDictionary<string, Lazy<Task<VodSearchResult>>> _inflightSearch = new ConcurrentDictionary<string, Lazy<Task<VodSearchResult>>>(StringComparer.Ordinal);
        /// <summary>Sites that recently timed out twice are skipped briefly instead of slowing every query.</summary>
        readonly ConcurrentDictionary<string, SiteHealth> _siteHealth = new ConcurrentDictionary<string, SiteHealth>(StringComparer.Ordinal);
        /// <summary>Deduplicates background stale-while-revalidate refreshes per list key.</summary>
        readonly ConcurrentDictionary<string, byte> _refreshingLists = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        static readonly TimeSpan SiteCooldown = TimeSpan.FromSeconds(45);
        const int SiteFailureThreshold = 2;
        readonly Func<VodSiteFormat, IVodProvider?> _providerFactory;

        public VodAggregator()
            : this(DefaultProviderFactory)
        {
        }

        public VodAggregator(Func<VodSiteFormat, IVodProvider?> providerFactory)
        {
            _providerFactory = providerFactory ?? DefaultProviderFactory;
        }

        static IVodProvider? DefaultProviderFactory(VodSiteFormat format)
        {
            switch (format)
            {
                case VodSiteFormat.Json: return JsonProvider;
                case VodSiteFormat.Xml: return XmlProvider;
                default: return null;
            }
        }

        /// <summary>
        /// Runs the search. Never throws for a single failing site; only cancellation bubbles.
        /// <paramref name="siteIds"/> restricts the fan-out to specific sites (the dock's site chips);
        /// null means every enabled site.
        /// </summary>
        public static IReadOnlyList<VodSite> ResolveSites(VodSettings? settings, bool primaryOnly, IReadOnlyCollection<string>? siteIds)
        {
            var sites = settings?.GetAvailableSites() ?? (IReadOnlyList<VodSite>)Array.Empty<VodSite>();
            if (siteIds != null && siteIds.Count > 0) sites = sites.Where(s => siteIds.Contains(s.Id)).ToList();
            if (primaryOnly) sites = sites.Where(s => s.Primary).ToList();
            return sites;
        }

        /// <summary>
        /// Deterministic signature for a search query, shared by partial-result patches and their
        /// callers so a slow site finishing after the user changed filters/page is discarded.
        /// </summary>
        public static string ComputeQuerySignature(
            VodSettings? settings,
            string? keyword,
            IReadOnlyList<VodSite> sites,
            string? yearToken,
            string? regionToken,
            string? genreToken,
            int page)
        {
            var ids = sites == null ? "" : string.Join(",", sites.Select(s => s.Id).OrderBy(id => id, StringComparer.Ordinal));
            return VodText.Normalize(keyword ?? string.Empty) + "|" + ids + "|" + Math.Max(1, page) + "|"
                   + (yearToken ?? "") + "|" + (regionToken ?? "") + "|" + (genreToken ?? "") + "|"
                   + (int)(settings?.Sort ?? VodSortMode.Latest) + "|" + (VodAdultProtection.IsActive(settings) ? "a" : "n");
        }

        public async Task<VodSearchResult> SearchAsync(
            VodSettings settings,
            string keyword,
            bool primaryOnly,
            CancellationToken cancellationToken,
            IReadOnlyCollection<string>? siteIds = null,
            string? yearToken = null,
            int page = 1,
            string? regionToken = null,
            string? genreToken = null,
            TimeSpan? softDeadline = null)
        {
            var needle = VodText.Normalize(keyword);
            var sites = ResolveSites(settings, primaryOnly, siteIds);
            if (needle.Length == 0 || sites.Count == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 聚合搜索跳过 keyword={keyword} page={page} sites={sites.Count} reason={(needle.Length == 0 ? "empty-keyword" : "no-sites")}");
                return new VodSearchResult { Keyword = keyword ?? string.Empty };
            }

            var currentPage = Math.Max(1, page);
            var signature = ComputeQuerySignature(settings, keyword, sites, yearToken, regionToken, genreToken, currentPage);
            var key = BuildCacheKey(settings, needle, sites, primaryOnly, yearToken, regionToken, genreToken, currentPage);
            if (_cache.TryGetValue(key, out var cached) && !cached.Expired)
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 搜索完成（内存缓存） keyword={keyword} page={currentPage} sites={sites.Count} items={cached.Items.Count} fromCache=true");
                return new VodSearchResult
                {
                    Keyword = keyword,
                    Items = VodAdultContentFilter.Filter(cached.Items, settings),
                    Statuses = cached.Statuses,
                    FromCache = true,
                    HasMore = cached.HasMore,
                    QuerySignature = signature
                };
            }

            if (VodListDiskCache.TryRead(key, out var snapshot) && snapshot != null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 搜索完成（磁盘缓存，后台刷新） keyword={keyword} page={currentPage} sites={sites.Count} items={snapshot.Items.Count} stale=true");
                ScheduleListRefresh(key, async () =>
                {
                    await RunSearchAsync(settings!, keyword ?? string.Empty, needle, sites, yearToken, regionToken, genreToken, currentPage, key, null).ConfigureAwait(false);
                });
                return new VodSearchResult
                {
                    Keyword = keyword,
                    Items = VodAdultContentFilter.Filter(snapshot.Items, settings),
                    Statuses = snapshot.Statuses,
                    HasMore = snapshot.HasMore,
                    FromCache = true,
                    Stale = true,
                    QuerySignature = signature
                };
            }

            // Lazy defers starting the shared task until after the dictionary entry exists, so a
            // synchronously completed search can remove its own entry without racing the insert.
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 发起聚合搜索 keyword={keyword} page={currentPage} sites={sites.Count} siteIds={string.Join(",", sites.Select(s => s.Id))} primaryOnly={primaryOnly} filters=year:{yearToken}|region:{regionToken}|genre:{genreToken}");
            var lazy = _inflightSearch.GetOrAdd(key, _ => new Lazy<Task<VodSearchResult>>(
                () => RunSearchAsync(settings!, keyword ?? string.Empty, needle, sites, yearToken, regionToken, genreToken, currentPage, key, softDeadline),
                LazyThreadSafetyMode.ExecutionAndPublication));
            return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        async Task<VodSearchResult> RunSearchAsync(
            VodSettings settings,
            string keyword,
            string needle,
            IReadOnlyList<VodSite> sites,
            string? yearToken,
            string? regionToken,
            string? genreToken,
            int currentPage,
            string key,
            TimeSpan? softDeadline)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                // Another caller may have finished the same search between the cache check and registration.
                if (_cache.TryGetValue(key, out var cached) && !cached.Expired)
                {
                    _inflightSearch.TryRemove(key, out _);
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 聚合搜索命中并发缓存 keyword={keyword} page={currentPage} items={cached.Items.Count} elapsed={watch.ElapsedMilliseconds}ms");
                    return new VodSearchResult
                    {
                        Keyword = keyword,
                        Items = VodAdultContentFilter.Filter(cached.Items, settings),
                        Statuses = cached.Statuses,
                        FromCache = true,
                        HasMore = cached.HasMore,
                        QuerySignature = ComputeQuerySignature(settings, keyword, sites, yearToken, regionToken, genreToken, currentPage)
                    };
                }

                // Not disposed on purpose: background tasks may still release the gate after a
                // partial soft-deadline response has already returned to the caller.
                var gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
                var timeout = Math.Clamp(settings.TimeoutSeconds, 3, 30);
                // Shared work runs without any single caller's token: one caller cancelling must not
                // abort the fan-out for the others or discard a cache fill already in progress.
                var tasks = sites.Select(site => SearchSiteAsync(site, keyword, currentPage, timeout, gate, CancellationToken.None)).ToList();
                var allTask = Task.WhenAll(tasks);

                if (softDeadline.HasValue && softDeadline.Value > TimeSpan.Zero && !allTask.IsCompleted)
                {
                    var winner = await Task.WhenAny(allTask, Task.Delay(softDeadline.Value)).ConfigureAwait(false);
                    if (!ReferenceEquals(winner, allTask))
                    {
                        var partialOutcomes = new List<SearchSiteOutcome>();
                        var pending = new List<string>();
                        for (var i = 0; i < tasks.Count; i++)
                        {
                            if (tasks[i].IsCompletedSuccessfully) partialOutcomes.Add(tasks[i].Result);
                            else pending.Add(sites[i].Id);
                        }
                        var partial = BuildSearchResult(settings, keyword, needle, sites, yearToken, regionToken, genreToken, currentPage, partialOutcomes);
                        LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 搜索达到软截止，先返回部分结果 keyword={keyword} page={currentPage} sites={sites.Count} completed={partialOutcomes.Count} pending={pending.Count} pendingSites={string.Join(",", pending)} deadlineMs={softDeadline.Value.TotalMilliseconds:0} elapsed={watch.ElapsedMilliseconds}ms");
                        LogSiteStatuses("搜索", keyword, currentPage, partial.Statuses);
                        partial = new VodSearchResult
                        {
                            Keyword = partial.Keyword,
                            Items = partial.Items,
                            Statuses = partial.Statuses,
                            HasMore = partial.HasMore,
                            IsPartial = true,
                            PendingSiteIds = pending,
                            QuerySignature = ComputeQuerySignature(settings, keyword, sites, yearToken, regionToken, genreToken, currentPage)
                        };
                        // Keep the in-flight entry until the background completion stores the final
                        // result, then notify subscribers so slow-site cards can be merged in.
                        _ = CompleteSearchInBackground(key, allTask, settings, keyword, needle, sites, yearToken, regionToken, genreToken, currentPage);
                        return partial;
                    }
                }

                var outcomes = await allTask.ConfigureAwait(false);
                var result = BuildSearchResult(settings, keyword, needle, sites, yearToken, regionToken, genreToken, currentPage, outcomes);
                StoreSearch(key, result);
                _inflightSearch.TryRemove(key, out _);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 搜索完成 keyword={keyword} page={currentPage} sites={sites.Count} items={result.Items.Count} okSites={result.Statuses.Count(s => s.Ok)} failedSites={result.Statuses.Count(s => !s.Ok)} elapsed={watch.ElapsedMilliseconds}ms");
                LogSiteStatuses("搜索", keyword, currentPage, result.Statuses);
                return result;
            }
            catch (Exception ex)
            {
                _inflightSearch.TryRemove(key, out _);
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 聚合搜索异常 keyword={keyword} page={currentPage} sites={sites.Count} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
                throw;
            }
        }

        async Task CompleteSearchInBackground(
            string key,
            Task<SearchSiteOutcome[]> allTask,
            VodSettings settings,
            string keyword,
            string needle,
            IReadOnlyList<VodSite> sites,
            string? yearToken,
            string? regionToken,
            string? genreToken,
            int currentPage)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var outcomes = await allTask.ConfigureAwait(false);
                var result = BuildSearchResult(settings, keyword, needle, sites, yearToken, regionToken, genreToken, currentPage, outcomes);
                StoreSearch(key, result);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 后台补全搜索完成 keyword={keyword} page={currentPage} sites={sites.Count} items={result.Items.Count} okSites={result.Statuses.Count(s => s.Ok)} failedSites={result.Statuses.Count(s => !s.Ok)} elapsed={watch.ElapsedMilliseconds}ms");
                LogSiteStatuses("搜索", keyword, currentPage, result.Statuses);
                var signature = ComputeQuerySignature(settings, keyword, sites, yearToken, regionToken, genreToken, currentPage);
                try { SearchPatched?.Invoke(new VodSearchPatch(signature, keyword, result)); }
                catch { /* A subscriber failure must not break the fan-out completion. */ }
            }
            catch (Exception ex)
            {
                // Best effort: the partial result already reached the caller.
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 后台补全搜索失败 keyword={keyword} page={currentPage} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
            }
            finally
            {
                _inflightSearch.TryRemove(key, out _);
            }
        }

        VodSearchResult BuildSearchResult(
            VodSettings settings,
            string keyword,
            string needle,
            IReadOnlyList<VodSite> sites,
            string? yearToken,
            string? regionToken,
            string? genreToken,
            int currentPage,
            IReadOnlyList<SearchSiteOutcome> outcomesIn)
        {
            var outcomes = outcomesIn;
            if (VodAdultProtection.IsActive(settings))
            {
                outcomes = outcomes.Select(o => new SearchSiteOutcome(
                    o.Site, VodAdultContentFilter.Filter(o.Items, settings), o.Error, o.ElapsedMs, o.SubCategories)).ToList();
            }

            var statuses = outcomes
                .Select(o => new VodSearchStatus
                {
                    SiteId = o.Site.Id,
                    SiteName = o.Site.Name,
                    Ok = o.Error == null,
                    Count = o.Items.Count,
                    ElapsedMs = o.ElapsedMs,
                    Message = o.Error ?? string.Empty
                })
                .ToList();

            var merged = Merge(outcomes, needle);
            var filtered = ApplyFilters(merged, yearToken, regionToken, genreToken);
            var sorted = Sort(filtered, settings.Sort, needle).Take(EffectivePageLimit(settings, sites.Count)).ToList();
            var hasMore = currentPage < MaxPage && outcomes.Any(o => o.Error == null && o.Items.Count > 0);
            return new VodSearchResult
            {
                Keyword = keyword, Items = sorted, Statuses = statuses, HasMore = hasMore,
                QuerySignature = ComputeQuerySignature(settings, keyword, sites, yearToken, regionToken, genreToken, currentPage)
            };
        }

        void StoreSearch(string key, VodSearchResult result)
        {
            Store(key, result);
            if (result.Statuses.Any(s => s.Ok))
            {
                VodListDiskCache.Write(key, new VodListSnapshot
                {
                    Items = result.Items.ToList(),
                    Statuses = result.Statuses.ToList(),
                    HasMore = result.HasMore
                });
            }
        }

        /// <summary>
        /// Loads one site's latest releases for the idle dock (empty search box). Reuses the list
        /// endpoint through the provider's empty-keyword path, so no extra parsing code exists.
        /// </summary>
        public async Task<VodSearchResult> LoadLatestAsync(
            VodSettings settings,
            string? siteId,
            CancellationToken cancellationToken,
            int page = 1,
            string? yearToken = null,
            string? regionToken = null,
            string? genreToken = null)
        {
            var sites = settings?.GetAvailableSites() ?? (IReadOnlyList<VodSite>)Array.Empty<VodSite>();
            if (!string.IsNullOrEmpty(siteId))
                sites = sites.Where(s => string.Equals(s.Id, siteId, StringComparison.Ordinal)).ToList();
            var site = sites.FirstOrDefault(s => s.Primary) ?? sites.FirstOrDefault();
            if (site == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 载入主源最新跳过 siteId={siteId} page={page} reason=no-enabled-site");
                return new VodSearchResult();
            }

            var currentPage = Math.Max(1, page);
            var latestKey = "latest|" + BuildCacheKey(settings!, string.Empty, new[] { site }, false, yearToken, regionToken, genreToken, currentPage)
                            + "|" + (VodAdultProtection.IsActive(settings) ? "a" : "n");
            if (_listCache.TryGetValue(latestKey, out var cachedLatest) && !cachedLatest.Expired)
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 载入主源最新完成（内存缓存） site={site.Name} siteId={site.Id} page={currentPage} items={cachedLatest.Items.Count} hasMore={cachedLatest.HasMore}");
                return new VodSearchResult
                {
                    Items = VodAdultContentFilter.Filter(cachedLatest.Items, settings),
                    Statuses = cachedLatest.Statuses,
                    HasMore = cachedLatest.HasMore,
                    FromCache = true
                };
            }

            if (VodListDiskCache.TryRead(latestKey, out var snapshot) && snapshot != null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 载入主源最新完成（磁盘缓存，后台刷新） site={site.Name} siteId={site.Id} page={currentPage} items={snapshot.Items.Count} stale=true");
                ScheduleListRefresh(latestKey, () => RefreshLatestAsync(
                    settings!, site, currentPage, yearToken, regionToken, genreToken, latestKey, CancellationToken.None));
                return new VodSearchResult
                {
                    Items = VodAdultContentFilter.Filter(snapshot.Items, settings),
                    Statuses = snapshot.Statuses,
                    HasMore = snapshot.HasMore,
                    FromCache = true,
                    Stale = true
                };
            }

            return await RefreshLatestAsync(
                settings!, site, currentPage, yearToken, regionToken, genreToken, latestKey, cancellationToken).ConfigureAwait(false);
        }

        async Task<VodSearchResult> RefreshLatestAsync(
            VodSettings settings,
            VodSite site,
            int currentPage,
            string? yearToken,
            string? regionToken,
            string? genreToken,
            string latestKey,
            CancellationToken cancellationToken)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 3, 30)));
            var provider = _providerFactory(site.Format);
            if (provider == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 载入主源最新失败 site={site.Name} siteId={site.Id} page={currentPage} reason=unsupported-format format={site.Format}");
                return new VodSearchResult
                {
                    Statuses = new List<VodSearchStatus>
                    {
                        new() { SiteId = site.Id, SiteName = site.Name, Ok = false, Message = "rss sites are not supported yet" }
                    }
                };
            }

            var watch = Stopwatch.StartNew();
            try
            {
                if (IsCoolingDown(site))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 载入主源最新跳过 site={site.Name} siteId={site.Id} page={currentPage} reason=cooling-down elapsed={watch.ElapsedMilliseconds}ms");
                    return new VodSearchResult
                    {
                        Statuses = new List<VodSearchStatus>
                        {
                            new() { SiteId = site.Id, SiteName = site.Name, Ok = false, Message = "cooling down", ElapsedMs = watch.ElapsedMilliseconds }
                        }
                    };
                }
                var items = await provider.SearchAsync(site, string.Empty, currentPage, settings.TimeoutSeconds, cts.Token).ConfigureAwait(false);
                RecordSiteSuccess(site);
                items = VodAdultContentFilter.Filter(items, settings);
                var filtered = ApplyFilters(items, yearToken, regionToken, genreToken).ToList();
                var limited = filtered.Take(Math.Clamp(settings.PageSize, 10, 60)).ToList();
                var statuses = new List<VodSearchStatus>
                {
                    new() { SiteId = site.Id, SiteName = site.Name, Ok = true, Count = limited.Count, ElapsedMs = watch.ElapsedMilliseconds }
                };
                var hasMore = currentPage < MaxPage && limited.Count > 0;
                StoreList(latestKey, new ListCacheEntry(limited, statuses, null, hasMore, DateTime.UtcNow + ListCacheTtl));
                VodListDiskCache.Write(latestKey, new VodListSnapshot
                {
                    Items = limited.ToList(),
                    Statuses = statuses,
                    HasMore = hasMore
                });
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 载入主源最新完成 site={site.Name} siteId={site.Id} page={currentPage} items={limited.Count} hasMore={hasMore} elapsed={watch.ElapsedMilliseconds}ms");
                return new VodSearchResult
                {
                    Items = limited,
                    HasMore = hasMore,
                    Statuses = statuses
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (ex is TimeoutException or OperationCanceledException or System.Net.Http.HttpRequestException)
                    RecordSiteFailure(site);
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 载入主源最新失败 site={site.Name} siteId={site.Id} page={currentPage} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
                return new VodSearchResult
                {
                    Statuses = new List<VodSearchStatus>
                    {
                        new() { SiteId = site.Id, SiteName = site.Name, Ok = false, Message = ex.Message, ElapsedMs = watch.ElapsedMilliseconds }
                    }
                };
            }
        }

        static string SiteHealthKey(VodSite site) => site.Id + "|" + site.Api;

        sealed class SiteHealth
        {
            public int Failures;
            public DateTime RetryAfterUtc;
        }

        bool IsCoolingDown(VodSite site)
        {
            var key = SiteHealthKey(site);
            if (!_siteHealth.TryGetValue(key, out var health)) return false;
            lock (health)
            {
                if (health.RetryAfterUtc > DateTime.UtcNow) return true;
                if (health.RetryAfterUtc != DateTime.MinValue) _siteHealth.TryRemove(key, out _);
                return false;
            }
        }

        void RecordSiteSuccess(VodSite site)
        {
            if (_siteHealth.TryRemove(SiteHealthKey(site), out _))
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点恢复正常 site={site.Name} siteId={site.Id}");
        }

        void RecordSiteFailure(VodSite site)
        {
            var health = _siteHealth.GetOrAdd(SiteHealthKey(site), _ => new SiteHealth());
            lock (health)
            {
                health.Failures++;
                if (health.Failures >= SiteFailureThreshold)
                {
                    health.RetryAfterUtc = DateTime.UtcNow + SiteCooldown;
                    health.Failures = 0;
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点连续失败进入冷却 site={site.Name} siteId={site.Id} failures={SiteFailureThreshold} cooldown={SiteCooldown.TotalSeconds:0}s api={site.Api}");
                }
            }
        }

        async Task<SearchSiteOutcome> SearchSiteAsync(VodSite site, string keyword, int page, int timeoutSeconds, SemaphoreSlim gate, CancellationToken cancellationToken)
        {
            var watch = Stopwatch.StartNew();
            if (IsCoolingDown(site))
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "cooling down", watch.ElapsedMilliseconds);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var provider = _providerFactory(site.Format);
                if (provider == null)
                {
                    return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "rss sites are not supported yet", watch.ElapsedMilliseconds);
                }

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds + 1));
                var items = await provider.SearchAsync(site, keyword, page, timeoutSeconds, cts.Token).ConfigureAwait(false);
                RecordSiteSuccess(site);
                return new SearchSiteOutcome(site, items, null, watch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TimeoutException)
            {
                RecordSiteFailure(site);
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "timeout", watch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException)
            {
                RecordSiteFailure(site);
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "timeout", watch.ElapsedMilliseconds);
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                RecordSiteFailure(site);
                var status = ex.StatusCode.HasValue
                    ? ((int)ex.StatusCode.Value).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : ex.Message;
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "http " + status, watch.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "parse error: " + ex.Message, watch.ElapsedMilliseconds);
            }
            finally
            {
                gate.Release();
            }
        }

        /// <summary>
        /// Loads one canonical category page from every enabled site. Each site's own category list is
        /// cached for ten minutes and mapped onto the canonical bucket by name/parent name.
        /// </summary>
        public async Task<VodCategoryResult> LoadCategoryAsync(
            VodSettings settings,
            string categoryKey,
            int page,
            CancellationToken cancellationToken,
            string? secondaryKey = null,
            string? yearToken = null,
            string? regionToken = null,
            string? genreToken = null)
        {
            var canonical = VodCategoryCatalog.All.FirstOrDefault(c => string.Equals(c.Key, categoryKey, StringComparison.Ordinal))
                            ?? VodCategoryCatalog.All[0];
            var sites = settings?.GetAvailableSites() ?? (IReadOnlyList<VodSite>)Array.Empty<VodSite>();
            if (settings?.OnlyPrimary == true)
                sites = sites.Where(s => s.Primary).ToList();
            if (sites.Count == 0) return new VodCategoryResult();

            var currentPage = Math.Max(1, page);
            var categoryKeyCache = "category|" + canonical.Key + "|" + (secondaryKey ?? string.Empty) + "|"
                                   + BuildCacheKey(settings!, string.Empty, sites, false, yearToken, regionToken, genreToken, currentPage)
                                   + "|" + (VodAdultProtection.IsActive(settings) ? "a" : "n");
            if (_listCache.TryGetValue(categoryKeyCache, out var cachedCategory) && !cachedCategory.Expired)
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 分类加载完成（内存缓存） category={canonical.Key} secondary={secondaryKey} page={currentPage} items={cachedCategory.Items.Count} hasMore={cachedCategory.HasMore}");
                return new VodCategoryResult
                {
                    Items = VodAdultContentFilter.Filter(cachedCategory.Items, settings),
                    Statuses = cachedCategory.Statuses,
                    SubCategories = cachedCategory.SubCategories ?? Array.Empty<VodCategorySubOption>(),
                    HasMore = cachedCategory.HasMore
                };
            }

            if (VodListDiskCache.TryRead(categoryKeyCache, out var snapshot) && snapshot != null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 分类加载完成（磁盘缓存，后台刷新） category={canonical.Key} secondary={secondaryKey} page={currentPage} items={snapshot.Items.Count} stale=true");
                ScheduleListRefresh(categoryKeyCache, () => RefreshCategoryAsync(
                    settings!, canonical, sites, currentPage, secondaryKey, yearToken, regionToken, genreToken,
                    categoryKeyCache, VodAdultProtection.IsActive(settings), CancellationToken.None));
                var subCategories = VodAdultProtection.IsActive(settings)
                    ? snapshot.SubCategories.Where(s => !VodAdultContentFilter.IsAdultCategory(s.Name)).ToList()
                    : snapshot.SubCategories;
                return new VodCategoryResult
                {
                    Items = VodAdultContentFilter.Filter(snapshot.Items, settings),
                    Statuses = snapshot.Statuses,
                    SubCategories = subCategories,
                    HasMore = snapshot.HasMore,
                    Stale = true
                };
            }

            return await RefreshCategoryAsync(
                settings!, canonical, sites, currentPage, secondaryKey, yearToken, regionToken, genreToken,
                categoryKeyCache, VodAdultProtection.IsActive(settings), cancellationToken).ConfigureAwait(false);
        }

        async Task<VodCategoryResult> RefreshCategoryAsync(
            VodSettings settings,
            VodCategoryCatalog.Canonical canonical,
            IReadOnlyList<VodSite> sites,
            int currentPage,
            string? secondaryKey,
            string? yearToken,
            string? regionToken,
            string? genreToken,
            string categoryKeyCache,
            bool filterAdult,
            CancellationToken cancellationToken)
        {
            var watch = Stopwatch.StartNew();
            using var gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
            var timeout = Math.Clamp(settings.TimeoutSeconds, 3, 30);
            var tasks = sites.Select(site =>
                LoadCategorySiteAsync(site, canonical, currentPage, timeout, gate, cancellationToken, secondaryKey, filterAdult)).ToList();

            var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);
            if (VodAdultProtection.IsActive(settings))
            {
                outcomes = outcomes.Select(o => new SearchSiteOutcome(
                    o.Site, VodAdultContentFilter.Filter(o.Items, settings), o.Error, o.ElapsedMs, o.SubCategories)).ToArray();
            }
            var statuses = outcomes
                .Select(o => new VodSearchStatus
                {
                    SiteId = o.Site.Id,
                    SiteName = o.Site.Name,
                    Ok = o.Error == null,
                    Count = o.Items.Count,
                    ElapsedMs = o.ElapsedMs,
                    Message = o.Error ?? string.Empty
                })
                .ToList();

            var merged = Merge(outcomes, string.Empty);
            var filtered = ApplyFilters(merged, yearToken, regionToken, genreToken);
            var sorted = Sort(filtered, settings.Sort, string.Empty)
                .Take(EffectivePageLimit(settings, sites.Count))
                .ToList();
            var hasMore = currentPage < MaxPage && outcomes.Any(o => o.Error == null && o.Items.Count > 0);
            var subCategories = CollectSubCategories(outcomes);
            if (filterAdult)
                subCategories = subCategories.Where(s => !VodAdultContentFilter.IsAdultCategory(s.Name)).ToList();
            if (statuses.Any(status => status.Ok))
            {
                StoreList(categoryKeyCache, new ListCacheEntry(sorted, statuses, subCategories, hasMore, DateTime.UtcNow + ListCacheTtl));
                VodListDiskCache.Write(categoryKeyCache, new VodListSnapshot
                {
                    Items = sorted.ToList(),
                    Statuses = statuses,
                    SubCategories = subCategories.ToList(),
                    HasMore = hasMore
                });
            }
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 分类加载完成 category={canonical.Key} secondary={secondaryKey} page={currentPage} sites={sites.Count} items={sorted.Count} okSites={statuses.Count(s => s.Ok)} failedSites={statuses.Count(s => !s.Ok)} subCategories={subCategories.Count} hasMore={hasMore} elapsed={watch.ElapsedMilliseconds}ms");
            LogSiteStatuses("分类", string.Empty, currentPage, statuses);
            if (!statuses.Any(s => s.Ok))
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 分类加载无可用站点结果 category={canonical.Key} secondary={secondaryKey} page={currentPage} sites={sites.Count} elapsed={watch.ElapsedMilliseconds}ms");
            return new VodCategoryResult
            {
                Items = sorted,
                Statuses = statuses,
                SubCategories = subCategories,
                HasMore = hasMore
            };
        }

        async Task<SearchSiteOutcome> LoadCategorySiteAsync(
            VodSite site,
            VodCategoryCatalog.Canonical canonical,
            int page,
            int timeoutSeconds,
            SemaphoreSlim gate,
            CancellationToken cancellationToken,
            string? secondaryKey,
            bool filterAdult)
        {
            var watch = Stopwatch.StartNew();
            if (IsCoolingDown(site))
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "cooling down", watch.ElapsedMilliseconds);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var provider = _providerFactory(site.Format);
                if (provider == null)
                    return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "rss sites are not supported yet", watch.ElapsedMilliseconds);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds + 1));
                var categories = await GetSiteCategoriesAsync(site, provider, timeoutSeconds, cts.Token).ConfigureAwait(false);
                var byId = categories.Where(c => !string.IsNullOrEmpty(c.Id)).ToDictionary(c => c.Id, c => c.Name, StringComparer.Ordinal);
                var candidates = categories
                    .Where(c => string.Equals(ClassifyCategory(c, byId), canonical.Key, StringComparison.Ordinal))
                    .Where(c => !filterAdult || !VodAdultContentFilter.IsAdultCategory(c.Name))
                    .ToList();
                var subs = CollectSiteSubCategories(candidates);
                VodSiteCategory? matched;
                if (string.IsNullOrWhiteSpace(secondaryKey))
                {
                    matched = candidates
                        .OrderBy(c => VodCategoryCatalog.IsRootName(c.Name) ? 0 : 1)
                        .ThenBy(c => string.Equals(c.Name, canonical.Name, StringComparison.Ordinal) ? 0 : 1)
                        .ThenBy(c => c.Order)
                        .FirstOrDefault();
                }
                else
                {
                    matched = candidates
                        .Where(c => string.Equals(VodCategoryCatalog.SecondaryKey(c.Name), secondaryKey, StringComparison.Ordinal))
                        .OrderBy(c => string.IsNullOrEmpty(c.ParentId) ? 1 : 0)
                        .ThenBy(c => c.Order)
                        .FirstOrDefault();
                }
                if (matched == null)
                    return new SearchSiteOutcome(site, Array.Empty<VodItem>(), null, watch.ElapsedMilliseconds, subs);

                var items = await provider.LoadCategoryAsync(site, matched.Id, page, timeoutSeconds, cts.Token).ConfigureAwait(false);
                RecordSiteSuccess(site);
                return new SearchSiteOutcome(site, items, null, watch.ElapsedMilliseconds, subs);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TimeoutException)
            {
                RecordSiteFailure(site);
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "timeout", watch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException)
            {
                RecordSiteFailure(site);
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "timeout", watch.ElapsedMilliseconds);
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                RecordSiteFailure(site);
                var status = ex.StatusCode.HasValue
                    ? ((int)ex.StatusCode.Value).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : ex.Message;
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "http " + status, watch.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                return new SearchSiteOutcome(site, Array.Empty<VodItem>(), "category error: " + ex.Message, watch.ElapsedMilliseconds);
            }
            finally
            {
                gate.Release();
            }
        }

        static string ClassifyCategory(VodSiteCategory category, IReadOnlyDictionary<string, string> byId)
        {
            var key = VodCategoryCatalog.Classify(category.Name);
            if (key.Length > 0) return key;
            if (!string.IsNullOrEmpty(category.ParentId) && byId.TryGetValue(category.ParentId, out var parentName))
                return VodCategoryCatalog.Classify(parentName);
            return string.Empty;
        }

        static IReadOnlyList<VodCategorySubOption> CollectSiteSubCategories(IReadOnlyList<VodSiteCategory> candidates)
        {
            var result = new List<VodCategorySubOption>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var category in candidates.OrderBy(c => c.Order))
            {
                var name = (category.Name ?? string.Empty).Trim();
                if (VodCategoryCatalog.IsRootName(name)) continue;
                var key = VodCategoryCatalog.SecondaryKey(name);
                if (key.Length == 0 || !seen.Add(key)) continue;
                result.Add(new VodCategorySubOption { Key = key, Name = name });
            }
            return result;
        }

        static IReadOnlyList<VodCategorySubOption> CollectSubCategories(IReadOnlyList<SearchSiteOutcome> outcomes)
        {
            var keys = new List<string>();
            var stats = new Dictionary<string, (string Name, int Count, int Order)>(StringComparer.Ordinal);
            foreach (var outcome in outcomes)
            {
                foreach (var sub in outcome.SubCategories)
                {
                    if (!stats.TryGetValue(sub.Key, out var entry))
                    {
                        keys.Add(sub.Key);
                        stats[sub.Key] = (sub.Name, 1, keys.Count);
                    }
                    else
                    {
                        stats[sub.Key] = (entry.Name, entry.Count + 1, entry.Order);
                    }
                }
            }
            return stats
                .OrderByDescending(pair => pair.Value.Count)
                .ThenBy(pair => pair.Value.Order)
                .Select(pair => new VodCategorySubOption { Key = pair.Key, Name = pair.Value.Name })
                .ToList();
        }

        async Task<IReadOnlyList<VodSiteCategory>> GetSiteCategoriesAsync(
            VodSite site,
            IVodProvider provider,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            var key = site.Id + "|" + site.Api;
            if (_categoryCache.TryGetValue(key, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
                return cached.Categories;
            var categories = await provider.LoadCategoriesAsync(site, timeoutSeconds, cancellationToken).ConfigureAwait(false);
            _categoryCache[key] = new CategoryCacheEntry(categories, DateTime.UtcNow + CacheTtl);
            return categories;
        }

        static List<VodItem> Merge(IReadOnlyList<SearchSiteOutcome> outcomes, string needle)
        {
            var merged = new List<VodItem>();
            foreach (var group in outcomes
                         .SelectMany(o => o.Items)
                         .Where(item => item != null && !string.IsNullOrWhiteSpace(item.Title))
                         .GroupBy(item => item.MergeKey, StringComparer.Ordinal))
            {
                // One card per title: pick the best record per site and remember every site as a
                // switchable source. The primary site always becomes index 0 (the played source).
                var perSite = group
                    .GroupBy(item => item.SiteId, StringComparer.Ordinal)
                    .Select(g => g.OrderByDescending(item => item.UpdateTicks).First())
                    .OrderByDescending(item => item.IsPrimarySite)
                    .ThenBy(item => item.SiteOrder)
                    .ThenByDescending(item => item.UpdateTicks)
                    .ToList();

                var sources = perSite
                    .Select(item => new VodSourceRef
                    {
                        SiteId = item.SiteId,
                        SiteName = item.SiteName,
                        VodId = item.VodId,
                        DetailApiUrl = item.DetailApiUrl,
                        SiteOrder = item.SiteOrder,
                        IsPrimarySite = item.IsPrimarySite
                    })
                    .ToList();

                var best = perSite[0];

                // The played source is the primary site, but its list payload often lacks the poster
                // or the cast while a secondary site has them. Fill those holes from the first site
                // that actually carries the field instead of showing an empty card.
                var fallback = perSite
                    .Skip(1)
                    .FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Pic)
                                            || !string.IsNullOrWhiteSpace(item.Actor)
                                            || !string.IsNullOrWhiteSpace(item.Director));

                // Poster is a separate hole: the primary site's own poster always wins, and only when
                // it is missing do we borrow the first poster any other site actually carries (the
                // metadata fallback may have been picked for its cast and still has no poster).
                var posterFallback = string.IsNullOrWhiteSpace(best.Pic)
                    ? perSite.Skip(1).FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Pic))
                    : null;

                merged.Add(best.WithMerge(sources.Count, 0, Score(best.Title, needle), sources, fallback, posterFallback));
            }
            return merged;
        }

        static IEnumerable<VodItem> Sort(IEnumerable<VodItem> items, VodSortMode mode, string needle)
        {
            return mode == VodSortMode.Relevance
                ? items.OrderBy(item => item.MatchScore)
                    .ThenByDescending(item => item.IsPrimarySite)
                    .ThenBy(item => item.SiteOrder)
                    .ThenByDescending(item => item.UpdateTicks)
                    .ThenBy(item => item.Title, StringComparer.Ordinal)
                : items.OrderByDescending(item => item.UpdateTicks)
                    .ThenBy(item => item.MatchScore)
                    .ThenByDescending(item => item.IsPrimarySite)
                    .ThenBy(item => item.SiteOrder)
                    .ThenBy(item => item.Title, StringComparer.Ordinal);
        }

        static int Score(string title, string needle)
        {
            var normalized = VodText.Normalize(title);
            if (normalized.Length == 0) return 3;
            if (normalized == needle) return 0;
            if (normalized.StartsWith(needle, StringComparison.Ordinal)) return 1;
            if (normalized.Contains(needle, StringComparison.Ordinal)) return 2;
            return 3;
        }

        static int EffectivePageLimit(VodSettings settings, int siteCount)
        {
            var perSite = Math.Clamp(settings.PageSize, VodSettings.MinPageSize, VodSettings.MaxPageSize);
            return Math.Min(MaxMergedPageItems, perSite * Math.Max(1, siteCount));
        }

        static IEnumerable<VodItem> ApplyFilters(
            IEnumerable<VodItem> items,
            string? yearToken,
            string? regionToken,
            string? genreToken)
        {
            var oldest = DateTime.Now.Year - 5;
            return VodSearchFilter.Apply(items, yearToken, regionToken, genreToken, oldest);
        }

        static string BuildCacheKey(
            VodSettings settings,
            string needle,
            IReadOnlyList<VodSite> sites,
            bool primaryOnly,
            string? yearToken,
            string? regionToken,
            string? genreToken,
            int page)
        {
            var signature = string.Join(",", sites.Select(s => s.Id + ":" + s.Order + ":" + (s.Primary ? "1" : "0")));
            return needle + "|" + (primaryOnly ? "p" : "a") + "|" + (int)settings.Sort + "|" + settings.PageSize + "|"
                   + (yearToken ?? string.Empty) + "|" + (regionToken ?? string.Empty) + "|" + (genreToken ?? string.Empty)
                   + "|" + page + "|" + signature;
        }

        void Store(string key, VodSearchResult result)
        {
            if (_cache.Count >= MaxCacheEntries)
            {
                foreach (var pair in _cache)
                    if (pair.Value.Expired) _cache.TryRemove(pair.Key, out _);
            }
            _cache[key] = new CacheEntry(result.Items, result.Statuses, result.HasMore, DateTime.UtcNow + CacheTtl);
        }

        /// <summary>
        /// Loads the detail record for one merged source (used when the user switches site in the
        /// detail window). Returns null when the site is gone or no provider supports it.
        /// </summary>
        public async Task<VodItem?> LoadDetailAsync(VodSettings? settings, VodSourceRef source, CancellationToken cancellationToken)
        {
            if (settings == null || source == null || string.IsNullOrWhiteSpace(source.VodId))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 详情加载跳过 site={source?.SiteName} siteId={source?.SiteId} vodId={source?.VodId} reason=missing-arguments");
                return null;
            }
            var site = settings.Sites?.FirstOrDefault(s => string.Equals(s.Id, source.SiteId, StringComparison.Ordinal));
            if (site == null || !site.Enabled)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 详情加载跳过 site={source.SiteName} siteId={source.SiteId} vodId={source.VodId} reason={(site == null ? "site-missing" : "site-disabled")}");
                return null;
            }
            var provider = _providerFactory(site.Format);
            if (provider == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 详情加载跳过 site={site.Name} siteId={site.Id} vodId={source.VodId} reason=unsupported-format format={site.Format}");
                return null;
            }

            var timeout = Math.Clamp(settings.TimeoutSeconds, VodSettings.MinTimeoutSeconds, VodSettings.MaxTimeoutSeconds);
            var watch = Stopwatch.StartNew();
            try
            {
                var detail = await provider.LoadDetailAsync(site, source.VodId, timeout, cancellationToken).ConfigureAwait(false);
                if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(detail))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 详情因成人保护被拦截 site={site.Name} siteId={site.Id} vodId={source.VodId} title={detail?.Title} elapsed={watch.ElapsedMilliseconds}ms");
                    return null;
                }
                if (detail == null)
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 详情加载无结果 site={site.Name} siteId={site.Id} vodId={source.VodId} elapsed={watch.ElapsedMilliseconds}ms");
                else
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情加载成功 site={site.Name} siteId={site.Id} vodId={source.VodId} title={detail.Title} elapsed={watch.ElapsedMilliseconds}ms");
                return detail;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 详情加载超时 site={site.Name} siteId={site.Id} vodId={source.VodId} elapsed={watch.ElapsedMilliseconds}ms");
                return null;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 详情加载失败 site={site.Name} siteId={site.Id} vodId={source.VodId} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
                return null;
            }
        }
        void ScheduleListRefresh(string key, Func<Task> refresh)
        {
            if (!_refreshingLists.TryAdd(key, 0)) return;
            _ = Task.Run(async () =>
            {
                try { await refresh().ConfigureAwait(false); }
                catch (Exception ex)
                {
                    // Background refresh failures keep the old snapshot intact; the next visit retries.
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 列表后台刷新失败 key={key} error={ex.Message}");
                }
                finally { _refreshingLists.TryRemove(key, out _); }
            });
        }

        void StoreList(string key, ListCacheEntry entry)
        {
            if (_listCache.Count >= MaxListCacheEntries)
            {
                foreach (var pair in _listCache)
                    if (pair.Value.Expired) _listCache.TryRemove(pair.Key, out _);
                if (_listCache.Count >= MaxListCacheEntries)
                    foreach (var pair in _listCache.OrderBy(p => p.Value.ExpiresUtc).Take(MaxListCacheEntries / 4).ToList())
                        _listCache.TryRemove(pair.Key, out _);
            }
            _listCache[key] = entry;
        }

        /// <summary>Called when sites/settings change so a stale aggregate is not shown.</summary>
        public void ClearCache()
        {
            _cache.Clear();
            _categoryCache.Clear();
            _listCache.Clear();
            _siteHealth.Clear();
            // Disk snapshots are keyed by signature, so stale entries would already miss; still drop
            // them so protected/removed site content does not linger on disk.
            _ = Task.Run(() => VodListDiskCache.Clear());
            LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 聚合缓存已清空 action=clear-cache");
        }

        static void LogSiteStatuses(string action, string keyword, int page, IReadOnlyList<VodSearchStatus> statuses)
        {
            foreach (var status in statuses)
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点{action} site={status.SiteName} siteId={status.SiteId} keyword={keyword} page={page} ok={status.Ok} count={status.Count} elapsed={status.ElapsedMs}ms message={status.Message}");
        }

        sealed class ListCacheEntry
        {
            public ListCacheEntry(
                IReadOnlyList<VodItem> items,
                IReadOnlyList<VodSearchStatus> statuses,
                IReadOnlyList<VodCategorySubOption>? subCategories,
                bool hasMore,
                DateTime expiresUtc)
            {
                Items = items;
                Statuses = statuses;
                SubCategories = subCategories;
                HasMore = hasMore;
                ExpiresUtc = expiresUtc;
            }

            public IReadOnlyList<VodItem> Items { get; }
            public IReadOnlyList<VodSearchStatus> Statuses { get; }
            public IReadOnlyList<VodCategorySubOption>? SubCategories { get; }
            public bool HasMore { get; }
            public DateTime ExpiresUtc { get; }
            public bool Expired => DateTime.UtcNow >= ExpiresUtc;
        }

        sealed class CategoryCacheEntry
        {
            public CategoryCacheEntry(IReadOnlyList<VodSiteCategory> categories, DateTime expiresUtc)
            {
                Categories = categories;
                ExpiresUtc = expiresUtc;
            }

            public IReadOnlyList<VodSiteCategory> Categories { get; }
            public DateTime ExpiresUtc { get; }
        }

        sealed class CacheEntry
        {
            public CacheEntry(IReadOnlyList<VodItem> items, IReadOnlyList<VodSearchStatus> statuses, bool hasMore, DateTime expiresAt)
            {
                Items = items;
                Statuses = statuses;
                HasMore = hasMore;
                ExpiresAt = expiresAt;
            }

            public IReadOnlyList<VodItem> Items { get; }
            public IReadOnlyList<VodSearchStatus> Statuses { get; }
            public bool HasMore { get; }
            public DateTime ExpiresAt { get; }
            public bool Expired => DateTime.UtcNow >= ExpiresAt;
        }

        sealed class SearchSiteOutcome
        {
            public SearchSiteOutcome(
                VodSite site,
                IReadOnlyList<VodItem> items,
                string? error,
                long elapsedMs,
                IReadOnlyList<VodCategorySubOption>? subCategories = null)
            {
                Site = site;
                Items = items;
                Error = error;
                ElapsedMs = elapsedMs;
                SubCategories = subCategories ?? Array.Empty<VodCategorySubOption>();
            }

            public VodSite Site { get; }
            public IReadOnlyList<VodItem> Items { get; }
            public string? Error { get; }
            public long ElapsedMs { get; }
            public IReadOnlyList<VodCategorySubOption> SubCategories { get; }
        }
    }
}
