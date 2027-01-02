using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Services.Vod;

namespace LibmpvIptvClient.Services.WebRemote.VodWeb
{
    public sealed record VodWebReply(bool Ok, object? Data = null, string? Code = null);

    /// <summary>
    /// Authenticated business API behind the separate /vod page. It only reads the normal VOD
    /// settings and uses the existing aggregator/resolver, so configured sites, merging, extraction and
    /// resume data stay owned by the VOD subsystem rather than being duplicated in the remote.
    /// </summary>
    public sealed class VodWebController
    {
        static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        static readonly TimeSpan SessionTtl = TimeSpan.FromHours(2);
        static readonly TimeSpan KnownTtl = TimeSpan.FromMinutes(30);

        readonly Func<VodSettings?> _settingsProvider;
        readonly VodAggregator _aggregator;
        readonly VodPlaybackCoordinator _coordinator;
        readonly IVodDesktopHost _host;
        readonly VodPosterProxy _poster;
        readonly VodStreamProxy _stream;
        readonly VodResumeStore _resume;
        readonly VodSkipStore _skipStore;
        readonly VodFavoriteStore _favorites;
        readonly IDoubanClient _douban;
        readonly ConcurrentDictionary<string, WebSession> _sessions = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, KnownItem> _known = new(StringComparer.Ordinal);
        // Bounded concurrency instead of a single-slot gate: a slow search/ranking request must not
        // queue every later category switch or detail open behind it.
        readonly SemaphoreSlim _queryGate = new(4, 4);
        readonly SemaphoreSlim _playGate = new(1, 1);
        /// <summary>Striped locks protecting one list buffer while it appends aggregator pages.</summary>
        readonly SemaphoreSlim[] _bufferLocks = Enumerable.Range(0, 8).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
        readonly object _nowGate = new();
        readonly object _protectionGate = new();
        string _nowId = "";
        string _nowKey = "";
        bool _appliedAdultProtection;
        long _filterRevision;

        sealed class WebSession
        {
            public string Id = "";
            public VodItem Detail = new();
            public IReadOnlyList<VodSourceRef> Sources = Array.Empty<VodSourceRef>();
            public VodSourceRef Source = new();
            public int LineIndex;
            public int EpisodeIndex;
            public long Version;
            public DateTime TouchedUtc;
            public bool BrowserPlaying;
        }

        sealed record KnownItem(VodItem Item, DateTime ExpiresUtc);

        sealed record PagedFetchResult(
            IReadOnlyList<VodItem> Items,
            bool HasMore,
            IReadOnlyList<VodSearchStatus>? Statuses,
            IReadOnlyList<VodCategorySubOption>? SubCategories,
            bool FromCache,
            bool Stale = false,
            bool Partial = false,
            IReadOnlyList<string>? PendingSiteIds = null,
            string QuerySignature = "");

        /// <summary>
        /// Aggregated page buffer for one web list query. Aggregator pages are merged per-site pages
        /// (up to PageSize x sites), while the web shows exactly the configured "每页结果条数" per
        /// page, so pages are sliced from a continuous stream of aggregator pages instead of dropping
        /// items or capping the total. Kept in memory only and bounded by count.
        /// </summary>
        sealed class ListBuffer
        {
            public string Signature = "";
            public readonly List<VodItem> Items = new();
            public readonly HashSet<string> SeenKeys = new(StringComparer.Ordinal);
            public int NextAggregatorPage = 1;
            public bool Exhausted;
            public DateTime LastUsedUtc = DateTime.UtcNow;
            public IReadOnlyList<VodSearchStatus> Statuses = Array.Empty<VodSearchStatus>();
            public IReadOnlyList<VodCategorySubOption> SubCategories = Array.Empty<VodCategorySubOption>();
            public bool FromCache;
            public bool Stale;
            public bool Partial;
            public IReadOnlyList<string> PendingSiteIds = Array.Empty<string>();
            public string QuerySignature = "";
        }

        const int MaxListBuffers = 6;
        readonly ConcurrentDictionary<string, ListBuffer> _buffers = new(StringComparer.Ordinal);

        /// <summary>
        /// Scoped capability for browser-player progress reports. It carries the episode identity
        /// itself, so a report keeps working after the WebSocket session expires or another tab
        /// starts playing, and cannot be used to write progress for an unrelated title.
        /// </summary>
        sealed class ProgressToken
        {
            public VodItem Detail = new();
            public IReadOnlyList<VodSourceRef> Sources = Array.Empty<VodSourceRef>();
            public VodSourceRef Source = new();
            public int LineIndex;
            public int EpisodeIndex;
            public string InitialSrc = "";
            public string ProxySrc = "";
            public string SessionId = "";
            public int ResumeSeconds;
            public int Generation = 1;
            public DateTime ExpiresUtc;
            public object Sync = new();
            public double LastSeconds;
        }

        const int MaxProgressTokens = 128;
        static readonly TimeSpan ProgressTokenTtl = TimeSpan.FromHours(6);
        readonly ConcurrentDictionary<string, ProgressToken> _progressTokens = new(StringComparer.Ordinal);

        string IssueProgressToken(
            VodItem detail,
            int lineIndex,
            int episodeIndex,
            IReadOnlyList<VodSourceRef>? sources = null,
            VodSourceRef? source = null,
            string? initialSrc = null,
            string? sessionId = null,
            int resumeSeconds = 0)
        {
            if (detail == null) return "";
            PruneProgressTokens();
            var bytes = RandomNumberGenerator.GetBytes(18);
            var token = Convert.ToHexString(bytes).ToLowerInvariant();
            var src = initialSrc ?? "";
            _progressTokens[token] = new ProgressToken
            {
                Detail = detail,
                Sources = sources ?? detail.Sources,
                Source = source ?? new VodSourceRef
                {
                    SiteId = detail.SiteId, SiteName = detail.SiteName, VodId = detail.VodId,
                    DetailApiUrl = detail.DetailApiUrl, SiteOrder = detail.SiteOrder, IsPrimarySite = detail.IsPrimarySite
                },
                LineIndex = Math.Max(0, lineIndex),
                EpisodeIndex = Math.Max(0, episodeIndex),
                InitialSrc = src,
                ProxySrc = src.Length > 0 ? Stream.Issue(src) : "",
                SessionId = sessionId ?? "",
                ResumeSeconds = Math.Max(0, resumeSeconds),
                Generation = 1,
                ExpiresUtc = DateTime.UtcNow + ProgressTokenTtl
            };
            return token;
        }

        /// <summary>Returns the full browser-player state: sources, numbered lines, episodes and skip markers.</summary>
        public VodWebReply GetPlayerState(string? token)
        {
            if (string.IsNullOrWhiteSpace(token) || token!.Length > 96
                || !_progressTokens.TryGetValue(token, out var entry) || entry.ExpiresUtc <= DateTime.UtcNow)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 播放器状态查询失败 reason=progress_expired hasToken={!string.IsNullOrWhiteSpace(token)}");
                return Fail("progress_expired");
            }
            var settings = _settingsProvider();
            if (settings != null && VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(entry.Detail))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 播放器状态查询拒绝 reason=content_blocked title={entry.Detail.Title}");
                return Fail("content_blocked");
            }
            lock (entry.Sync)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 播放器状态查询 title={entry.Detail.Title} sourceId={entry.Source.SiteId} line={entry.LineIndex} episode={entry.EpisodeIndex}");
                return Ok(BuildPlayerState(entry, token!));
            }
        }

        object BuildPlayerState(ProgressToken entry, string token)
        {
            var groups = VodPlayUrlParser.Parse(entry.Detail.PlayUrl);
            var lineIndex = Math.Clamp(entry.LineIndex, 0, Math.Max(0, groups.Count - 1));
            var episodes = groups.Count > 0 ? groups[lineIndex].Episodes : (IReadOnlyList<VodEpisode>)Array.Empty<VodEpisode>();
            var episodeIndex = Math.Clamp(entry.EpisodeIndex, 0, Math.Max(0, episodes.Count - 1));
            var episodeName = episodes.Count > 0 && episodeIndex < episodes.Count
                ? (string.IsNullOrWhiteSpace(episodes[episodeIndex].Name) ? "第 " + (episodeIndex + 1) + " 集" : episodes[episodeIndex].Name)
                : "";
            var sources = entry.Sources.Count > 0 ? entry.Sources : entry.Detail.Sources;
            var skip = _skipStore.Find(entry.Detail.Title);
            return new
            {
                token,
                title = entry.Detail.Title,
                sourceId = entry.Source.SiteId,
                sourceName = entry.Source.SiteName,
                lineIndex,
                episodeIndex,
                episodeName,
                episodeCount = episodes.Count,
                lineCount = groups.Count,
                src = entry.InitialSrc,
                proxySrc = entry.ProxySrc,
                startSeconds = entry.ResumeSeconds,
                generation = entry.Generation,
                sources = sources.Select(s => new { siteId = s.SiteId, name = s.SiteName, primary = s.IsPrimarySite }).ToList(),
                lines = groups.Select((g, gi) => new
                {
                    index = gi,
                    name = "线路 " + (gi + 1),
                    episodes = g.Episodes.Select((e, ei) => new
                    {
                        index = ei,
                        name = string.IsNullOrWhiteSpace(e.Name) ? "第 " + (ei + 1) + " 集" : e.Name
                    }).ToList()
                }).ToList(),
                skip = new
                {
                    enabled = skip?.Enabled ?? false,
                    introSeconds = skip?.IntroSeconds ?? 0,
                    outroSeconds = skip?.OutroSeconds ?? 0
                }
            };
        }

        /// <summary>
        /// Switches source, line or episode for the browser player. Returns the new state plus the
        /// direct media URL (and a local proxy URL as a fallback for hotlink/CORS protected CDNs).
        /// </summary>
        public async Task<VodWebReply> SwitchPlayerAsync(string? token, string? siteId, int? lineIndex, int? episodeIndex, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(token) || token!.Length > 96
                || !_progressTokens.TryGetValue(token, out var entry) || entry.ExpiresUtc <= DateTime.UtcNow)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 切换播放源失败 reason=progress_expired hasToken={!string.IsNullOrWhiteSpace(token)}");
                return Fail("progress_expired");
            }
            var settings = _settingsProvider();
            if (!Available(settings))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 切换播放源失败 reason=vod_disabled title={entry.Detail.Title}");
                return Fail("vod_disabled");
            }
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(entry.Detail))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 切换播放源拒绝 reason=content_blocked title={entry.Detail.Title}");
                return Fail("content_blocked");
            }

            VodItem detail;
            VodSourceRef source;
            int line, episode;
            lock (entry.Sync)
            {
                source = entry.Source;
                if (!string.IsNullOrWhiteSpace(siteId) && !string.Equals(siteId, source.SiteId, StringComparison.Ordinal))
                {
                    var found = entry.Sources.FirstOrDefault(s => string.Equals(s.SiteId, siteId, StringComparison.Ordinal));
                    if (found == null) return Fail("source_unavailable");
                    source = found;
                }
                var currentGroups = VodPlayUrlParser.Parse(entry.Detail.PlayUrl);
                line = Math.Clamp(lineIndex ?? entry.LineIndex, 0, Math.Max(0, currentGroups.Count - 1));
                var eps = currentGroups.Count > 0 ? currentGroups[line].Episodes : (IReadOnlyList<VodEpisode>)Array.Empty<VodEpisode>();
                episode = Math.Clamp(episodeIndex ?? entry.EpisodeIndex, 0, Math.Max(0, eps.Count - 1));
                detail = entry.Detail;
            }

            if (!string.Equals(source.SiteId, entry.Source.SiteId, StringComparison.Ordinal))
            {
                var loaded = await _aggregator.LoadDetailAsync(settings!, source, ct).ConfigureAwait(false);
                if (loaded == null || string.IsNullOrWhiteSpace(loaded.PlayUrl))
                {
                    Diagnostics.Logger.Warn($"[WebRemote] 切换播放源失败 reason=source_failed siteId={source.SiteId} title={entry.Detail.Title}");
                    return Fail("source_failed");
                }
                detail = loaded;
                // Clamp to the new source's structure while keeping the episode number when possible.
                var newGroups = VodPlayUrlParser.Parse(detail.PlayUrl);
                line = Math.Clamp(line, 0, Math.Max(0, newGroups.Count - 1));
                var newEps = newGroups.Count > 0 ? newGroups[line].Episodes : (IReadOnlyList<VodEpisode>)Array.Empty<VodEpisode>();
                episode = Math.Clamp(episode, 0, Math.Max(0, newEps.Count - 1));
            }

            var request = new VodPlaybackRequest(detail, source, line, episode, false);
            var result = await _coordinator.ResolveEmbeddedAsync(request, ct).ConfigureAwait(false);
            if ((result.Outcome != VodPlayOutcome.Direct && result.Outcome != VodPlayOutcome.Extracted)
                || string.IsNullOrWhiteSpace(result.MediaUrl))
            {
                Diagnostics.Logger.Warn($"[WebRemote] 切换播放源解析失败 reason=resolve_failed siteId={source.SiteId} line={line} episode={episode} outcome={result.Outcome} title={entry.Detail.Title}");
                return Fail("resolve_failed");
            }

            string stateToken;
            lock (entry.Sync)
            {
                entry.Detail = result.Detail;
                entry.Source = source;
                entry.Sources = result.Detail.Sources.Count > 0 ? result.Detail.Sources : entry.Sources;
                entry.LineIndex = result.LineIndex;
                entry.EpisodeIndex = result.EpisodeIndex;
                entry.InitialSrc = result.MediaUrl!;
                entry.ProxySrc = Stream.Issue(result.MediaUrl!);
                entry.Generation++;
                entry.ExpiresUtc = DateTime.UtcNow + ProgressTokenTtl;
                stateToken = token!;
            }

            // Keep the remote detail session in sync when the player changes episode/line/source.
            if (!string.IsNullOrEmpty(entry.SessionId) && _sessions.TryGetValue(entry.SessionId, out var session))
            {
                lock (session)
                {
                    session.Detail = result.Detail;
                    session.Source = source;
                    session.LineIndex = result.LineIndex;
                    session.EpisodeIndex = result.EpisodeIndex;
                    session.BrowserPlaying = true;
                    session.TouchedUtc = DateTime.UtcNow;
                }
            }
            var previous = _resume.Find(result.Detail.Title);
            if (previous == null || previous.EpisodeIndex != result.EpisodeIndex)
                SavePlayback(result.Detail, result.LineIndex, result.EpisodeIndex, 0);

            Diagnostics.Logger.Debug($"[WebRemote] 已切换播放源 title={result.Detail.Title} siteId={source.SiteId} line={result.LineIndex} episode={result.EpisodeIndex} url={result.MediaUrl}");
            return Ok(new
            {
                src = result.MediaUrl,
                proxySrc = entry.ProxySrc,
                state = BuildPlayerState(entry, stateToken)
            });
        }

        /// <summary>Saves per-title skip markers from the browser player; shared with the desktop player.</summary>
        public VodWebReply SavePlayerSkip(string? token, bool enabled, int introSeconds, int outroSeconds)
        {
            if (string.IsNullOrWhiteSpace(token) || token!.Length > 96
                || !_progressTokens.TryGetValue(token, out var entry) || entry.ExpiresUtc <= DateTime.UtcNow)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 保存跳过片头片尾失败 reason=progress_expired enabled={enabled} intro={introSeconds} outro={outroSeconds}");
                return Fail("progress_expired");
            }
            if (introSeconds < 0 || introSeconds > 600 || outroSeconds < 0 || outroSeconds > 600)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 保存跳过片头片尾失败 reason=bad_skip title={entry.Detail.Title} enabled={enabled} intro={introSeconds} outro={outroSeconds}");
                return Fail("bad_skip");
            }
            if (outroSeconds > 0 && introSeconds >= outroSeconds)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 保存跳过片头片尾失败 reason=bad_skip_range title={entry.Detail.Title} intro={introSeconds} outro={outroSeconds}");
                return Fail("bad_skip");
            }
            var settings = _settingsProvider();
            if (settings != null && VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(entry.Detail))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 保存跳过片头片尾拒绝 reason=content_blocked title={entry.Detail.Title}");
                return Fail("content_blocked");
            }
            var title = entry.Detail.Title;
            if (string.IsNullOrWhiteSpace(title))
            {
                Diagnostics.Logger.Debug("[WebRemote] 保存跳过片头片尾失败 reason=bad_title");
                return Fail("bad_title");
            }
            _skipStore.Save(VodSkipStore.KeyFor(title), title, introSeconds, outroSeconds, enabled);
            Diagnostics.Logger.Debug($"[WebRemote] 已保存跳过片头片尾 title={title} enabled={enabled && (introSeconds > 0 || outroSeconds > 0)} intro={introSeconds} outro={outroSeconds}");
            return Ok(new
            {
                skip = new
                {
                    enabled = enabled && (introSeconds > 0 || outroSeconds > 0),
                    introSeconds,
                    outroSeconds
                }
            });
        }

        void PruneProgressTokens()
        {
            var now = DateTime.UtcNow;
            foreach (var pair in _progressTokens)
                if (pair.Value.ExpiresUtc <= now) _progressTokens.TryRemove(pair.Key, out _);
            if (_progressTokens.Count < MaxProgressTokens) return;
            foreach (var pair in _progressTokens.OrderBy(p => p.Value.ExpiresUtc).Take(16).ToList())
                _progressTokens.TryRemove(pair.Key, out _);
        }

        /// <summary>
        /// Persists browser-player progress. Called from the HTTP /vod/progress endpoint with the
        /// token issued by <see cref="PlayAsync"/>; returns the standard reply shape for logging.
        /// </summary>
        public VodWebReply SaveProgress(
            string? token,
            double seconds,
            double? duration,
            bool ended,
            int? episodeIndex = null,
            int? lineIndex = null,
            int? generation = null)
        {
            if (string.IsNullOrWhiteSpace(token) || token!.Length > 96
                || !_progressTokens.TryGetValue(token, out var entry) || entry.ExpiresUtc <= DateTime.UtcNow)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 保存播放进度失败 reason=progress_expired seconds={seconds} ended={ended}");
                return Fail("progress_expired");
            }
            if (!double.IsFinite(seconds))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 保存播放进度失败 reason=bad_position title={entry.Detail.Title} seconds={seconds}");
                return Fail("bad_position");
            }
            var settings = _settingsProvider();
            if (settings != null && VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(entry.Detail))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 保存播放进度拒绝 reason=content_blocked title={entry.Detail.Title}");
                return Fail("content_blocked");
            }

            int savedEpisode;
            int savedLine;
            double clamped;
            lock (entry.Sync)
            {
                if (generation.HasValue && generation.Value != entry.Generation) return Fail("stale_progress");
                if (episodeIndex.HasValue && episodeIndex.Value != entry.EpisodeIndex) return Fail("stale_progress");
                if (lineIndex.HasValue && lineIndex.Value != entry.LineIndex) return Fail("stale_progress");
                if (ended && duration.HasValue && double.IsFinite(duration.Value) && duration.Value > seconds)
                    seconds = duration.Value;
                clamped = Math.Clamp(seconds, 0, 7 * 24 * 3600);
                entry.LastSeconds = clamped;
                entry.ExpiresUtc = DateTime.UtcNow + ProgressTokenTtl;
                savedEpisode = entry.EpisodeIndex;
                savedLine = entry.LineIndex;
            }
            SavePlayback(entry.Detail, savedLine, savedEpisode, clamped);
            Diagnostics.Logger.Debug($"[WebRemote] 已保存播放进度 title={entry.Detail.Title} line={savedLine} episode={savedEpisode} seconds={clamped} ended={ended}");
            return Ok(new { saved = true, seconds = clamped, ended });
        }

        /// <summary>Lightweight skip-state query used by the web player's periodic sync.</summary>
        public VodWebReply GetPlayerSkip(string? token)
        {
            if (string.IsNullOrWhiteSpace(token) || token!.Length > 96
                || !_progressTokens.TryGetValue(token, out var entry) || entry.ExpiresUtc <= DateTime.UtcNow)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 查询跳过片头片尾失败 reason=progress_expired hasToken={!string.IsNullOrWhiteSpace(token)}");
                return Fail("progress_expired");
            }
            var settings = _settingsProvider();
            if (settings != null && VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(entry.Detail))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 查询跳过片头片尾拒绝 reason=content_blocked title={entry.Detail.Title}");
                return Fail("content_blocked");
            }
            var skip = _skipStore.Find(entry.Detail.Title);
            Diagnostics.Logger.Debug($"[WebRemote] 查询跳过片头片尾 title={entry.Detail.Title} enabled={skip?.Enabled ?? false} intro={skip?.IntroSeconds ?? 0} outro={skip?.OutroSeconds ?? 0}");
            return Ok(new
            {
                skip = new
                {
                    enabled = skip?.Enabled ?? false,
                    introSeconds = skip?.IntroSeconds ?? 0,
                    outroSeconds = skip?.OutroSeconds ?? 0
                }
            });
        }

        /// <summary>Carries live player tokens across a server/controller re-initialization.</summary>
        internal void ImportTokensFrom(VodWebController? old)
        {
            if (old == null) return;
            var now = DateTime.UtcNow;
            var imported = 0;
            foreach (var pair in old._progressTokens)
            {
                if (pair.Value.ExpiresUtc <= now) continue;
                _progressTokens[pair.Key] = pair.Value;
                imported++;
            }
            Diagnostics.Logger.Debug($"[WebRemote] 已迁移播放器令牌 count={imported}");
        }

        public VodWebController(
            Func<VodSettings?> settingsProvider,
            VodAggregator? aggregator = null,
            VodPlaybackCoordinator? coordinator = null,
            IVodDesktopHost? host = null,
            VodPosterProxy? poster = null,
            VodResumeStore? resumeStore = null,
            VodFavoriteStore? favoritesStore = null,
            IDoubanClient? douban = null,
            VodStreamProxy? stream = null,
            VodSkipStore? skipStore = null)
        {
            _settingsProvider = settingsProvider ?? (() => AppSettings.Current?.Vod);
            _aggregator = aggregator ?? VodAggregator.Instance;
            _resume = resumeStore ?? new VodResumeStore();
            _favorites = favoritesStore ?? new VodFavoriteStore();
            _coordinator = coordinator ?? new VodPlaybackCoordinator(_aggregator, _resume, _settingsProvider);
            _host = host ?? new InactiveDesktopHost();
            _poster = poster ?? new VodPosterProxy();
            _stream = stream ?? new VodStreamProxy();
            _skipStore = skipStore ?? new VodSkipStore();
            _douban = douban ?? DoubanClient.Instance;
            _aggregator.SearchPatched += OnAggregatorSearchPatched;
            Diagnostics.Logger.Debug("[WebRemote] VOD Web 控制器已初始化");
        }

        /// <summary>Local HLS relay used by the browser player.</summary>
        public VodStreamProxy Stream => _stream;

        /// <summary>Raised on a background thread with a payload to broadcast to connected web clients.</summary>
        public event Action<object>? PushEvent;

        void OnAggregatorSearchPatched(VodSearchPatch patch)
        {
            try
            {
                var settings = _settingsProvider();
                if (settings == null || !Available(settings)) return;
                var items = patch.Result?.Items ?? Array.Empty<VodItem>();
                if (VodAdultProtection.IsActive(settings))
                    items = VodAdultContentFilter.Filter(items, settings);
                var data = new
                {
                    queryKey = patch.QueryKey,
                    keyword = patch.Keyword,
                    items = items.Select(MapCard).ToList(),
                    statuses = MapStatuses(patch.Result?.Statuses),
                    hasMore = patch.Result?.HasMore ?? false
                };
                Diagnostics.Logger.Debug($"[WebRemote] VOD 搜索补丁推送 keywordChars={patch.Keyword?.Length ?? 0} items={items.Count} hasMore={patch.Result?.HasMore ?? false}");
                PushEvent?.Invoke(data);
            }
            catch (Exception ex)
            {
                // A failed push must never affect the search that produced the patch.
                Diagnostics.Logger.Debug($"[WebRemote] VOD 搜索补丁推送失败 error={ex.GetType().Name}: {ex.Message}");
            }
        }

        public VodPosterProxy Poster => _poster;

        /// <summary>Called after settings are saved; removes protected data and stops a protected desktop stream immediately.</summary>
        public void RefreshProtection()
        {
            Diagnostics.Logger.Debug("[WebRemote] 刷新 VOD 内容保护设置");
            _buffers.Clear();
            SyncAdultProtection();
        }

        void SyncAdultProtection()
        {
            var active = VodAdultProtection.IsActive(_settingsProvider());
            bool checkHost = false;
            lock (_protectionGate)
            {
                if (active == _appliedAdultProtection) return;
                _appliedAdultProtection = active;
                _filterRevision++;
                _buffers.Clear();
                _aggregator.ClearCache();
                Diagnostics.Logger.Info($"[WebRemote] VOD 内容保护状态变更 active={active} filterRevision={_filterRevision}");
                if (!active) return;
                var removedKnown = 0;
                var removedSessions = 0;
                foreach (var pair in _known)
                    if (VodAdultContentFilter.IsAdult(pair.Value.Item) && _known.TryRemove(pair.Key, out _)) removedKnown++;
                foreach (var pair in _sessions)
                    if (VodAdultContentFilter.IsAdult(pair.Value.Detail) && _sessions.TryRemove(pair.Key, out _)) removedSessions++;
                Diagnostics.Logger.Debug($"[WebRemote] VOD 内容保护已清理缓存 removedKnown={removedKnown} removedSessions={removedSessions}");
                checkHost = true;
            }

            // Marshal to the UI thread only after releasing _protectionGate. The UI thread itself calls
            // RefreshProtection() while saving settings, so holding the lock across Dispatcher.Invoke
            // deadlocks the app (and every remote command that needs the dispatcher) permanently.
            if (!checkHost) return;
            try
            {
                var context = _host.GetContext();
                if (context != null && VodAdultContentFilter.IsAdult(context.Detail)) _host.Stop();
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[WebRemote] VOD 内容保护停止桌面播放失败 error={ex.GetType().Name}: {ex.Message}");
            }
        }

        public async Task<VodWebReply> HandleAsync(JsonElement json, CancellationToken ct)
        {
            var action = ReadString(json, "action", 64);
            Diagnostics.Logger.Debug($"[WebRemote] VOD 请求 action={action}");
            if (!action.StartsWith("vod", StringComparison.Ordinal))
            {
                Diagnostics.Logger.Debug($"[WebRemote] VOD 请求拒绝 action={action} reason=unknown_action");
                return Fail("unknown_action");
            }
            try
            {
                SyncAdultProtection();
                VodWebReply reply;
                switch (action)
                {
                    case "vodConfig": reply = Config(); break;
                    case "vodCatalog": reply = Catalog(); break;
                    case "vodHome": reply = await HomeAsync(json, ct).ConfigureAwait(false); break;
                    case "vodSearch": reply = await SearchAsync(json, ct).ConfigureAwait(false); break;
                    case "vodCategory": reply = await CategoryAsync(json, ct).ConfigureAwait(false); break;
                    case "vodRank": reply = await RankAsync(json, ct).ConfigureAwait(false); break;
                    case "vodLibrary": reply = Library(); break;
                    case "vodFavorite": reply = ToggleFavorite(json); break;
                    case "vodRemoveHistory": reply = RemoveHistory(json); break;
                    case "vodProgress": reply = SaveBrowserProgress(json); break;
                    case "vodOpen": reply = await OpenAsync(json, ct).ConfigureAwait(false); break;
                    case "vodSource": reply = await SwitchSourceAsync(json, ct).ConfigureAwait(false); break;
                    case "vodSourceTest": reply = await TestSourceAsync(json, ct).ConfigureAwait(false); break;
                    case "vodPlay": reply = await PlayAsync(json, ct).ConfigureAwait(false); break;
                    case "vodState": reply = State(); break;
                    case "vodPause": reply = Control(() => _host.Pause()); break;
                    case "vodResume": reply = Control(() => _host.Resume()); break;
                    case "vodStop": reply = Control(() => _host.Stop()); break;
                    case "vodFullscreen": reply = Control(() => _host.ToggleFullscreen()); break;
                    case "vodVolume": reply = Volume(json); break;
                    case "vodMute": reply = Control(() => _host.ToggleMute()); break;
                    case "vodStep": reply = await StepAsync(json, ct).ConfigureAwait(false); break;
                    case "vodSeek": reply = Seek(json); break;
                    default: reply = Fail("unknown_action"); break;
                }
                Diagnostics.Logger.Debug($"[WebRemote] VOD 请求完成 action={action} ok={reply.Ok} code={reply.Code ?? "ok"}");
                return reply;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[WebRemote] VOD 请求异常 action={action} error={ex.GetType().Name}: {ex.Message}");
                return Fail("internal_error");
            }
        }

        VodWebReply Config()
        {
            var settings = _settingsProvider();
            if (Available(settings)) _ = VodHttpClient.WarmupAsync(settings);
            string? reason = settings == null || !settings.Enabled ? "disabled"
                : !settings.HasLegalConsent ? "consent"
                : settings.GetAvailableSites().Count == 0 ? "sites"
                : null;
            if (reason != null)
                Diagnostics.Logger.Debug($"[WebRemote] VOD 配置查询 enabled=false reason={reason}");
            return Ok(new
            {
                enabled = reason == null,
                reason,
                primarySiteId = settings?.GetAvailableSites().FirstOrDefault(s => s.Primary)?.Id
                    ?? settings?.GetAvailableSites().FirstOrDefault()?.Id ?? "",
                adultFilterEnabled = VodAdultProtection.IsActive(settings)
            });
        }

        VodWebReply Catalog()
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            _ = VodHttpClient.WarmupAsync(settings);
            var categories = VodCategoryCatalog.All.Select(c => new { key = c.Key, name = c.Name }).ToList();
            var rankings = DoubanRankingCatalog.All.Select(r => new { key = r.Key, name = r.FallbackName, badge = r.Badge }).ToList();
            var filters = new
            {
                years = VodFilterCatalog.BuildYears(DateTime.Now.Year).Select(y => new { key = y.Key, name = y.FallbackName }).ToList(),
                regions = new[] { new { key = "", name = "全部" } }
                    .Concat(VodFilterCatalog.Regions.Select(r => new { key = r.Key, name = r.FallbackName })).ToList(),
                genres = new[] { new { key = "", name = "全部" } }
                    .Concat(VodFilterCatalog.Genres.Select(g => new { key = g.Key, name = g.FallbackName })).ToList()
            };
            var sources = settings!.GetAvailableSites().Select(s => new
            {
                id = s.Id,
                name = string.IsNullOrWhiteSpace(s.Name) ? DisplayHost(s.Api) : s.Name,
                primary = s.Primary
            }).ToList();
            return Ok(new { categories, rankings, filters, sources });
        }

        async Task<VodWebReply> HomeAsync(JsonElement json, CancellationToken ct)
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            await _queryGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var siteId = ReadString(json, "siteId", 128);
                var available = settings!.GetAvailableSites();
                if (siteId.Length == 0)
                    siteId = (available.FirstOrDefault(s => s.Primary) ?? available.FirstOrDefault())?.Id ?? "";
                else if (available.All(s => !string.Equals(s.Id, siteId, StringComparison.Ordinal)))
                    return Fail("source_unavailable");
                var page = Math.Clamp(ReadInt(json, "page", 1), 1, VodAggregator.MaxPage);
                var year = ReadYearToken(json);
                var region = ReadRegionToken(json);
                var genre = ReadGenreToken(json);
                var pageSize = settings!.EffectivePageSize;
                var key = string.Join("|", "home", siteId, year, region, genre);
                async Task<PagedFetchResult> Fetch(VodSettings paged, int p, CancellationToken token)
                {
                    var result = await _aggregator
                        .LoadLatestAsync(paged, siteId.Length == 0 ? null : siteId, token, p, year, region, genre)
                        .ConfigureAwait(false);
                    return new PagedFetchResult(result.Items, result.HasMore, result.Statuses, null, result.FromCache, result.Stale);
                }
                var (items, statuses, _, hasMore) = await GetPagedItemsAsync(
                    key, BufferSignature(settings), page, pageSize, PagedSettings(settings, pageSize), Fetch, ct).ConfigureAwait(false);
                _buffers.TryGetValue(key, out var buffer);
                Diagnostics.Logger.Debug($"[WebRemote] VOD 首页加载 siteId={siteId} page={page} items={items.Count} hasMore={hasMore} fromCache={buffer?.FromCache ?? false} stale={buffer?.Stale ?? false}");
                return Ok(new
                {
                    items = items.Select(MapCard).ToList(),
                    statuses = MapStatuses(statuses),
                    hasMore,
                    fromCache = buffer?.FromCache ?? false,
                    stale = buffer?.Stale ?? false,
                    page,
                    pageSize
                });
            }
            finally { _queryGate.Release(); }
        }

        async Task<VodWebReply> SearchAsync(JsonElement json, CancellationToken ct)
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            var q = ReadString(json, "q", 80);
            if (q.Length == 0) return Fail("empty_query");
            var requestedSites = ReadStringArray(json, "siteIds", 24);
            List<string>? siteIds = null;
            if (requestedSites is { Count: > 0 })
            {
                var enabled = settings!.GetAvailableSites().Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
                siteIds = requestedSites.Where(enabled.Contains).Distinct(StringComparer.Ordinal).ToList();
                if (siteIds.Count == 0) return Fail("source_unavailable");
            }
            var page = Math.Clamp(ReadInt(json, "page", 1), 1, VodAggregator.MaxPage);
            var year = ReadYearToken(json);
            var region = ReadRegionToken(json);
            var genre = ReadGenreToken(json);
            Diagnostics.Logger.Debug($"[WebRemote] VOD 搜索 keywordChars={q.Length} siteIds={(siteIds == null ? "" : string.Join(",", siteIds))} page={page} year={year} region={region} genre={genre}");
            await _queryGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var pageSize = settings!.EffectivePageSize;
                var onlyPrimary = settings.OnlyPrimary;
                var key = string.Join("|", "search", q, siteIds == null ? "" : string.Join(",", siteIds), year, region, genre);
                async Task<PagedFetchResult> Fetch(VodSettings paged, int p, CancellationToken token)
                {
                    var result = await _aggregator
                        .SearchAsync(paged, q, onlyPrimary, token, siteIds, year, p, region, genre, softDeadline: TimeSpan.FromSeconds(2))
                        .ConfigureAwait(false);
                    return new PagedFetchResult(result.Items, result.HasMore, result.Statuses, null, result.FromCache,
                        result.Stale, result.IsPartial, result.PendingSiteIds, result.QuerySignature);
                }
                var (items, statuses, _, hasMore) = await GetPagedItemsAsync(
                    key, BufferSignature(settings), page, pageSize, PagedSettings(settings, pageSize), Fetch, ct).ConfigureAwait(false);
                var fromCache = _buffers.TryGetValue(key, out var buffer) && buffer.FromCache;
                var stale = buffer?.Stale ?? false;
                var pendingSiteIds = buffer?.PendingSiteIds ?? Array.Empty<string>();
                var queryKey = buffer?.QuerySignature ?? string.Empty;
                Diagnostics.Logger.Debug($"[WebRemote] VOD 搜索完成 keywordChars={q.Length} page={page} items={items.Count} hasMore={hasMore} fromCache={fromCache} stale={stale} pendingSites={pendingSiteIds.Count}");
                return Ok(new
                {
                    keyword = q,
                    items = items.Select(MapCard).ToList(),
                    statuses = MapStatuses(statuses),
                    hasMore,
                    fromCache,
                    stale,
                    pendingSiteIds,
                    queryKey,
                    page,
                    pageSize
                });
            }
            finally { _queryGate.Release(); }
        }

        async Task<VodWebReply> CategoryAsync(JsonElement json, CancellationToken ct)
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            var key = ReadString(json, "key", 32);
            var canonical = VodCategoryCatalog.All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.Ordinal));
            if (canonical == null) return Fail("unknown_category");
            var secondary = ReadString(json, "secondaryKey", 80);
            var page = Math.Clamp(ReadInt(json, "page", 1), 1, VodAggregator.MaxPage);
            var year = ReadYearToken(json);
            var region = ReadRegionToken(json);
            var genre = ReadGenreToken(json);
            await _queryGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var pageSize = settings!.EffectivePageSize;
                var secondaryKey = secondary.Length == 0 ? null : secondary;
                var bufferKey = string.Join("|", "category", canonical.Key, secondaryKey ?? "", year, region, genre);
                async Task<PagedFetchResult> Fetch(VodSettings paged, int p, CancellationToken token)
                {
                    var result = await _aggregator
                        .LoadCategoryAsync(paged, canonical.Key, p, token, secondaryKey, year, region, genre)
                        .ConfigureAwait(false);
                    return new PagedFetchResult(result.Items, result.HasMore, result.Statuses, result.SubCategories, false, result.Stale);
                }
                var (items, statuses, subCategories, hasMore) = await GetPagedItemsAsync(
                    bufferKey, BufferSignature(settings), page, pageSize, PagedSettings(settings, pageSize), Fetch, ct).ConfigureAwait(false);
                _buffers.TryGetValue(bufferKey, out var buffer);
                Diagnostics.Logger.Debug($"[WebRemote] VOD 分类加载 key={canonical.Key} secondaryKey={secondaryKey ?? ""} page={page} items={items.Count} hasMore={hasMore} fromCache={buffer?.FromCache ?? false} stale={buffer?.Stale ?? false}");
                return Ok(new
                {
                    key = canonical.Key,
                    items = items.Select(MapCard).ToList(),
                    statuses = MapStatuses(statuses),
                    subCategories = subCategories.Select(s => new { key = s.Key, name = s.Name }).ToList(),
                    hasMore,
                    fromCache = buffer?.FromCache ?? false,
                    stale = buffer?.Stale ?? false,
                    page,
                    pageSize
                });
            }
            finally { _queryGate.Release(); }
        }

        async Task<VodWebReply> RankAsync(JsonElement json, CancellationToken ct)
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            var rankingId = ReadString(json, "rankingId", 64);
            if (rankingId.Length == 0) rankingId = DoubanRankingCatalog.Default.Key;
            var ranking = DoubanRankingCatalog.Find(rankingId);
            if (ranking == null) return Fail("unknown_ranking");
            var pageSize = settings!.EffectivePageSize;
            var page = Math.Clamp(ReadInt(json, "page", 1), 1, VodAggregator.MaxPage);
            await _queryGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var subjects = await _douban.LoadRankingAsync(
                    settings!, ranking.Key, (page - 1) * pageSize, pageSize, Math.Min(settings!.TimeoutSeconds, 8), ct).ConfigureAwait(false);
                var items = subjects.Select(subject =>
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
                        TypeName = subject.Type,
                        CategoryName = ranking.FallbackName,
                        Pic = subject.Poster,
                        Remarks = subject.Rank > 0 ? "No." + subject.Rank : "",
                        Area = subject.Area,
                        Actor = subject.Actors,
                        Director = subject.Directors,
                        Description = subject.Summary
                    };
                    if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(item)) return null;
                    return new
                    {
                        id = Remember(item),
                        title = subject.Title,
                        // Route ranking artwork through the same Douban image proxy the desktop app uses.
                        poster = _poster.Issue(DoubanProxyResolver.ResolveImageUrl(subject.Poster, settings)),
                        year = subject.Year,
                        typeName = subject.Type,
                        rating = subject.Rating,
                        rank = subject.Rank,
                        remarks = subject.Rank > 0 ? "No." + subject.Rank : "",
                        genres = subject.Genres,
                        area = subject.Area
                    };
                }).Where(x => x != null).ToList();
                var hasMore = subjects.Count >= pageSize
                    && (ranking.MaxItems == null || page * pageSize < ranking.MaxItems);
                Diagnostics.Logger.Debug($"[WebRemote] VOD 榜单加载 rankingId={ranking.Key} page={page} items={items.Count} hasMore={hasMore}");
                return Ok(new
                {
                    rankingId = ranking.Key,
                    rankingName = ranking.FallbackName,
                    badge = ranking.Badge,
                    items,
                    page,
                    pageSize,
                    hasMore
                });
            }
            finally { _queryGate.Release(); }
        }

        VodWebReply Library()
        {
            var settings = _settingsProvider();
            var history = _resume.All().Select(entry =>
            {
                var item = HistoryItem(entry);
                if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(item)) return null;
                return new
                {
                    id = Remember(item),
                    title = entry.Title,
                    poster = _poster.Issue(entry.PosterUrl),
                    year = entry.Year,
                    typeName = entry.TypeName,
                    remarks = entry.Remarks,
                    siteName = entry.SiteName,
                    lineIndex = entry.LineIndex,
                    episodeIndex = entry.EpisodeIndex,
                    seconds = entry.Seconds,
                    updatedAt = entry.UpdatedAt
                };
            }).Where(x => x != null).ToList();
            var favorites = _favorites.All().Select(VodFavoriteStore.ToItem)
                .Where(item => !VodAdultProtection.IsActive(settings) || !VodAdultContentFilter.IsAdult(item))
                .Select(MapCard).ToList();
            Diagnostics.Logger.Debug($"[WebRemote] VOD 媒体库加载 history={history.Count} favorites={favorites.Count}");
            return Ok(new { history, favorites });
        }

        static VodItem HistoryItem(VodResumeEntry entry) => new()
        {
            SiteId = entry.SiteId,
            SiteName = entry.SiteName,
            SiteOrder = 0,
            IsPrimarySite = false,
            Format = VodSiteFormat.Json,
            VodId = entry.VodId,
            DetailApiUrl = entry.DetailApiUrl,
            Title = entry.Title,
            Year = entry.Year,
            TypeName = entry.TypeName,
            CategoryName = entry.CategoryName,
            Remarks = entry.Remarks,
            Description = entry.Description,
            Pic = entry.PosterUrl
        };

        VodWebReply ToggleFavorite(JsonElement json)
        {
            var id = ReadString(json, "id", 96);
            if (!_known.TryGetValue(id, out var known) || known.ExpiresUtc <= DateTime.UtcNow) return Fail("item_expired");
            if (VodAdultProtection.IsActive(_settingsProvider()) && VodAdultContentFilter.IsAdult(known.Item)) return Fail("content_blocked");
            var wasFavorite = _favorites.IsFavorite(known.Item.Title);
            var changed = wasFavorite ? _favorites.Remove(known.Item.Title) : _favorites.Add(known.Item);
            if (!changed)
            {
                Diagnostics.Logger.Warn($"[WebRemote] VOD 收藏操作失败 title={known.Item.Title} action={(wasFavorite ? "remove" : "add")}");
                return Fail("favorite_failed");
            }
            Diagnostics.Logger.Debug($"[WebRemote] VOD 收藏操作成功 title={known.Item.Title} action={(wasFavorite ? "remove" : "add")} favorite={!wasFavorite}");
            return Ok(new { favorite = !wasFavorite, title = known.Item.Title });
        }

        VodWebReply RemoveHistory(JsonElement json)
        {
            var title = ReadString(json, "title", 200);
            if (title.Length == 0)
            {
                Diagnostics.Logger.Debug("[WebRemote] VOD 删除历史失败 reason=bad_title");
                return Fail("bad_title");
            }
            _resume.Clear(title);
            Diagnostics.Logger.Debug($"[WebRemote] VOD 已删除历史记录 title={title}");
            return Ok(new { removed = true });
        }

        void SavePlayback(VodItem detail, int lineIndex, int episodeIndex, double seconds)
        {
            _resume.Save(detail.Title, detail.SiteId, detail.SiteName, detail.VodId, detail.DetailApiUrl,
                lineIndex, episodeIndex, seconds,
                VodText.ResolveUrl(detail.Pic, detail.DetailApiUrl),
                detail.Year, detail.TypeName, detail.Remarks, detail.Description, detail.CategoryName);
        }

        VodWebReply SaveBrowserProgress(JsonElement json)
        {
            var sid = ReadString(json, "sessionId", 96);
            if (!_sessions.TryGetValue(sid, out var session) || session.TouchedUtc < DateTime.UtcNow - SessionTtl) return Fail("session_expired");
            if (!json.TryGetProperty("seconds", out var raw) || raw.ValueKind != JsonValueKind.Number
                || !raw.TryGetDouble(out var seconds) || !double.IsFinite(seconds)) return Fail("bad_position");
            VodItem detail;
            int line, episode;
            lock (session)
            {
                if (!session.BrowserPlaying) return Fail("browser_inactive");
                detail = session.Detail;
                line = session.LineIndex;
                episode = session.EpisodeIndex;
                session.TouchedUtc = DateTime.UtcNow;
            }
            if (VodAdultProtection.IsActive(_settingsProvider()) && VodAdultContentFilter.IsAdult(detail)) return Fail("content_blocked");
            SavePlayback(detail, line, episode, Math.Clamp(seconds, 0, 7 * 24 * 3600));
            Diagnostics.Logger.Debug($"[WebRemote] VOD 浏览器播放进度已保存 title={detail.Title} line={line} episode={episode} seconds={seconds}");
            return Ok(new { saved = true });
        }

        async Task<VodWebReply> OpenAsync(JsonElement json, CancellationToken ct)
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            var id = ReadString(json, "id", 96);
            if (!_known.TryGetValue(id, out var known) || known.ExpiresUtc <= DateTime.UtcNow) return Fail("item_expired");
            var item = known.Item;
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(item)) return Fail("content_blocked");
            if (DoubanRankingCatalog.IsRankingKey(item.SiteId))
                return Fail("detail_failed"); // Ranking entries are discovery-only; search leads to playable items.
            var source = new VodSourceRef
            {
                SiteId = item.SiteId, SiteName = item.SiteName, VodId = item.VodId,
                DetailApiUrl = item.DetailApiUrl, SiteOrder = item.SiteOrder, IsPrimarySite = item.IsPrimarySite
            };
            {
                var detail = await _aggregator.LoadDetailAsync(settings, source, ct).ConfigureAwait(false);
                if (detail == null || string.IsNullOrWhiteSpace(detail.PlayUrl))
                {
                    Diagnostics.Logger.Warn($"[WebRemote] VOD 打开详情失败 reason=detail_failed siteId={source.SiteId} title={item.Title}");
                    return Fail("detail_failed");
                }
                var sources = BuildSources(item, source);
                var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
                if (groups.Count == 0)
                {
                    Diagnostics.Logger.Warn($"[WebRemote] VOD 打开详情失败 reason=no_episodes siteId={source.SiteId} title={item.Title}");
                    return Fail("detail_failed");
                }
                // Reopen history on the line and episode the user last watched.
                var saved = _resume.Find(detail.Title);
                var startLine = saved == null ? 0 : Math.Clamp(saved.LineIndex, 0, groups.Count - 1);
                var startEpisode = saved == null ? 0 : Math.Clamp(saved.EpisodeIndex, 0, Math.Max(0, groups[startLine].Episodes.Count - 1));
                var session = new WebSession
                {
                    Id = NewId(), Detail = detail, Sources = sources, Source = source,
                    LineIndex = startLine, EpisodeIndex = startEpisode, Version = 1, TouchedUtc = DateTime.UtcNow
                };
                PruneSessions();
                _sessions[session.Id] = session;
                Diagnostics.Logger.Debug($"[WebRemote] VOD 已打开详情 title={detail.Title} siteId={source.SiteId} lines={groups.Count} sources={sources.Count} line={startLine} episode={startEpisode}");
                return OkDetail(session, id);
            }
        }

        async Task<VodWebReply> SwitchSourceAsync(JsonElement json, CancellationToken ct)
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            var sid = ReadString(json, "sessionId", 96);
            var siteId = ReadString(json, "siteId", 128);
            if (!_sessions.TryGetValue(sid, out var session) || session.TouchedUtc < DateTime.UtcNow - SessionTtl) return Fail("session_expired");
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(session.Detail)) return Fail("content_blocked");
            VodSourceRef source;
            lock (session)
            {
                var found = session.Sources.FirstOrDefault(s => string.Equals(s.SiteId, siteId, StringComparison.Ordinal));
                if (found == null) return Fail("source_unavailable");
                source = found;
            }
            {
                var detail = await _aggregator.LoadDetailAsync(settings, source, ct).ConfigureAwait(false);
                if (detail == null || string.IsNullOrWhiteSpace(detail.PlayUrl))
                {
                    Diagnostics.Logger.Warn($"[WebRemote] VOD 切换源失败 reason=source_failed siteId={source.SiteId}");
                    return Fail("source_failed");
                }
                var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
                if (groups.Count == 0)
                {
                    Diagnostics.Logger.Warn($"[WebRemote] VOD 切换源失败 reason=no_episodes siteId={source.SiteId}");
                    return Fail("source_failed");
                }
                string publicId;
                lock (session)
                {
                    if (!_sessions.ContainsKey(sid) || session.TouchedUtc < DateTime.UtcNow - SessionTtl) return Fail("session_expired");
                    session.Detail = detail;
                    session.Source = source;
                    session.LineIndex = Math.Clamp(session.LineIndex, 0, groups.Count - 1);
                    session.EpisodeIndex = Math.Clamp(session.EpisodeIndex, 0, Math.Max(0, groups[session.LineIndex].Episodes.Count - 1));
                    session.Version++;
                    session.TouchedUtc = DateTime.UtcNow;
                    publicId = Remember(detail);
                }
                Diagnostics.Logger.Debug($"[WebRemote] VOD 已切换源 title={detail.Title} siteId={source.SiteId} lines={groups.Count} line={session.LineIndex} episode={session.EpisodeIndex}");
                return OkDetail(session, publicId);
            }
        }

        /// <summary>Probes one source of the open detail session: latency to headers plus download speed.</summary>
        async Task<VodWebReply> TestSourceAsync(JsonElement json, CancellationToken ct)
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            var sid = ReadString(json, "sessionId", 96);
            var siteId = ReadString(json, "siteId", 128);
            if (!_sessions.TryGetValue(sid, out var session) || session.TouchedUtc < DateTime.UtcNow - SessionTtl) return Fail("session_expired");
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(session.Detail)) return Fail("content_blocked");
            VodSourceRef source;
            string? episodeUrl = null;
            lock (session)
            {
                var found = session.Sources.FirstOrDefault(s => string.Equals(s.SiteId, siteId, StringComparison.Ordinal));
                if (found == null) return Fail("source_unavailable");
                source = found;
                session.TouchedUtc = DateTime.UtcNow;
                if (string.Equals(found.SiteId, session.Source.SiteId, StringComparison.Ordinal))
                {
                    var groups = VodPlayUrlParser.Parse(session.Detail.PlayUrl);
                    if (groups.Count > 0)
                    {
                        var group = groups[Math.Clamp(session.LineIndex, 0, groups.Count - 1)];
                        if (group.Episodes.Count > 0)
                            episodeUrl = group.Episodes[Math.Clamp(session.EpisodeIndex, 0, group.Episodes.Count - 1)].Url;
                    }
                }
            }
            var result = !string.IsNullOrWhiteSpace(episodeUrl)
                ? await VodSourceTester.TestMediaAsync(settings, source, episodeUrl, ct).ConfigureAwait(false)
                : await VodSourceTester.TestAsync(settings, source, ct).ConfigureAwait(false);
            Diagnostics.Logger.Debug($"[WebRemote] VOD 源测速完成 siteId={siteId} title={session.Detail.Title} testedMedia={!string.IsNullOrWhiteSpace(episodeUrl)} ok={result.Ok} latency={result.LatencyMs}ms bytesPerSecond={result.BytesPerSecond} error={result.Error}");
            return Ok(new
            {
                siteId,
                ok = result.Ok,
                latencyMs = result.LatencyMs,
                bytesPerSecond = result.BytesPerSecond,
                latencyQuality = VodSourceTester.LatencyQuality(result.LatencyMs),
                speedQuality = VodSourceTester.SpeedQuality(result.BytesPerSecond),
                error = result.Error
            });
        }

        async Task<VodWebReply> PlayAsync(JsonElement json, CancellationToken ct)
        {
            var settings = _settingsProvider();
            if (!Available(settings)) return Fail("vod_disabled");
            var sid = ReadString(json, "sessionId", 96);
            if (!_sessions.TryGetValue(sid, out var session) || session.TouchedUtc < DateTime.UtcNow - SessionTtl) return Fail("session_expired");
            var mode = ReadString(json, "mode", 16);
            if (mode != "desktop" && mode != "browser") return Fail("bad_mode");
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(session.Detail)) return Fail("content_blocked");

            await _playGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                VodItem detail;
                VodSourceRef source;
                int lineIndex, episodeIndex;
                long epoch;
                lock (session)
                {
                    if (!_sessions.ContainsKey(sid) || session.TouchedUtc < DateTime.UtcNow - SessionTtl) return Fail("session_expired");
                    detail = session.Detail;
                    source = session.Source;
                    var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
                    if (groups.Count == 0) return Fail("no_episodes");
                    lineIndex = json.TryGetProperty("lineIndex", out _) ? Math.Clamp(ReadInt(json, "lineIndex", 0), 0, groups.Count - 1) : session.LineIndex;
                    var episodes = groups[lineIndex].Episodes;
                    if (episodes.Count == 0) return Fail("no_episodes");
                    episodeIndex = json.TryGetProperty("episodeIndex", out _) ? Math.Clamp(ReadInt(json, "episodeIndex", 0), 0, episodes.Count - 1) : Math.Clamp(session.EpisodeIndex, 0, episodes.Count - 1);
                    epoch = ++session.Version;
                    session.TouchedUtc = DateTime.UtcNow;
                }

                var request = new VodPlaybackRequest(detail, source, lineIndex, episodeIndex, false);
                var result = await _coordinator.ResolveEmbeddedAsync(request, ct).ConfigureAwait(false);
                if ((result.Outcome != VodPlayOutcome.Direct && result.Outcome != VodPlayOutcome.Extracted)
                    || string.IsNullOrWhiteSpace(result.MediaUrl))
                {
                    Diagnostics.Logger.Warn($"[WebRemote] VOD 播放解析失败 reason=resolve_failed mode={mode} title={detail.Title} line={lineIndex} episode={episodeIndex} outcome={result.Outcome}");
                    return Fail("resolve_failed");
                }

                if (mode == "desktop")
                {
                    lock (session) { if (session.Version != epoch) return Fail("stale_request"); }
                    if (!_host.Start(result)) return Fail("desktop_unavailable");
                    lock (session)
                    {
                        session.Detail = result.Detail;
                        session.LineIndex = result.LineIndex;
                        session.EpisodeIndex = result.EpisodeIndex;
                        session.BrowserPlaying = false;
                        session.TouchedUtc = DateTime.UtcNow;
                    }
                    var snapshot = _host.GetSnapshot();
                    Diagnostics.Logger.Debug($"[WebRemote] VOD 桌面播放已开始 title={result.Detail.Title} line={result.LineIndex} episode={result.EpisodeIndex} url={result.MediaUrl}");
                    return Ok(new
                    {
                        mode = "desktop", sessionId = sid, lineIndex = result.LineIndex, episodeIndex = result.EpisodeIndex,
                        episodeName = EpisodeName(result.Detail, result.LineIndex, result.EpisodeIndex), desktop = snapshot
                    });
                }

                if (!VodPosterProxy.IsHttpUrl(result.MediaUrl))
                {
                    Diagnostics.Logger.Warn($"[WebRemote] VOD 浏览器播放失败 reason=resolve_failed title={result.Detail.Title} mediaUrlInvalid=true");
                    return Fail("resolve_failed");
                }
                int resumeSeconds;
                string progressToken;
                lock (session)
                {
                    if (session.Version != epoch) return Fail("stale_request");
                    session.Detail = result.Detail;
                    session.LineIndex = result.LineIndex;
                    session.EpisodeIndex = result.EpisodeIndex;
                    session.BrowserPlaying = true;
                    session.TouchedUtc = DateTime.UtcNow;
                    var previous = _resume.Find(result.Detail.Title);
                    // Same resume rule as the desktop player: the episode number is enough, switching
                    // lines must not throw away the watched position.
                    resumeSeconds = previous != null && previous.EpisodeIndex == result.EpisodeIndex
                        ? (int)Math.Max(0, Math.Floor(previous.Seconds)) : 0;
                    // Only create/move the history entry when opening another episode; re-opening the
                    // same episode must not stamp the old position as "just watched".
                    if (previous == null || previous.EpisodeIndex != result.EpisodeIndex)
                        SavePlayback(result.Detail, result.LineIndex, result.EpisodeIndex, resumeSeconds);
                    progressToken = IssueProgressToken(result.Detail, result.LineIndex, result.EpisodeIndex,
                        session.Sources, result.Source, result.MediaUrl, sid, resumeSeconds);
                }
                // Browser playback opens the resolved media URL directly in the new tab; the web
                // remote page itself and its desktop-play path stay untouched. The progress token is
                // still issued so built-in player clients can report progress, but direct browser
                // playback is handed the source address as-is.
                Diagnostics.Logger.Debug($"[WebRemote] VOD 浏览器播放已开始 title={result.Detail.Title} line={result.LineIndex} episode={result.EpisodeIndex} resume={resumeSeconds} url={result.MediaUrl}");
                return Ok(new
                {
                    mode = "browser", sessionId = sid, lineIndex = result.LineIndex, episodeIndex = result.EpisodeIndex,
                    url = result.MediaUrl,
                    directUrl = result.MediaUrl,
                    resumeSeconds,
                    progressToken,
                    playerUrl = "/vod/player?token=" + progressToken
                });
            }
            finally { _playGate.Release(); }
        }

        VodWebReply State()
        {
            long revision;
            lock (_protectionGate) revision = _filterRevision;
            var settings = _settingsProvider();
            var active = VodAdultProtection.IsActive(settings);
            try
            {
                var snapshot = _host.GetSnapshot();
                object? detail = null;
                string? nowId = null;
                if (snapshot.Active)
                {
                    var context = _host.GetContext();
                    if (context != null)
                    {
                        if (active && VodAdultContentFilter.IsAdult(context.Detail))
                        {
                            try { _host.Stop(); }
                            catch (Exception ex) { Diagnostics.Logger.Debug($"[WebRemote] VOD 内容保护停止桌面播放失败 error={ex.GetType().Name}: {ex.Message}"); }
                            snapshot = new VodDesktopSnapshot(false, false, 0, 0, "", 0, "", "", false);
                        }
                        else
                        {
                        nowId = RememberNow(context.Detail);
                        var sources = BuildSources(context.Detail, context.Source);
                        var mapped = MapDetailData(context.Detail, sources, context.Source,
                            Math.Max(0, context.LineIndex), Math.Max(0, context.EpisodeIndex - 1), "", nowId);
                        detail = WithPoster(mapped, _poster.Issue(VodText.ResolveUrl(context.Detail.Pic, context.Detail.DetailApiUrl)));
                        }
                    }
                }
                Diagnostics.Logger.Debug($"[WebRemote] VOD 状态查询 active={snapshot.Active} hasDetail={detail != null} adultFilter={active} revision={revision}");
                return Ok(new { desktop = snapshot, detail, nowId, adultFilterEnabled = active, filterRevision = revision });
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[WebRemote] VOD 状态查询失败 error={ex.GetType().Name}: {ex.Message}");
                return Ok(new { desktop = new VodDesktopSnapshot(false, false, 0, 0, "", 0, "", "", false), adultFilterEnabled = active, filterRevision = revision });
            }
        }

        VodWebReply Volume(JsonElement json)
        {
            if (!json.TryGetProperty("volume", out var raw) || raw.ValueKind != JsonValueKind.Number
                || !raw.TryGetDouble(out var volume) || !double.IsFinite(volume)) return Fail("bad_volume");
            return Control(() => _host.SetVolume(Math.Clamp(volume, 0, 100)));
        }

        async Task<VodWebReply> StepAsync(JsonElement json, CancellationToken ct)
        {
            var delta = ReadInt(json, "delta", 0);
            if (delta == 0 || Math.Abs(delta) > 5000) return Fail("bad_step");
            await _playGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                bool ok;
                VodDesktopSnapshot snapshot;
                try
                {
                    ok = await _host.StepEpisodeAsync(delta, ct).ConfigureAwait(false);
                    if (!ok) return Fail("step_unavailable");
                    snapshot = _host.GetSnapshot();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    Diagnostics.Logger.Debug($"[WebRemote] VOD 切换集数失败 delta={delta} error={ex.GetType().Name}: {ex.Message}");
                    return Fail("step_unavailable");
                }
                return Ok(new { desktop = snapshot });
            }
            finally { _playGate.Release(); }
        }

        VodWebReply Control(Func<bool> action)
        {
            bool ok;
            VodDesktopSnapshot snapshot;
            try
            {
                ok = action();
                if (!ok)
                {
                    Diagnostics.Logger.Debug("[WebRemote] VOD 桌面控制失败 reason=desktop_inactive");
                    return Fail("desktop_inactive");
                }
                snapshot = _host.GetSnapshot();
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[WebRemote] VOD 桌面控制异常 error={ex.GetType().Name}: {ex.Message}");
                return Fail("desktop_inactive");
            }
            return Ok(new { desktop = snapshot });
        }

        VodWebReply Seek(JsonElement json)
        {
            if (!json.TryGetProperty("seconds", out var seconds) || seconds.ValueKind != JsonValueKind.Number
                || !seconds.TryGetDouble(out var value) || !double.IsFinite(value)) return Fail("bad_position");
            bool ok;
            VodDesktopSnapshot snapshot;
            try
            {
                ok = _host.Seek(value);
                if (!ok)
                {
                    Diagnostics.Logger.Debug($"[WebRemote] VOD 拖动失败 reason=desktop_inactive seconds={value}");
                    return Fail("desktop_inactive");
                }
                snapshot = _host.GetSnapshot();
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[WebRemote] VOD 拖动异常 seconds={value} error={ex.GetType().Name}: {ex.Message}");
                return Fail("desktop_inactive");
            }
            return Ok(new { desktop = snapshot });
        }

        object MapCard(VodItem item)
        {
            var id = Remember(item);
            var sourceNames = item.Sources?.Where(s => !string.IsNullOrWhiteSpace(s.SiteName)).Select(s => s.SiteName).Distinct().Take(6).ToList()
                              ?? new List<string>();
            if (sourceNames.Count == 0 && !string.IsNullOrWhiteSpace(item.SiteName)) sourceNames.Add(item.SiteName);
            return new
            {
                id,
                title = item.Title,
                poster = _poster.Issue(VodText.ResolveUrl(item.Pic, item.DetailApiUrl)),
                year = item.Year,
                typeName = item.TypeName,
                remarks = item.Remarks,
                area = item.Area,
                sourceNames,
                sourceCount = Math.Max(1, item.SourceCount > 0 ? item.SourceCount : sourceNames.Count)
            };
        }

        static List<object> MapStatuses(IReadOnlyList<VodSearchStatus>? statuses)
            => (statuses ?? Array.Empty<VodSearchStatus>()).Select(s => (object)new
            {
                siteId = s.SiteId, siteName = s.SiteName, ok = s.Ok, count = s.Count, elapsedMs = s.ElapsedMs, message = s.Message
            }).ToList();

        object MapDetail(WebSession session, string publicId)
        {
            lock (session)
            {
                return MapDetailData(session.Detail, session.Sources, session.Source, session.LineIndex,
                    session.EpisodeIndex, session.Id, publicId);
            }
        }

        object MapDetailData(VodItem detail, IReadOnlyList<VodSourceRef> sources, VodSourceRef source,
            int lineIndex, int episodeIndex, string sessionId, string publicId)
        {
            var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
            var selected = Math.Clamp(lineIndex, 0, Math.Max(0, groups.Count - 1));
            return new
            {
                sessionId,
                id = publicId,
                title = detail.Title,
                poster = "", // filled by caller through WithPoster
                year = detail.Year,
                typeName = detail.TypeName,
                remarks = detail.Remarks,
                area = detail.Area,
                actors = detail.Actor,
                directors = detail.Director,
                description = detail.Description,
                favorite = _favorites.IsFavorite(detail.Title),
                selectedSourceId = source.SiteId,
                sources = sources.Select(s => new { siteId = s.SiteId, name = s.SiteName, primary = s.IsPrimarySite }).ToList(),
                lines = groups.Select((g, i) => new
                {
                    index = i,
                    name = "线路 " + (i + 1),
                    episodes = g.Episodes.Select((e, j) => new
                    {
                        index = j,
                        name = string.IsNullOrWhiteSpace(e.Name) ? "第" + (j + 1) + "集" : e.Name
                    }).ToList()
                }).ToList(),
                lineIndex = selected,
                episodeIndex = Math.Clamp(episodeIndex, 0, Math.Max(0, groups.Count > selected ? groups[selected].Episodes.Count - 1 : 0))
            };
        }

        // Separated so the anonymous detail payload above never needs to carry any upstream URL.
        VodWebReply OkDetail(WebSession session, string publicId)
        {
            var data = MapDetail(session, publicId);
            var poster = "";
            lock (session) poster = _poster.Issue(VodText.ResolveUrl(session.Detail.Pic, session.Detail.DetailApiUrl));
            return Ok(WithPoster(data, poster));
        }

        static object WithPoster(object data, string poster)
        {
            var node = JsonSerializer.SerializeToNode(data, JsonOptions)!.AsObject();
            node["poster"] = poster;
            return node;
        }

        static VodSettings PagedSettings(VodSettings source, int pageSize)
        {
            var clone = source.Clone();
            clone.PageSize = pageSize;
            // The web page is interactive: cap one site's wait lower than the desktop default so a
            // single dead source cannot hold the list skeleton for the full timeout.
            clone.TimeoutSeconds = Math.Min(source.TimeoutSeconds, 6);
            return clone;
        }

        string BufferSignature(VodSettings settings)
        {
            var sites = settings.GetAvailableSites();
            return string.Join(",", sites.Select(s => s.Id + ":" + s.Order + ":" + (s.Primary ? "1" : "0")))
                   + "|" + (int)settings.Sort + "|" + (settings.OnlyPrimary ? "1" : "0")
                   + "|" + settings.EffectivePageSize + "|" + _filterRevision;
        }

        async Task<(List<VodItem> Items, IReadOnlyList<VodSearchStatus> Statuses, IReadOnlyList<VodCategorySubOption> SubCategories, bool HasMore)> GetPagedItemsAsync(
            string key,
            string signature,
            int page,
            int pageSize,
            VodSettings pagedSettings,
            Func<VodSettings, int, CancellationToken, Task<PagedFetchResult>> fetch,
            CancellationToken ct)
        {
            var want = page * pageSize;
            var bufferLock = _bufferLocks[(StringComparer.Ordinal.GetHashCode(key) & 0x7FFFFFFF) % _bufferLocks.Length];
            await bufferLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_buffers.TryGetValue(key, out var buffer) || !string.Equals(buffer.Signature, signature, StringComparison.Ordinal) || buffer.Stale || buffer.Partial)
                {
                    // A stale disk snapshot or a partial soft-deadline page is only good for the
                    // immediate response; rebuild the buffer from fresh aggregator data next time.
                    buffer = new ListBuffer { Signature = signature };
                    _buffers[key] = buffer;
                    TrimBuffers();
                }
                buffer.LastUsedUtc = DateTime.UtcNow;

                // Appends one aggregator page; returns true when the source is exhausted.
                bool Append(PagedFetchResult result)
                {
                    var incoming = result.Items ?? Array.Empty<VodItem>();
                    var added = 0;
                    foreach (var item in incoming)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.Title)) continue;
                        if (!buffer.SeenKeys.Add(item.MergeKey)) continue;
                        buffer.Items.Add(item);
                        added++;
                    }
                    buffer.Statuses = result.Statuses ?? Array.Empty<VodSearchStatus>();
                    buffer.SubCategories = result.SubCategories ?? Array.Empty<VodCategorySubOption>();
                    buffer.FromCache = result.FromCache;
                    if (result.Stale) buffer.Stale = true;
                    buffer.Partial = result.Partial;
                    buffer.PendingSiteIds = result.PendingSiteIds ?? Array.Empty<string>();
                    if (!string.IsNullOrEmpty(result.QuerySignature)) buffer.QuerySignature = result.QuerySignature;
                    // Stop when the source is done or when a page contributes no new title (some sites
                    // repeat their last page forever); otherwise filling one page could walk to MaxPage.
                    if (incoming.Count == 0 || added == 0 || !result.HasMore)
                    {
                        buffer.Exhausted = true;
                        return true;
                    }
                    return false;
                }

                // Fetch aggregator pages only until this web page is full. When the buffer ends
                // exactly at the page boundary we already know from HasMore whether more exists, so
                // there is no speculative extra fan-out just to answer hasMore. When filters make a
                // page sparse, the next two aggregator pages are fetched concurrently instead of
                // paying one full site fan-out per sequential refill round.
                while (!buffer.Exhausted && buffer.Items.Count < want)
                {
                    if (buffer.NextAggregatorPage > VodAggregator.MaxPage)
                    {
                        buffer.Exhausted = true;
                        break;
                    }
                    var firstPage = buffer.NextAggregatorPage++;
                    var first = await fetch(pagedSettings, firstPage, ct).ConfigureAwait(false);
                    if (Append(first)) break;
                    if (buffer.Items.Count >= want) break;

                    var prefetchPages = new List<int>(2);
                    while (prefetchPages.Count < 2 && buffer.NextAggregatorPage <= VodAggregator.MaxPage)
                        prefetchPages.Add(buffer.NextAggregatorPage++);
                    if (prefetchPages.Count == 0)
                    {
                        buffer.Exhausted = true;
                        break;
                    }
                    var prefetched = await Task.WhenAll(prefetchPages.Select(pageNo => fetch(pagedSettings, pageNo, ct))).ConfigureAwait(false);
                    foreach (var result in prefetched)
                    {
                        if (Append(result)) break;
                        if (buffer.Items.Count >= want) break;
                    }
                }

                var start = (page - 1) * pageSize;
                if (start >= buffer.Items.Count)
                    return (new List<VodItem>(), buffer.Statuses, buffer.SubCategories, false);
                var count = Math.Min(pageSize, buffer.Items.Count - start);
                var items = buffer.Items.GetRange(start, count);
                var hasMore = buffer.Items.Count > start + count || !buffer.Exhausted;
                return (items, buffer.Statuses, buffer.SubCategories, hasMore);
            }
            finally
            {
                bufferLock.Release();
            }
        }

        void TrimBuffers()
        {
            while (_buffers.Count > MaxListBuffers)
            {
                var oldest = _buffers.OrderBy(p => p.Value.LastUsedUtc).First();
                _buffers.TryRemove(oldest.Key, out _);
            }
        }

        string Remember(VodItem item)
        {
            PruneKnown();
            var id = NewId();
            _known[id] = new KnownItem(item, DateTime.UtcNow + KnownTtl);
            return id;
        }

        string RememberNow(VodItem item)
        {
            var key = (item.SiteId ?? "") + "\u001f" + (item.VodId ?? "") + "\u001f" + (item.PlayUrl ?? "");
            lock (_nowGate)
            {
                if (_nowId.Length == 0 || !string.Equals(_nowKey, key, StringComparison.Ordinal))
                {
                    _nowId = Remember(item);
                    _nowKey = key;
                }
                return _nowId;
            }
        }

        void PruneKnown()
        {
            if (_known.Count < 1400) return;
            foreach (var pair in _known.Where(p => p.Value.ExpiresUtc <= DateTime.UtcNow).Take(500).ToList()) _known.TryRemove(pair.Key, out _);
            if (_known.Count > 3000)
                foreach (var pair in _known.OrderBy(p => p.Value.ExpiresUtc).Take(1000).ToList()) _known.TryRemove(pair.Key, out _);
        }

        void PruneSessions()
        {
            if (_sessions.Count < 80) return;
            foreach (var pair in _sessions.Where(p => p.Value.TouchedUtc < DateTime.UtcNow - SessionTtl).ToList()) _sessions.TryRemove(pair.Key, out _);
            if (_sessions.Count > 250)
                foreach (var pair in _sessions.OrderBy(p => p.Value.TouchedUtc).Take(100).ToList()) _sessions.TryRemove(pair.Key, out _);
        }

        static IReadOnlyList<VodSourceRef> BuildSources(VodItem item, VodSourceRef fallback)
        {
            var list = new List<VodSourceRef>();
            if (item.Sources != null)
                foreach (var s in item.Sources)
                    if (!string.IsNullOrWhiteSpace(s.SiteId) && list.All(x => !string.Equals(x.SiteId, s.SiteId, StringComparison.Ordinal))) list.Add(s);
            if (list.Count == 0) list.Add(fallback);
            return list;
        }

        static string EpisodeName(VodItem detail, int lineIndex, int episodeIndex)
        {
            try
            {
                var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
                if (groups.Count == 0) return "";
                var group = groups[Math.Clamp(lineIndex, 0, groups.Count - 1)];
                if (group.Episodes.Count == 0) return "";
                return group.Episodes[Math.Clamp(episodeIndex, 0, group.Episodes.Count - 1)].Name;
            }
            catch { return ""; }
        }

        static string DisplayHost(string? api)
        {
            try { return new Uri(api ?? "").Host; } catch { return "VOD"; }
        }

        static bool Available(VodSettings? settings)
            => settings != null && settings.Enabled && settings.GetAvailableSites().Count > 0 && settings.HasLegalConsent;

        static VodWebReply Ok(object data) => new(true, data, null);
        static VodWebReply Fail(string code) => new(false, null, code);

        static string ReadString(JsonElement json, string name, int maxLength)
        {
            if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return "";
            var s = value.GetString() ?? "";
            s = s.Trim();
            return s.Length > maxLength ? s.Substring(0, maxLength) : s;
        }

        static string ReadYearToken(JsonElement json)
        {
            var value = ReadString(json, "year", 16);
            if (value.Length == 0) return string.Empty;
            if (string.Equals(value, VodFilterCatalog.YearOlderKey, StringComparison.OrdinalIgnoreCase))
                return VodFilterCatalog.YearOlderKey;
            return value.Length == 4 && int.TryParse(value, out var year) && year >= 1900 && year <= 2100
                ? value
                : string.Empty;
        }

        static string ReadRegionToken(JsonElement json)
        {
            var value = ReadString(json, "region", 16);
            if (value.Length == 0) return string.Empty;
            return VodFilterCatalog.Regions.Any(r => string.Equals(r.Key, value, StringComparison.OrdinalIgnoreCase))
                ? value.ToLowerInvariant()
                : string.Empty;
        }

        static string ReadGenreToken(JsonElement json)
        {
            var value = ReadString(json, "genre", 16);
            if (value.Length == 0) return string.Empty;
            return VodFilterCatalog.Genres.Any(g => string.Equals(g.Key, value, StringComparison.Ordinal))
                ? value
                : string.Empty;
        }

        static int ReadInt(JsonElement json, string name, int fallback)
        {
            if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var n)) return fallback;
            return n;
        }

        static List<string>? ReadStringArray(JsonElement json, string name, int maxItems)
        {
            if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return null;
            var list = new List<string>();
            foreach (var entry in value.EnumerateArray().Take(maxItems))
            {
                if (entry.ValueKind != JsonValueKind.String) continue;
                var s = (entry.GetString() ?? "").Trim();
                if (s.Length is > 0 and <= 128) list.Add(s);
            }
            return list;
        }

        static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

        sealed class InactiveDesktopHost : IVodDesktopHost
        {
            public VodDesktopSnapshot GetSnapshot() => new(false, false, 0, 0, "", 0, "", "", false);
            public bool Start(VodPlaybackResult result) => false;
            public bool Pause() => false;
            public bool Resume() => false;
            public bool Seek(double seconds) => false;
            public bool Stop() => false;
            public bool ToggleFullscreen() => false;
            public bool SetVolume(double volume) => false;
            public bool ToggleMute() => false;
            public VodDesktopContext? GetContext() => null;
            public Task<bool> StepEpisodeAsync(int delta, CancellationToken cancellationToken) => Task.FromResult(false);
        }
    }
}
