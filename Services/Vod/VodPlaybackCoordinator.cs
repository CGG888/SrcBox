using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;

namespace LibmpvIptvClient.Services.Vod
{
    public enum VodPlayOutcome
    {
        Direct,
        Extracted,
        BrowserOpened,
        Failed
    }

    /// <summary>Result of one press of "播放": what was resolved and which episode got clamped in.</summary>
    public sealed record VodPlaybackResult(
        VodPlayOutcome Outcome,
        VodItem Detail,
        VodSourceRef Source,
        int LineIndex,
        int EpisodeIndex,
        string? MediaUrl,
        string? PageUrl,
        int TriedSites);

    /// <summary>
    /// Turns a detail-dialog request into a playable URL: preferred site first, then the other
    /// enabled sites by order (max 3), extracting the smart m3u8 from player pages when needed.
    /// Pure C# so the whole flow can be unit tested without mpv or WPF.
    /// </summary>
    public sealed class VodPlaybackCoordinator
    {
        const int MaxSites = 3;

        readonly VodAggregator _aggregator;
        readonly VodResumeStore _resume;
        readonly Func<VodSettings?> _settingsProvider;
        readonly Func<string, bool> _openInBrowser;
        readonly Func<string, int, CancellationToken, Task<string>> _extractUrl;
        /// <summary>Resolved player-page -> media URLs, so a prefetched next episode skips the page fetch.</summary>
        readonly ConcurrentDictionary<string, (string MediaUrl, DateTime ExpiresUtc)> _resolvedPages = new(StringComparer.Ordinal);
        static readonly TimeSpan ResolvedTtl = TimeSpan.FromMinutes(10);

        public VodPlaybackCoordinator(
            VodAggregator aggregator,
            VodResumeStore resume,
            Func<VodSettings?>? settingsProvider = null,
            Func<string, bool>? openInBrowser = null,
            Func<string, int, CancellationToken, Task<string>>? extractUrl = null)
        {
            _aggregator = aggregator ?? throw new ArgumentNullException(nameof(aggregator));
            _resume = resume ?? throw new ArgumentNullException(nameof(resume));
            _settingsProvider = settingsProvider ?? (() => AppSettings.Current.Vod);
            _openInBrowser = openInBrowser ?? OpenWithShell;
            _extractUrl = extractUrl ?? VodPlayUrlExtractor.ExtractAsync;
        }

        /// <summary>Raised on the thread that called <see cref="PlayAsync"/> when a URL was resolved.</summary>
        public event Action<VodPlaybackResult>? Started;

        public async Task<VodPlaybackResult> PlayAsync(VodPlaybackRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            var settings = _settingsProvider();
            var pageUrl = FirstEpisodeUrl(request.Detail, request.LineIndex, request.EpisodeIndex) ?? request.Detail.PlayUrl;
            var watch = Stopwatch.StartNew();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 开始解析点播播放 title={request.Detail?.Title} site={request.Source?.SiteName} siteId={request.Source?.SiteId} line={request.LineIndex} episode={request.EpisodeIndex} openInBrowser={request.OpenInBrowser} pageUrl={pageUrl}");

            // A site that is disabled must not be played from a stale card: the dock hides itself and
            // the next search no longer returns that site, so fail fast instead of playing an old URL.
            if (settings == null || !settings.Enabled || !settings.HasEnabledSites || !settings.HasLegalConsent)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 点播播放被阻止 title={request.Detail?.Title} site={request.Source?.SiteName} siteId={request.Source?.SiteId} reason={(settings == null ? "settings-null" : !settings.Enabled ? "vod-disabled" : !settings.HasEnabledSites ? "no-enabled-sites" : "no-legal-consent")} elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(request.Detail))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 点播播放被阻止 title={request.Detail?.Title} site={request.Source?.SiteName} siteId={request.Source?.SiteId} reason=adult-filter elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }

            if (request.OpenInBrowser)
            {
                if (!string.IsNullOrWhiteSpace(pageUrl)) _openInBrowser(pageUrl);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 点播播放转入浏览器 title={request.Detail?.Title} site={request.Source?.SiteName} pageUrl={pageUrl} reason=user-request elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.BrowserOpened, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }

            // Safe default: hand the site's own player page to the system browser instead of resolving
            // media URLs inside the app. Built-in playback only runs when the user selected it explicitly.
            if (settings.DefaultPlayMode != VodPlayMode.SmartM3u8)
            {
                if (_openInBrowser(pageUrl))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 点播播放转入浏览器 title={request.Detail?.Title} site={request.Source?.SiteName} pageUrl={pageUrl} reason=default-play-mode elapsed={watch.ElapsedMilliseconds}ms");
                    return new VodPlaybackResult(VodPlayOutcome.BrowserOpened, request.Detail, request.Source,
                        request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
                }
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 点播播放失败 title={request.Detail?.Title} site={request.Source?.SiteName} pageUrl={pageUrl} reason=browser-open-failed elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }

            var candidates = BuildCandidates(settings, request).ToList();
            var tried = candidates.Count;
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 点播候选源 title={request.Detail?.Title} count={tried} candidates={string.Join(",", candidates.Select(c => c.Source.SiteId + ":" + c.Source.SiteName))}");
            using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var pending = candidates
                .Select((candidate, index) => ResolveCandidateAsync(settings, request, candidate.Source, candidate.Detail, index + 1, raceCts.Token))
                .ToList();
            VodPlaybackResult? browserFallback = null;
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done);
                VodPlaybackResult? resolved = null;
                try { resolved = await done.ConfigureAwait(false); }
                catch (OperationCanceledException) when (raceCts.IsCancellationRequested) { }
                catch { /* one broken candidate must not fail the race */ }
                if (resolved == null) continue;
                if (resolved.Outcome == VodPlayOutcome.Direct || resolved.Outcome == VodPlayOutcome.Extracted)
                {
                    // First candidate that yields a playable URL wins; the others are cancelled so
                    // slow sites never delay startup or keep downloading pages in the background.
                    raceCts.Cancel();
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 播放地址解析成功 outcome={resolved.Outcome} title={resolved.Detail?.Title} site={resolved.Source?.SiteName} siteId={resolved.Source?.SiteId} line={resolved.LineIndex} episode={resolved.EpisodeIndex} pageUrl={resolved.PageUrl} mediaUrl={resolved.MediaUrl} tried={resolved.TriedSites} elapsed={watch.ElapsedMilliseconds}ms");
                    return Finish(resolved.Outcome, request, resolved.Source, resolved.Detail, resolved.LineIndex,
                        resolved.EpisodeIndex, resolved.MediaUrl!, resolved.PageUrl!, resolved.TriedSites);
                }
                if (resolved.Outcome == VodPlayOutcome.BrowserOpened && browserFallback == null)
                    browserFallback = resolved;
            }

            if (browserFallback != null)
            {
                var page = browserFallback.PageUrl;
                if (!string.IsNullOrWhiteSpace(page) && _openInBrowser(page!))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 点播播放转入浏览器 title={browserFallback.Detail?.Title} site={browserFallback.Source?.SiteName} pageUrl={page} reason=no-playable-media elapsed={watch.ElapsedMilliseconds}ms");
                    return new VodPlaybackResult(VodPlayOutcome.BrowserOpened, browserFallback.Detail,
                        browserFallback.Source, browserFallback.LineIndex, browserFallback.EpisodeIndex,
                        null, page, browserFallback.TriedSites);
                }
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 点播播放失败 title={browserFallback.Detail?.Title} site={browserFallback.Source?.SiteName} pageUrl={page} reason=browser-open-failed elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, browserFallback.Detail,
                    browserFallback.Source, browserFallback.LineIndex, browserFallback.EpisodeIndex,
                    null, page, browserFallback.TriedSites);
            }

            LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 点播播放失败 title={request.Detail?.Title} site={request.Source?.SiteName} pageUrl={pageUrl} tried={tried} reason=no-playable-source elapsed={watch.ElapsedMilliseconds}ms");
            return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                request.LineIndex, request.EpisodeIndex, null, pageUrl, tried);
        }

        /// <summary>
        /// Resolves one candidate source without side effects (no resume write, no browser launch).
        /// Used by the parallel race in <see cref="PlayAsync"/>.
        /// </summary>
        async Task<VodPlaybackResult?> ResolveCandidateAsync(
            VodSettings settings,
            VodPlaybackRequest request,
            VodSourceRef source,
            VodItem? detail,
            int tried,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            detail ??= await _aggregator.LoadDetailAsync(settings, source, cancellationToken).ConfigureAwait(false);
            if (detail == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源不可用 site={source.SiteName} siteId={source.SiteId} tried={tried} reason=detail-unavailable");
                return null;
            }
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(detail))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源被成人保护过滤 site={source.SiteName} siteId={source.SiteId} tried={tried} title={detail.Title}");
                return null;
            }

            var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
            if (groups.Count == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源无播放线路 site={source.SiteName} siteId={source.SiteId} tried={tried} title={detail.Title}");
                return null;
            }
            var lineIndex = Math.Clamp(request.LineIndex, 0, groups.Count - 1);
            var group = groups[lineIndex];
            if (group.Episodes.Count == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源该线路无剧集 site={source.SiteName} siteId={source.SiteId} tried={tried} line={lineIndex}");
                return null;
            }
            var episodeIndex = Math.Clamp(request.EpisodeIndex, 0, group.Episodes.Count - 1);
            var playUrl = group.Episodes[episodeIndex].Url;
            if (string.IsNullOrWhiteSpace(playUrl))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源剧集地址为空 site={source.SiteName} siteId={source.SiteId} tried={tried} line={lineIndex} episode={episodeIndex}");
                return null;
            }

            var resolution = VodUrlResolver.Resolve(playUrl);
            if (resolution.Kind == VodPlayKind.Empty)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源剧集地址无效 site={source.SiteName} siteId={source.SiteId} tried={tried} playUrl={playUrl} reason=empty-resolution");
                return null;
            }
            var timeout = Math.Clamp(settings.TimeoutSeconds, 3, 30);
            if (resolution.Kind == VodPlayKind.Direct)
            {
                _ = VodHttpClient.WarmMediaHostAsync(playUrl);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源直链可用 site={source.SiteName} siteId={source.SiteId} tried={tried} line={lineIndex} episode={episodeIndex} playUrl={playUrl}");
                return Finish(VodPlayOutcome.Direct, request, source, detail, lineIndex, episodeIndex,
                    playUrl, playUrl, tried, persist: false);
            }

            var extracted = await ResolveExtractedAsync(playUrl, timeout, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(extracted))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源解析成功 site={source.SiteName} siteId={source.SiteId} tried={tried} line={lineIndex} episode={episodeIndex} pageUrl={playUrl} mediaUrl={extracted}");
                return Finish(VodPlayOutcome.Extracted, request, source, detail, lineIndex, episodeIndex,
                    extracted, playUrl, tried, persist: false);
            }

            // Keep the player page as a fallback; PlayAsync only opens it if no candidate succeeds.
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 候选源解析失败，保留播放页回退 site={source.SiteName} siteId={source.SiteId} tried={tried} pageUrl={playUrl}");
            return new VodPlaybackResult(VodPlayOutcome.BrowserOpened, detail, source, lineIndex, episodeIndex,
                null, playUrl, tried);
        }

        async Task<string> ResolveExtractedAsync(string playUrl, int timeout, CancellationToken cancellationToken)
        {
            if (_resolvedPages.TryGetValue(playUrl, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 播放页解析命中缓存 pageUrl={playUrl} mediaUrl={cached.MediaUrl}");
                return cached.MediaUrl;
            }
            var extracted = await _extractUrl(playUrl, timeout, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(extracted))
            {
                StoreResolved(playUrl, extracted);
                _ = VodHttpClient.WarmMediaHostAsync(extracted);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 播放页解析成功 pageUrl={playUrl} mediaUrl={extracted}");
            }
            return extracted ?? string.Empty;
        }

        void StoreResolved(string pageUrl, string mediaUrl)
        {
            if (string.IsNullOrWhiteSpace(pageUrl) || string.IsNullOrWhiteSpace(mediaUrl)) return;
            if (_resolvedPages.Count >= 64)
            {
                foreach (var pair in _resolvedPages.Where(p => p.Value.ExpiresUtc <= DateTime.UtcNow).Take(16).ToList())
                    _resolvedPages.TryRemove(pair.Key, out _);
                if (_resolvedPages.Count >= 64)
                    foreach (var pair in _resolvedPages.OrderBy(p => p.Value.ExpiresUtc).Take(16).ToList())
                        _resolvedPages.TryRemove(pair.Key, out _);
            }
            _resolvedPages[pageUrl] = (mediaUrl, DateTime.UtcNow + ResolvedTtl);
        }

        /// <summary>
        /// Resolves and caches the media URL for a request without starting playback or touching the
        /// browser. Used to prefetch the next episode while the current one plays.
        /// </summary>
        public async Task<bool> PrefetchAsync(VodPlaybackRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) return false;
            var settings = _settingsProvider();
            if (settings == null || !settings.Enabled || !settings.HasEnabledSites || !settings.HasLegalConsent)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取跳过 title={request.Detail?.Title} site={request.Source?.SiteName} reason={(settings == null ? "settings-null" : !settings.Enabled ? "vod-disabled" : !settings.HasEnabledSites ? "no-enabled-sites" : "no-legal-consent")}");
                return false;
            }
            if (VodAdultProtection.IsActive(settings) && request.Detail != null && VodAdultContentFilter.IsAdult(request.Detail))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取跳过 title={request.Detail?.Title} site={request.Source?.SiteName} reason=adult-filter");
                return false;
            }
            try
            {
                var detail = request.Detail ?? await _aggregator.LoadDetailAsync(settings, request.Source, cancellationToken).ConfigureAwait(false);
                if (detail == null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取跳过 title={request.Detail?.Title} site={request.Source?.SiteName} reason=detail-unavailable");
                    return false;
                }
                if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(detail))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取跳过 title={detail.Title} site={request.Source?.SiteName} reason=adult-filter");
                    return false;
                }
                var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
                if (groups.Count == 0)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取跳过 title={detail.Title} site={request.Source?.SiteName} reason=no-lines");
                    return false;
                }
                var lineIndex = Math.Clamp(request.LineIndex, 0, groups.Count - 1);
                var group = groups[lineIndex];
                if (group.Episodes.Count == 0)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取跳过 title={detail.Title} site={request.Source?.SiteName} line={lineIndex} reason=no-episodes");
                    return false;
                }
                var episodeIndex = Math.Clamp(request.EpisodeIndex, 0, group.Episodes.Count - 1);
                var playUrl = group.Episodes[episodeIndex].Url;
                if (string.IsNullOrWhiteSpace(playUrl))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取跳过 title={detail.Title} site={request.Source?.SiteName} line={lineIndex} episode={episodeIndex} reason=empty-play-url");
                    return false;
                }
                var resolution = VodUrlResolver.Resolve(playUrl);
                if (resolution.Kind == VodPlayKind.Direct)
                {
                    StoreResolved(playUrl, playUrl);
                    _ = VodHttpClient.WarmMediaHostAsync(playUrl);
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取成功 title={detail.Title} site={request.Source?.SiteName} line={lineIndex} episode={episodeIndex} outcome=Direct mediaUrl={playUrl}");
                    return true;
                }
                if (resolution.Kind == VodPlayKind.PlayerPage)
                {
                    var timeout = Math.Clamp(settings.TimeoutSeconds, 3, 30);
                    var extracted = await ResolveExtractedAsync(playUrl, timeout, cancellationToken).ConfigureAwait(false);
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取{(string.IsNullOrWhiteSpace(extracted) ? "失败" : "成功")} title={detail.Title} site={request.Source?.SiteName} line={lineIndex} episode={episodeIndex} pageUrl={playUrl} mediaUrl={extracted}");
                    return !string.IsNullOrWhiteSpace(extracted);
                }
                return false;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Prefetch is best effort; the real playback request retries normally.
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预取异常 title={request.Detail?.Title} site={request.Source?.SiteName} error={ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Resolves one explicitly selected source for an embedded player without opening a system
        /// browser or silently switching to another source. The normal <see cref="PlayAsync"/> path is
        /// intentionally left independent so desktop playback behaviour does not change.
        /// </summary>
        public async Task<VodPlaybackResult> ResolveEmbeddedAsync(VodPlaybackRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var settings = _settingsProvider();
            var pageUrl = FirstEpisodeUrl(request.Detail, request.LineIndex, request.EpisodeIndex) ?? request.Detail.PlayUrl;
            var watch = Stopwatch.StartNew();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 开始解析内嵌播放 title={request.Detail?.Title} site={request.Source?.SiteName} siteId={request.Source?.SiteId} line={request.LineIndex} episode={request.EpisodeIndex} pageUrl={pageUrl}");
            if (settings == null || !settings.Enabled || !settings.HasEnabledSites || !settings.HasLegalConsent)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 内嵌播放被阻止 title={request.Detail?.Title} site={request.Source?.SiteName} reason={(settings == null ? "settings-null" : !settings.Enabled ? "vod-disabled" : !settings.HasEnabledSites ? "no-enabled-sites" : "no-legal-consent")} elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(request.Detail))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 内嵌播放被阻止 title={request.Detail?.Title} site={request.Source?.SiteName} reason=adult-filter elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var detail = request.Detail ?? await _aggregator.LoadDetailAsync(settings, request.Source, cancellationToken).ConfigureAwait(false);
            if (detail == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 内嵌播放失败 title={request.Detail?.Title} site={request.Source?.SiteName} siteId={request.Source?.SiteId} reason=detail-unavailable elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 1);
            }
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(detail))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 内嵌播放被阻止 title={detail.Title} site={request.Source?.SiteName} reason=adult-filter elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source, request.LineIndex, request.EpisodeIndex, null, pageUrl, 1);
            }
            var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
            if (groups.Count == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 内嵌播放失败 title={detail.Title} site={request.Source?.SiteName} reason=no-lines elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 1);
            }
            var lineIndex = Math.Clamp(request.LineIndex, 0, groups.Count - 1);
            var group = groups[lineIndex];
            if (group.Episodes.Count == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 内嵌播放失败 title={detail.Title} site={request.Source?.SiteName} line={lineIndex} reason=no-episodes elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source,
                    lineIndex, request.EpisodeIndex, null, pageUrl, 1);
            }
            var episodeIndex = Math.Clamp(request.EpisodeIndex, 0, group.Episodes.Count - 1);
            var playUrl = group.Episodes[episodeIndex].Url;
            if (string.IsNullOrWhiteSpace(playUrl))
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 内嵌播放失败 title={detail.Title} site={request.Source?.SiteName} line={lineIndex} episode={episodeIndex} reason=empty-play-url elapsed={watch.ElapsedMilliseconds}ms");
                return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source,
                    lineIndex, episodeIndex, null, pageUrl, 1);
            }

            var resolution = VodUrlResolver.Resolve(playUrl);
            var timeout = Math.Clamp(settings.TimeoutSeconds, 3, 30);
            if (resolution.Kind == VodPlayKind.Direct)
            {
                _ = VodHttpClient.WarmMediaHostAsync(playUrl);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 内嵌播放解析成功 outcome=Direct title={detail.Title} site={request.Source?.SiteName} line={lineIndex} episode={episodeIndex} mediaUrl={playUrl} elapsed={watch.ElapsedMilliseconds}ms");
                return Finish(VodPlayOutcome.Direct, request, request.Source, detail, lineIndex, episodeIndex,
                    playUrl, playUrl, 1, persist: false);
            }
            if (resolution.Kind == VodPlayKind.PlayerPage)
            {
                var extracted = await ResolveExtractedAsync(playUrl, timeout, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(extracted) && VodUrlResolver.Resolve(extracted).Kind == VodPlayKind.Direct)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 内嵌播放解析成功 outcome=Extracted title={detail.Title} site={request.Source?.SiteName} line={lineIndex} episode={episodeIndex} pageUrl={playUrl} mediaUrl={extracted} elapsed={watch.ElapsedMilliseconds}ms");
                    return Finish(VodPlayOutcome.Extracted, request, request.Source, detail, lineIndex, episodeIndex,
                        extracted, playUrl, 1, persist: false);
                }
            }
            LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 内嵌播放解析失败 title={detail.Title} site={request.Source?.SiteName} line={lineIndex} episode={episodeIndex} pageUrl={playUrl} reason=no-playable-media elapsed={watch.ElapsedMilliseconds}ms");
            return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source, lineIndex, episodeIndex,
                null, playUrl, 1);
        }

        VodPlaybackResult Finish(
            VodPlayOutcome outcome,
            VodPlaybackRequest request,
            VodSourceRef source,
            VodItem detail,
            int lineIndex,
            int episodeIndex,
            string mediaUrl,
            string pageUrl,
            int tried,
            bool persist = true)
        {
            var result = new VodPlaybackResult(outcome, detail, source, lineIndex, episodeIndex,
                mediaUrl, pageUrl, tried);
            if (!persist) return result;
            if (VodAdultProtection.IsActive(_settingsProvider()) && VodAdultContentFilter.IsAdult(detail))
                return result with { Outcome = VodPlayOutcome.Failed, MediaUrl = null, PageUrl = null };

            // Keyed by title: switching to another collection site must keep the episode and the
            // minute the user was at. Keep the previous seconds only when it is the same episode.
            var previous = _resume.Find(detail.Title);
            var seconds = previous != null && previous.EpisodeIndex == episodeIndex ? previous.Seconds : 0;
            _resume.Save(detail.Title, detail.SiteId, detail.SiteName, detail.VodId, detail.DetailApiUrl,
                lineIndex, episodeIndex, seconds,
                VodText.ResolveUrl(detail.Pic, detail.DetailApiUrl),
                detail.Year, detail.TypeName, detail.Remarks, detail.Description, detail.CategoryName);

            Started?.Invoke(result);
            return result;
        }

        IEnumerable<(VodSourceRef Source, VodItem? Detail)> BuildCandidates(VodSettings? settings, VodPlaybackRequest request)
        {
            var sources = new List<VodSourceRef>();
            var preferred = request.Source;
            sources.Add(preferred);

            if (settings?.FallbackEnabled != false && request.Detail != null)
            {
                foreach (var source in request.Detail.Sources
                             .Where(s => !string.Equals(s.SiteId, preferred.SiteId, StringComparison.Ordinal))
                             .OrderBy(s => s.SiteOrder))
                {
                    if (sources.Count >= MaxSites) break;
                    sources.Add(source);
                }
            }

            foreach (var source in sources.Take(MaxSites))
            {
                var isPreferred = string.Equals(source.SiteId, preferred.SiteId, StringComparison.Ordinal);
                yield return (source, isPreferred ? request.Detail : null);
            }
        }

        static string? FirstEpisodeUrl(VodItem? detail, int lineIndex, int episodeIndex)
        {
            if (detail == null || string.IsNullOrWhiteSpace(detail.PlayUrl)) return null;
            var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
            if (groups.Count == 0) return null;
            var group = groups[Math.Clamp(lineIndex, 0, groups.Count - 1)];
            if (group.Episodes.Count == 0) return null;
            return group.Episodes[Math.Clamp(episodeIndex, 0, group.Episodes.Count - 1)].Url;
        }

        static bool OpenWithShell(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 浏览器打开失败 url={url} error={ex.Message}");
                return false;
            }
        }
    }
}
