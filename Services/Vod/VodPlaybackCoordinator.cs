using System;
using System.Collections.Generic;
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
    /// <remarks>
    /// <see cref="FallbackUrl"/> is the original media URL when <see cref="MediaUrl"/> goes through
    /// the parse interface, so a failed startup can retry the source address directly once.
    /// </remarks>
    public sealed record VodPlaybackResult(
        VodPlayOutcome Outcome,
        VodItem Detail,
        VodSourceRef Source,
        int LineIndex,
        int EpisodeIndex,
        string? MediaUrl,
        string? PageUrl,
        int TriedSites,
        string? FallbackUrl = null);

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
        readonly Func<string, string, int, CancellationToken, Task<string?>> _resolveParse;

        public VodPlaybackCoordinator(
            VodAggregator aggregator,
            VodResumeStore resume,
            Func<VodSettings?>? settingsProvider = null,
            Func<string, bool>? openInBrowser = null,
            Func<string, int, CancellationToken, Task<string>>? extractUrl = null,
            Func<string, string, int, CancellationToken, Task<string?>>? resolveParseUrl = null)
        {
            _aggregator = aggregator ?? throw new ArgumentNullException(nameof(aggregator));
            _resume = resume ?? throw new ArgumentNullException(nameof(resume));
            _settingsProvider = settingsProvider ?? (() => AppSettings.Current.Vod);
            _openInBrowser = openInBrowser ?? OpenWithShell;
            _extractUrl = extractUrl ?? VodPlayUrlExtractor.ExtractAsync;
            _resolveParse = resolveParseUrl ??
                ((template, url, timeout, ct) => VodParseInterface.ResolveAsync(template, url, timeout, ct));
        }

        /// <summary>Raised on the thread that called <see cref="PlayAsync"/> when a URL was resolved.</summary>
        public event Action<VodPlaybackResult>? Started;

        public async Task<VodPlaybackResult> PlayAsync(VodPlaybackRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            var settings = _settingsProvider();
            var pageUrl = FirstEpisodeUrl(request.Detail, request.LineIndex, request.EpisodeIndex) ?? request.Detail.PlayUrl;

            // A site that is disabled must not be played from a stale card: the dock hides itself and
            // the next search no longer returns that site, so fail fast instead of playing an old URL.
            if (settings == null || !settings.Enabled || !settings.HasEnabledSites || !settings.HasLegalConsent)
            {
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(request.Detail))
            {
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }

            if (request.OpenInBrowser)
            {
                if (!string.IsNullOrWhiteSpace(pageUrl)) _openInBrowser(pageUrl);
                return new VodPlaybackResult(VodPlayOutcome.BrowserOpened, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }

            // Safe default: hand the site's own player page to the system browser instead of resolving
            // media URLs inside the app. Built-in playback only runs when the user selected it explicitly.
            if (settings.DefaultPlayMode != VodPlayMode.SmartM3u8)
            {
                if (_openInBrowser(pageUrl))
                {
                    return new VodPlaybackResult(VodPlayOutcome.BrowserOpened, request.Detail, request.Source,
                        request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
                }
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }

            var candidates = BuildCandidates(settings, request);
            var tried = 0;
            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                tried++;

                var detail = candidate.Detail;
                if (detail == null)
                {
                    detail = await _aggregator.LoadDetailAsync(settings, candidate.Source, cancellationToken).ConfigureAwait(false);
                    if (detail == null) continue;
                }
                if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(detail)) continue;

                var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
                if (groups.Count == 0) continue;

                var lineIndex = Math.Clamp(request.LineIndex, 0, groups.Count - 1);
                var group = groups[lineIndex];
                if (group.Episodes.Count == 0) continue;
                var episodeIndex = Math.Clamp(request.EpisodeIndex, 0, group.Episodes.Count - 1);
                var playUrl = group.Episodes[episodeIndex].Url;
                if (string.IsNullOrWhiteSpace(playUrl)) continue;

                var resolution = VodUrlResolver.Resolve(playUrl);
                if (resolution.Kind == VodPlayKind.Empty) continue;
                var timeout = Math.Clamp(settings.TimeoutSeconds, 3, 30);
                var hasParse = VodParseInterface.TryResolve(settings, out var parseTemplate);
                if (resolution.Kind == VodPlayKind.Direct)
                {
                    // Combined parse URL is probed; unusable HTML shells fall back to the direct m3u8.
                    if (hasParse)
                    {
                        var parsed = await TryParseAsync(parseTemplate, playUrl, timeout, cancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(parsed) &&
                            !string.Equals(parsed, playUrl, StringComparison.OrdinalIgnoreCase))
                        {
                            return Finish(VodPlayOutcome.Extracted, request, candidate.Source, detail, lineIndex, episodeIndex,
                                parsed!, playUrl, tried, fallbackUrl: playUrl);
                        }
                    }
                    return Finish(VodPlayOutcome.Direct, request, candidate.Source, detail, lineIndex, episodeIndex,
                        playUrl, playUrl, tried);
                }

                var extracted = await _extractUrl(playUrl, timeout, cancellationToken)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(extracted))
                {
                    if (hasParse)
                    {
                        var parsed = await TryParseAsync(parseTemplate, extracted, timeout, cancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(parsed) &&
                            !string.Equals(parsed, extracted, StringComparison.OrdinalIgnoreCase))
                        {
                            return Finish(VodPlayOutcome.Extracted, request, candidate.Source, detail, lineIndex, episodeIndex,
                                parsed!, playUrl, tried, fallbackUrl: extracted);
                        }
                    }
                    return Finish(VodPlayOutcome.Extracted, request, candidate.Source, detail, lineIndex, episodeIndex,
                        extracted, playUrl, tried);
                }

                // Player page without an extractable stream: open it in the browser instead of failing hard.
                if (_openInBrowser(playUrl))
                {
                    return new VodPlaybackResult(VodPlayOutcome.BrowserOpened, detail, candidate.Source,
                        lineIndex, episodeIndex, null, playUrl, tried);
                }

                return new VodPlaybackResult(VodPlayOutcome.Failed, detail, candidate.Source,
                    lineIndex, episodeIndex, null, playUrl, tried);
            }

            return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                request.LineIndex, request.EpisodeIndex, null, pageUrl, tried);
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
            if (settings == null || !settings.Enabled || !settings.HasEnabledSites || !settings.HasLegalConsent)
            {
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(request.Detail))
            {
                return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                    request.LineIndex, request.EpisodeIndex, null, pageUrl, 0);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var detail = request.Detail ?? await _aggregator.LoadDetailAsync(settings, request.Source, cancellationToken).ConfigureAwait(false);
            if (detail == null) return new VodPlaybackResult(VodPlayOutcome.Failed, request.Detail, request.Source,
                request.LineIndex, request.EpisodeIndex, null, pageUrl, 1);
            if (VodAdultProtection.IsActive(settings) && VodAdultContentFilter.IsAdult(detail))
                return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source, request.LineIndex, request.EpisodeIndex, null, pageUrl, 1);
            var groups = VodPlayUrlParser.Parse(detail.PlayUrl);
            if (groups.Count == 0) return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source,
                request.LineIndex, request.EpisodeIndex, null, pageUrl, 1);
            var lineIndex = Math.Clamp(request.LineIndex, 0, groups.Count - 1);
            var group = groups[lineIndex];
            if (group.Episodes.Count == 0) return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source,
                lineIndex, request.EpisodeIndex, null, pageUrl, 1);
            var episodeIndex = Math.Clamp(request.EpisodeIndex, 0, group.Episodes.Count - 1);
            var playUrl = group.Episodes[episodeIndex].Url;
            if (string.IsNullOrWhiteSpace(playUrl)) return new VodPlaybackResult(VodPlayOutcome.Failed, detail, request.Source,
                lineIndex, episodeIndex, null, pageUrl, 1);

            var resolution = VodUrlResolver.Resolve(playUrl);
            var timeout = Math.Clamp(settings.TimeoutSeconds, 3, 30);
            var hasParse = VodParseInterface.TryResolve(settings, out var parseTemplate);
            if (resolution.Kind == VodPlayKind.Direct)
            {
                if (hasParse)
                {
                    var parsed = await TryParseAsync(parseTemplate, playUrl, timeout, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(parsed) &&
                        !string.Equals(parsed, playUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        return Finish(VodPlayOutcome.Extracted, request, request.Source, detail, lineIndex, episodeIndex,
                            parsed!, playUrl, 1, persist: false, fallbackUrl: playUrl);
                    }
                }
                return Finish(VodPlayOutcome.Direct, request, request.Source, detail, lineIndex, episodeIndex,
                    playUrl, playUrl, 1, persist: false);
            }
            if (resolution.Kind == VodPlayKind.PlayerPage)
            {
                var extracted = await _extractUrl(playUrl, timeout, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(extracted) && VodUrlResolver.Resolve(extracted).Kind == VodPlayKind.Direct)
                {
                    if (hasParse)
                    {
                        var parsed = await TryParseAsync(parseTemplate, extracted, timeout, cancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(parsed) &&
                            !string.Equals(parsed, extracted, StringComparison.OrdinalIgnoreCase))
                        {
                            return Finish(VodPlayOutcome.Extracted, request, request.Source, detail, lineIndex, episodeIndex,
                                parsed!, playUrl, 1, persist: false, fallbackUrl: extracted);
                        }
                    }
                    return Finish(VodPlayOutcome.Extracted, request, request.Source, detail, lineIndex, episodeIndex,
                        extracted, playUrl, 1, persist: false);
                }
            }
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
            bool persist = true,
            string? fallbackUrl = null)
        {
            var result = new VodPlaybackResult(outcome, detail, source, lineIndex, episodeIndex,
                mediaUrl, pageUrl, tried, fallbackUrl);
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

        async Task<string?> TryParseAsync(string template, string playUrl, int timeout, CancellationToken cancellationToken)
        {
            try
            {
                var parsed = await _resolveParse(template, playUrl, timeout, cancellationToken).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(parsed) ? null : parsed.Trim();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[VodParse] 解析接口调用失败，回退原地址: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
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
                Diagnostics.Logger.Warn($"[VodPlayback] open browser failed: {ex.Message}");
                return false;
            }
        }
    }
}
