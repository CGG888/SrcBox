using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public class ChannelService
    {
        HttpClient _http => HttpClientService.Instance.Client;
        readonly M3UParser _m3u;
        readonly TxtParser _txt;
        readonly IptvCheckerClient _checker;
        readonly GatewayPlaylistClient _gatewayPlaylist = new GatewayPlaylistClient();
        readonly M3UCacheService _cache;

        /// <summary>Structured failure of the latest gateway-source load; None for ordinary sources.</summary>
        public GatewayPlaylistFailure LastGatewayFailure { get; private set; } = GatewayPlaylistFailure.None;
        public bool LastLoadUsedGatewayPipeline { get; private set; }
        public ChannelService(M3UParser m3u, IptvCheckerClient checker)
            : this(m3u, checker, M3UCacheService.Instance)
        {
        }

        internal ChannelService(M3UParser m3u, IptvCheckerClient checker, M3UCacheService cache)
        {
            _m3u = m3u;
            _txt = new TxtParser();
            _checker = checker;
            _cache = cache;
        }
        public async Task<(List<Channel> channels, string? tvgUrl)> LoadChannelsAsync(
            string? m3uUrl, bool m3uPriority, bool forceRefresh = false)
        {
            LastGatewayFailure = GatewayPlaylistFailure.None;
            LastLoadUsedGatewayPipeline = false;
            var fromM3u = new List<Channel>();
            var gatewayFailed = false;
            var cacheFallbackAllowed = false;
            if (!string.IsNullOrWhiteSpace(m3uUrl))
            {
                try
                {
                    if (Uri.TryCreate(m3uUrl, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                    {
                        bool cacheEnabled = AppSettings.Current?.EnableM3uCache ?? true;
                        bool isTxt = IsTxtUrl(m3uUrl);
                        var gatewaySource = AppSettings.Current?.SavedSources?
                            .FirstOrDefault(s => s.Gateway != null && string.Equals(s.Url, m3uUrl, StringComparison.OrdinalIgnoreCase));
                        if (gatewaySource?.Gateway != null)
                        {
                            LastLoadUsedGatewayPipeline = true;
                            var gatewayResult = await LoadGatewayPlaylistAsync(gatewaySource, u, cacheEnabled, forceRefresh).ConfigureAwait(false);
                            fromM3u = gatewayResult.channels;
                            foreach (var gatewayChannel in fromM3u) gatewayChannel.OwnerSourceId = gatewaySource.Id;
                            _m3u.TvgUrl = gatewayResult.tvgUrl;
                            LastGatewayFailure = gatewayResult.failure;
                            gatewayFailed = gatewayResult.failure != GatewayPlaylistFailure.None;
                        }
                        else if (cacheEnabled && !forceRefresh)
                        {
                            cacheFallbackAllowed = true;
                            var (cached, fromCache, cachedTvgUrl) = await _cache.LoadFromCacheAsync(m3uUrl).ConfigureAwait(false);
                            if (cached != null && cached.Count > 0)
                            {
                                fromM3u = cached;
                                if (!string.IsNullOrEmpty(cachedTvgUrl))
                                {
                                    _m3u.TvgUrl = cachedTvgUrl;
                                }
                            }
                            else
                            {
                                fromM3u = isTxt
                                    ? await _txt.ParseFromUrlAsync(m3uUrl).ConfigureAwait(false)
                                    : await _m3u.ParseFromUrlAsync(m3uUrl).ConfigureAwait(false);
                                if (fromM3u.Count > 0)
                                {
                                    await _cache.SaveToCacheAsync(m3uUrl, fromM3u, null, null, _m3u.TvgUrl).ConfigureAwait(false);
                                }
                            }
                        }
                        else
                        {
                            fromM3u = isTxt
                                ? await _txt.ParseFromUrlAsync(m3uUrl).ConfigureAwait(false)
                                : await _m3u.ParseFromUrlAsync(m3uUrl).ConfigureAwait(false);
                            if (cacheEnabled && fromM3u.Count > 0)
                            {
                                await _cache.SaveToCacheAsync(m3uUrl, fromM3u, null, null, _m3u.TvgUrl).ConfigureAwait(false);
                            }
                        }
                    }
                    else if (System.IO.File.Exists(m3uUrl))
                    {
                        bool cacheEnabled = AppSettings.Current?.EnableM3uCache ?? true;
                        bool isTxt = IsTxtFile(m3uUrl);

                        if (cacheEnabled && !forceRefresh)
                        {
                            cacheFallbackAllowed = true;
                            var (cached, fromCache, cachedTvgUrl) = await _cache.LoadFromCacheAsync(m3uUrl).ConfigureAwait(false);
                            if (cached != null && cached.Count > 0)
                            {
                                fromM3u = cached;
                                if (!string.IsNullOrEmpty(cachedTvgUrl))
                                {
                                    _m3u.TvgUrl = cachedTvgUrl;
                                }
                            }
                            else
                            {
                                fromM3u = isTxt
                                    ? await _txt.ParseFromPathAsync(m3uUrl).ConfigureAwait(false)
                                    : await _m3u.ParseFromPathAsync(m3uUrl).ConfigureAwait(false);
                                if (fromM3u.Count > 0)
                                {
                                    var fileInfo = new System.IO.FileInfo(m3uUrl);
                                    await _cache.SaveToCacheAsync(m3uUrl, fromM3u, null, fileInfo.LastWriteTimeUtc.ToString("O"), _m3u.TvgUrl).ConfigureAwait(false);
                                }
                            }
                        }
                        else
                        {
                            fromM3u = isTxt
                                ? await _txt.ParseFromPathAsync(m3uUrl).ConfigureAwait(false)
                                : await _m3u.ParseFromPathAsync(m3uUrl).ConfigureAwait(false);
                            if (cacheEnabled && fromM3u.Count > 0)
                            {
                                var fileInfo = new System.IO.FileInfo(m3uUrl);
                                await _cache.SaveToCacheAsync(m3uUrl, fromM3u, null, fileInfo.LastWriteTimeUtc.ToString("O"), _m3u.TvgUrl).ConfigureAwait(false);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (LastLoadUsedGatewayPipeline)
                    {
                        LastGatewayFailure = GatewayPlaylistFailure.InvalidPlaylist;
                        gatewayFailed = true;
                        _m3u.TvgUrl = "";
                    }
                    LibmpvIptvClient.Diagnostics.Logger.Error("[ChannelService] M3U/TXT 加载失败: " + ex.Message);
                }
            }
            LibmpvIptvClient.Diagnostics.Logger.Info("M3U频道数量 " + fromM3u.Count);
            if (gatewayFailed)
            {
                // A broken credential/malformed protected playlist must not silently degrade to a
                // checker-only channel list and must not be overwritten in the cache.
                LibmpvIptvClient.Diagnostics.Logger.Warn("[ChannelService] Gateway M3U 加载失败: " + LastGatewayFailure);
                return (new List<Channel>(), _m3u.TvgUrl);
            }
            if (fromM3u.Count == 0 && cacheFallbackAllowed && !string.IsNullOrWhiteSpace(m3uUrl))
            {
                // The expired cache triggered a refresh, but the new download failed or parsed empty.
                // Keep the last complete snapshot so a transient network/CDN problem does not empty
                // the channel list; explicit force-refresh still reports failure instead of hiding it.
                var (stale, _, staleTvgUrl) = await _cache.LoadLastGoodCacheAsync(m3uUrl).ConfigureAwait(false);
                if (stale != null && stale.Count > 0)
                {
                    fromM3u = stale;
                    if (!string.IsNullOrEmpty(staleTvgUrl)) _m3u.TvgUrl = staleTvgUrl;
                    LibmpvIptvClient.Diagnostics.Logger.Warn("[ChannelService] 刷新失败，已回退到上一份有效缓存");
                }
            }
            LibmpvIptvClient.Diagnostics.Logger.Info("M3U频道数量 " + fromM3u.Count);
            if (fromM3u.Count > 0)
            {
                ApplyCustomLogoPattern(fromM3u);
                try
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info("[ChannelService] Calling LogoCacheService.WarmupAndSwapAsync...");
                    _ = LibmpvIptvClient.Services.LogoCacheService.Instance.WarmupAndSwapAsync(fromM3u);
                }
                catch (Exception ex)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Error("[ChannelService] LogoCacheService call failed: " + ex.Message);
                }
                return (fromM3u, _m3u.TvgUrl);
            }
            var fromChecker = new List<Channel>();
            try
            {
                if (_checker != null && _checker.IsConfigured)
                {
                    fromChecker = await _checker.LoadChannelsAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error("[ChannelService] Checker 频道加载失败: " + ex.Message);
            }
            LibmpvIptvClient.Diagnostics.Logger.Info("后端频道数量 " + fromChecker.Count);
            var merged = MergeChannels(fromM3u, fromChecker, m3uPriority);

            ApplyCustomLogoPattern(merged);

            try
            {
                _ = LibmpvIptvClient.Services.LogoCacheService.Instance.WarmupAndSwapAsync(merged);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error("[ChannelService] LogoCacheService 异步预热失败: " + ex.Message);
            }
            return (merged, _m3u.TvgUrl);
        }

        async Task<(List<Channel> channels, string tvgUrl, GatewayPlaylistFailure failure)> LoadGatewayPlaylistAsync(
            M3uSource source, Uri canonicalUri, bool cacheEnabled, bool forceRefresh)
        {
            var binding = source.Gateway!;
            if (!GatewayUrlPolicy.TryGetHttpUri(source.Url, out var checkedUri) ||
                !GatewayUrlPolicy.IsSameOrigin(checkedUri, binding.Origin))
                return (new List<Channel>(), "", GatewayPlaylistFailure.InvalidPlaylist);

            // A protected rtp2httpd source must revalidate its credential on every cold start.
            // Serving a sanitized playlist from disk would keep a revoked/rotated token looking
            // valid indefinitely, so protected rtp2httpd deliberately bypasses the playlist cache.
            bool privateRtp = binding.Type == GatewayType.Rtp2Httpd &&
                (binding.RequiresCredential || !string.IsNullOrEmpty(binding.ProtectedToken));
            // A protected gateway's playlist must never be served from (or left on) disk, even when
            // the playlist cache is disabled; remove stale entries regardless of cacheEnabled.
            if (privateRtp) _cache.RemoveCache(source.Url);
            bool mayCache = cacheEnabled && !privateRtp;
            if (mayCache && !forceRefresh)
            {
                var (cached, _, cachedTvgUrl) = await _cache.LoadFromCacheAsync(source.Url).ConfigureAwait(false);
                if (cached != null && cached.Count > 0)
                {
                    // Caches written by pre-hardening builds may still contain gateway query
                    // credentials; re-sanitize defensively before exposing or resaving them.
                    GatewayPlaylistNormalizer.SanitizeChannels(cached, checkedUri, binding.Type);
                    var safeTvg = GatewayPlaylistNormalizer.NormalizeEpgUrl(cachedTvgUrl, checkedUri, binding.Type);
                    // Overwrite pre-hardening cache entries instead of leaving raw credential
                    // bearing URLs on disk after a successful defensive sanitize.
                    await _cache.SaveToCacheAsync(
                        source.Url, cached, null, null, safeTvg).ConfigureAwait(false);
                    return (cached, safeTvg, GatewayPlaylistFailure.None);
                }
            }

            var fetch = binding.Type == GatewayType.Rtp2Httpd
                ? await _gatewayPlaylist.FetchAsync(binding, checkedUri, System.Threading.CancellationToken.None).ConfigureAwait(false)
                : await _gatewayPlaylist.FetchOmniAsync(checkedUri, System.Threading.CancellationToken.None).ConfigureAwait(false);
            if (!fetch.Success)
                return (new List<Channel>(), "", fetch.Failure);
            if (mayCache && fetch.Channels.Count > 0)
            {
                await _cache.SaveToCacheAsync(
                    source.Url, fetch.Channels, null, null, fetch.SafeTvgUrl).ConfigureAwait(false);
            }
            return (fetch.Channels, fetch.SafeTvgUrl, GatewayPlaylistFailure.None);
        }
        /// <summary>
        /// Fills missing channel logos from the configured "{name}" url template. Applied to every
        /// source (m3u, txt, cached) so a template actually takes effect. The name is
        /// percent-encoded because logo repositories use raw channel names including '+' and CJK.
        /// </summary>
        static void ApplyCustomLogoPattern(List<Channel> channels)
        {
            var pattern = AppSettings.Current?.CustomLogoUrl;
            if (string.IsNullOrWhiteSpace(pattern) || !pattern!.Contains("{name}", StringComparison.OrdinalIgnoreCase))
                return;

            foreach (var ch in channels)
            {
                if (!string.IsNullOrWhiteSpace(ch.Logo) || string.IsNullOrWhiteSpace(ch.Name)) continue;
                try
                {
                    // Try the repository's own naming first (cleaned name) and keep the raw name as a
                    // fallback for repositories that use it verbatim.
                    var candidates = Helpers.LogoNameCleaner.Candidates(ch.Name);
                    if (candidates.Count == 0) continue;

                    ch.Logo = pattern.Replace("{name}", Uri.EscapeDataString(candidates[0]), StringComparison.OrdinalIgnoreCase);

                    ch.LogoAlternates.Clear();
                    for (int i = 1; i < candidates.Count; i++)
                    {
                        ch.LogoAlternates.Add(pattern.Replace("{name}", Uri.EscapeDataString(candidates[i]), StringComparison.OrdinalIgnoreCase));
                    }
                }
                catch { }
            }
        }

        List<Channel> MergeChannels(List<Channel> a, List<Channel> b, bool aPriority)
        {
            var map = new Dictionary<string, Channel>(StringComparer.OrdinalIgnoreCase);
            var nameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void mergeSources(Channel dst, Channel src)
            {
                if (src.Tag != null && dst.Tag == null) dst.Tag = src.Tag;
                if (string.IsNullOrWhiteSpace(dst.Catchup) && !string.IsNullOrWhiteSpace(src.Catchup)) dst.Catchup = src.Catchup;
                if (string.IsNullOrWhiteSpace(dst.CatchupSource) && !string.IsNullOrWhiteSpace(src.CatchupSource)) dst.CatchupSource = src.CatchupSource;
                if (!dst.CatchupSupported.HasValue && src.CatchupSupported.HasValue) dst.CatchupSupported = src.CatchupSupported;
                if (src.Sources != null)
                {
                    foreach (var s in src.Sources)
                    {
                        var existing = dst.Sources.FirstOrDefault(x => string.Equals(x.Url, s.Url, StringComparison.OrdinalIgnoreCase));
                        if (existing == null)
                        {
                            dst.Sources.Add(s);
                        }
                        else
                        {
                            if (string.IsNullOrWhiteSpace(existing.CatchupSource) && !string.IsNullOrWhiteSpace(s.CatchupSource))
                                existing.CatchupSource = s.CatchupSource;
                            if (string.IsNullOrWhiteSpace(existing.Catchup) && !string.IsNullOrWhiteSpace(s.Catchup))
                                existing.Catchup = s.Catchup;
                            if (!existing.CatchupSupported.HasValue && s.CatchupSupported.HasValue)
                                existing.CatchupSupported = s.CatchupSupported;
                        }
                    }
                }
            }
            void add(Channel ch)
            {
                if (!map.TryGetValue(ch.Id, out var exist))
                {
                    var nk = (ch.Name + "|" + ch.Group).ToLowerInvariant();
                    if (nameMap.TryGetValue(nk, out var sameId) && map.TryGetValue(sameId, out var same))
                    {
                        var winner = aPriority ? ch : same;
                        var loser = aPriority ? same : ch;
                        winner.Name = string.IsNullOrWhiteSpace(winner.Name) ? loser.Name : winner.Name;
                        winner.Group = string.IsNullOrWhiteSpace(winner.Group) ? loser.Group : winner.Group;
                        winner.Logo = string.IsNullOrWhiteSpace(winner.Logo) ? loser.Logo : winner.Logo;
                        mergeSources(winner, loser);
                        map[winner.Id] = winner;
                        nameMap[nk] = winner.Id;
                    }
                    else
                    {
                        map[ch.Id] = ch;
                        nameMap[(ch.Name + "|" + ch.Group).ToLowerInvariant()] = ch.Id;
                    }
                }
                else
                {
                    var winner = aPriority ? ch : exist;
                    var loser = aPriority ? exist : ch;
                    winner.Name = string.IsNullOrWhiteSpace(winner.Name) ? loser.Name : winner.Name;
                    winner.Group = string.IsNullOrWhiteSpace(winner.Group) ? loser.Group : winner.Group;
                    winner.Logo = string.IsNullOrWhiteSpace(winner.Logo) ? loser.Logo : winner.Logo;
                    mergeSources(winner, loser);
                    map[winner.Id] = winner;
                    nameMap[(winner.Name + "|" + winner.Group).ToLowerInvariant()] = winner.Id;
                }
            }
            if (aPriority)
            {
                foreach (var ch in a) add(ch);
                foreach (var ch in b) add(ch);
            }
            else
            {
                foreach (var ch in b) add(ch);
                foreach (var ch in a) add(ch);
            }
            return map.Values.ToList();
        }

        private static bool IsTxtFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext == ".txt" || ext == ".text";
        }

        private static bool IsTxtUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            try
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    var path = uri.AbsolutePath;
                    if (!string.IsNullOrEmpty(path))
                    {
                        path = path.ToLowerInvariant();
                        if (path.EndsWith("/txt") || path.EndsWith("/text"))
                        {
                            return true;
                        }
                        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                        var extWithoutDot = ext.TrimStart('.');
                        return extWithoutDot == "txt" || extWithoutDot == "text";
                    }
                }
            }
            catch { }
            return false;
        }
    }
}
