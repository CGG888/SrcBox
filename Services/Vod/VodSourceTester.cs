using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>Result of one source probe: latency until headers, and body download throughput.</summary>
    public sealed record VodSourceTestResult(bool Ok, int LatencyMs, long Bytes, double BytesPerSecond, string Error)
    {
        public static VodSourceTestResult Failed(string error, int latencyMs = 0) => new(false, latencyMs, 0, 0, error);
    }

    /// <summary>
    /// Measures one playback source's API latency and download speed. Latency is the time until the
    /// response headers arrive (DNS + connect + TLS + server think time); speed is the body download
    /// rate after the first byte. One request yields both numbers, bounded by a timeout and a byte cap
    /// so probing a slow site never stalls the UI or downloads an unbounded response.
    /// </summary>
    public static class VodSourceTester
    {
        static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(6);
        const int MaxTestBytes = 2 * 1024 * 1024;

        public static async Task<VodSourceTestResult> TestAsync(VodSettings? settings, VodSourceRef source, CancellationToken cancellationToken)
        {
            if (settings == null || source == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 源测速跳过 site={source?.SiteName} siteId={source?.SiteId} kind=api reason=missing-arguments");
                return VodSourceTestResult.Failed("unavailable");
            }
            var site = settings.Sites?.FirstOrDefault(s => string.Equals(s.Id, source.SiteId, StringComparison.Ordinal));
            if (site == null || !site.Enabled || string.IsNullOrWhiteSpace(site.Api))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 源测速跳过 site={source.SiteName} siteId={source.SiteId} kind=api reason={(site == null ? "site-missing" : (!site.Enabled ? "site-disabled" : "empty-api"))}");
                return VodSourceTestResult.Failed("unavailable");
            }
            var url = !string.IsNullOrWhiteSpace(source.VodId)
                ? VodApiUrl.DetailUrl(site.Api, source.VodId)
                : VodApiUrl.CategoryListUrl(site.Api);
            var watch = Stopwatch.StartNew();
            var result = await MeasureAsync(VodHttpClient.Instance, url, cancellationToken).ConfigureAwait(false);
            LogResult("api", source, url, result, watch.ElapsedMilliseconds);
            return result;
        }

        /// <summary>
        /// Measures the real playback path instead of the metadata API: resolves the episode URL to
        /// an m3u8, fetches the playlist, then downloads the first media segment to report the time
        /// to first byte and the segment throughput. Falls back to the API probe when the page does
        /// not expose a stream so the UI always shows a result.
        /// </summary>
        public static async Task<VodSourceTestResult> TestMediaAsync(
            VodSettings? settings,
            VodSourceRef source,
            string? playUrl,
            CancellationToken cancellationToken)
        {
            if (settings == null || source == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 源测速跳过 site={source?.SiteName} siteId={source?.SiteId} kind=media reason=missing-arguments");
                return VodSourceTestResult.Failed("unavailable");
            }
            if (string.IsNullOrWhiteSpace(playUrl))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 源测速回退API site={source.SiteName} siteId={source.SiteId} reason=empty-play-url");
                return await TestAsync(settings, source, cancellationToken).ConfigureAwait(false);
            }
            var timeout = TimeSpan.FromSeconds(8);
            var watch = Stopwatch.StartNew();
            try
            {
                var mediaUrl = playUrl!;
                if (VodUrlResolver.Resolve(mediaUrl).Kind != VodPlayKind.Direct)
                {
                    mediaUrl = await VodPlayUrlExtractor.ExtractAsync(mediaUrl, Math.Clamp(settings.TimeoutSeconds, 3, 30), cancellationToken).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(mediaUrl))
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 源测速回退API site={source.SiteName} siteId={source.SiteId} pageUrl={playUrl} reason=extract-failed elapsed={watch.ElapsedMilliseconds}ms");
                        return await TestAsync(settings, source, cancellationToken).ConfigureAwait(false);
                    }
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 源测速解析到媒体地址 site={source.SiteName} siteId={source.SiteId} pageUrl={playUrl} mediaUrl={mediaUrl} elapsed={watch.ElapsedMilliseconds}ms");
                }
                var result = await MeasureMediaAsync(VodHttpClient.Instance, mediaUrl, timeout, cancellationToken).ConfigureAwait(false);
                if (result.Ok)
                {
                    LogResult("media", source, mediaUrl, result, watch.ElapsedMilliseconds);
                    return result;
                }
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 源媒体测速失败，回退API测速 site={source.SiteName} siteId={source.SiteId} mediaUrl={mediaUrl} reason={result.Error} elapsed={watch.ElapsedMilliseconds}ms");
                return await TestAsync(settings, source, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 源媒体测速异常 site={source.SiteName} siteId={source.SiteId} playUrl={playUrl} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
                return VodSourceTestResult.Failed("unavailable");
            }
        }

        static void LogResult(string kind, VodSourceRef? source, string url, VodSourceTestResult result, long elapsedMs)
        {
            if (result.Ok)
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 源测速成功 kind={kind} site={source?.SiteName} siteId={source?.SiteId} url={url} latencyMs={result.LatencyMs} bytes={result.Bytes} speedBps={result.BytesPerSecond:0} elapsed={elapsedMs}ms");
            else
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 源测速失败 kind={kind} site={source?.SiteName} siteId={source?.SiteId} url={url} reason={result.Error} elapsed={elapsedMs}ms");
        }

        internal static async Task<VodSourceTestResult> MeasureMediaAsync(
            HttpClient client,
            string mediaUrl,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (client == null || string.IsNullOrWhiteSpace(mediaUrl)) return VodSourceTestResult.Failed("unavailable");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            var totalWatch = Stopwatch.StartNew();
            try
            {
                var playlistUri = new Uri(mediaUrl);
                var playlist = await FetchTextAsync(client, playlistUri, 2 * 1024 * 1024, timeoutCts.Token).ConfigureAwait(false);
                if (playlist == null) return VodSourceTestResult.Failed("http", 0);
                var firstUri = FirstPlaylistUri(playlist, playlistUri);
                if (firstUri == null) return VodSourceTestResult.Failed("no_media", (int)totalWatch.ElapsedMilliseconds);
                // A master playlist points at a variant playlist; follow one level to the media playlist.
                if (firstUri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) && IsMasterPlaylist(playlist))
                {
                    var variant = await FetchTextAsync(client, firstUri, 2 * 1024 * 1024, timeoutCts.Token).ConfigureAwait(false);
                    if (variant == null) return VodSourceTestResult.Failed("http", (int)totalWatch.ElapsedMilliseconds);
                    playlistUri = firstUri;
                    firstUri = FirstPlaylistUri(variant, playlistUri);
                    if (firstUri == null) return VodSourceTestResult.Failed("no_media", (int)totalWatch.ElapsedMilliseconds);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, firstUri);
                request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36");
                var segmentWatch = Stopwatch.StartNew();
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                var ttfbMs = (int)Math.Min(totalWatch.ElapsedMilliseconds, int.MaxValue);
                if (!response.IsSuccessStatusCode) return VodSourceTestResult.Failed("http " + (int)response.StatusCode, ttfbMs);
                var readWatch = Stopwatch.StartNew();
                long total = 0;
                using (var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false))
                {
                    var buffer = new byte[32 * 1024];
                    int read;
                    // Measure the first ~256KB of video data, or stop after 2 seconds of transfer.
                    while (total < 256 * 1024 && readWatch.Elapsed < TimeSpan.FromSeconds(2)
                           && (read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                    }
                }
                var seconds = Math.Max(readWatch.Elapsed.TotalSeconds, 0.05);
                return new VodSourceTestResult(true, ttfbMs, total, total / seconds, string.Empty);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return VodSourceTestResult.Failed("timeout", (int)Math.Min(totalWatch.ElapsedMilliseconds, int.MaxValue));
            }
            catch (HttpRequestException ex)
            {
                return VodSourceTestResult.Failed(ex.StatusCode.HasValue ? "http " + (int)ex.StatusCode.Value : "unavailable", 0);
            }
            catch (Exception)
            {
                return VodSourceTestResult.Failed("unavailable", 0);
            }
        }

        static async Task<string?> FetchTextAsync(HttpClient client, Uri uri, int maxBytes, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while (buffer.Length < maxBytes && (read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false)) > 0)
                buffer.Write(chunk, 0, read);
            return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        }

        static bool IsMasterPlaylist(string text)
            => text.IndexOf("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase) >= 0;

        static Uri? FirstPlaylistUri(string playlist, Uri baseUri)
        {
            using var reader = new StringReader(playlist);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal)) continue;
                if (Uri.TryCreate(baseUri, trimmed, out var resolved)) return resolved;
            }
            return null;
        }

        internal static async Task<VodSourceTestResult> MeasureAsync(
            HttpClient client,
            string url,
            CancellationToken cancellationToken,
            TimeSpan? timeout = null)
        {
            if (client == null || string.IsNullOrWhiteSpace(url)) return VodSourceTestResult.Failed("unavailable");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout ?? DefaultTimeout);
            var watch = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Accept", "application/json,text/xml,*/*;q=0.8");
                using var response = await client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);
                var latencyMs = (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue);
                if (!response.IsSuccessStatusCode)
                    return VodSourceTestResult.Failed("http " + (int)response.StatusCode, latencyMs);

                var downloadWatch = Stopwatch.StartNew();
                long total = 0;
                using (var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false))
                {
                    var buffer = new byte[32 * 1024];
                    int read;
                    while (total < MaxTestBytes
                           && (read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                    }
                }
                // Small JSON payloads finish in a few milliseconds; a short floor keeps the reported
                // rate from swinging wildly on sub-millisecond timer noise.
                var seconds = Math.Max(downloadWatch.Elapsed.TotalSeconds, 0.05);
                return new VodSourceTestResult(true, latencyMs, total, total / seconds, string.Empty);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return VodSourceTestResult.Failed("timeout", (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return VodSourceTestResult.Failed(ex.Message, (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue));
            }
        }

        public static string FormatLatency(int latencyMs) => latencyMs <= 0 ? "—" : latencyMs + " ms";

        public static string FormatSpeed(double bytesPerSecond)
        {
            if (bytesPerSecond <= 0) return "—";
            if (bytesPerSecond >= 1024 * 1024) return (bytesPerSecond / (1024 * 1024)).ToString("0.0") + " MB/s";
            return Math.Max(1, Math.Round(bytesPerSecond / 1024)).ToString("0") + " KB/s";
        }

        /// <summary>good / fair / slow / unknown buckets shared by the desktop and web badges.</summary>
        public static string LatencyQuality(int latencyMs)
            => latencyMs <= 0 ? "unknown" : latencyMs <= 300 ? "good" : latencyMs <= 800 ? "fair" : "slow";

        public static string SpeedQuality(double bytesPerSecond)
            => bytesPerSecond <= 0 ? "unknown" : bytesPerSecond >= 512 * 1024 ? "good" : bytesPerSecond >= 128 * 1024 ? "fair" : "slow";
    }
}
