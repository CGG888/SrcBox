using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Provides channel preview thumbnails via rtp2httpd's video snapshot feature.
    /// Uses X-Request-Snapshot HTTP header only — does NOT modify URL query parameters.
    /// Only operates on HTTP/HTTPS (rtp2httpd proxy) URLs; raw UDP/RTP/file URLs return null immediately.
    /// </summary>
    public class ThumbnailPreviewService
    {
        public static ThumbnailPreviewService Instance { get; } = new ThumbnailPreviewService();

        // LRU cache: stream URL -> cached thumbnail
        private readonly ConcurrentDictionary<string, CachedThumbnail> _cache = new ConcurrentDictionary<string, CachedThumbnail>(StringComparer.OrdinalIgnoreCase);

        // Prevent duplicate concurrent requests for the same URL
        private readonly ConcurrentDictionary<string, Task<BitmapImage?>> _pendingRequests = new ConcurrentDictionary<string, Task<BitmapImage?>>(StringComparer.OrdinalIgnoreCase);

        // Dynamic ASYNC concurrency gate for snapshot requests (never blocks the caller —
        // important because preview fetches can start on the UI thread from hover events).
        // The limit is read live from ChannelPreviewMaxConcurrent (1~16) so settings changes
        // take effect immediately. Waiters are released via TCS, not Monitor.Wait.
        private readonly object _slotLock = new object();
        private int _activeSnapshots;
        private readonly Queue<TaskCompletionSource<bool>> _slotWaiters = new();

        private int MaxConcurrent => Math.Max(1, Math.Min(16, AppSettings.Current.ChannelPreviewMaxConcurrent));

        private Task AcquireSlotAsync()
        {
            lock (_slotLock)
            {
                if (_activeSnapshots < MaxConcurrent)
                {
                    _activeSnapshots++;
                    return Task.CompletedTask;
                }
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _slotWaiters.Enqueue(tcs);
                return tcs.Task;
            }
        }

        private void ReleaseSlot()
        {
            lock (_slotLock)
            {
                if (_activeSnapshots > 0) _activeSnapshots--;
                // Grant as many queued waiters as the (possibly changed) limit allows.
                while (_activeSnapshots < MaxConcurrent && _slotWaiters.Count > 0)
                {
                    var tcs = _slotWaiters.Dequeue();
                    _activeSnapshots++;
                    tcs.TrySetResult(true);
                }
            }
        }

        private readonly HttpClient _http;

        // Cache TTL in seconds
        private const int CACHE_TTL_SECONDS = 30;

        // Maximum cached thumbnails
        private const int MAX_CACHE_SIZE = 50;

        private ThumbnailPreviewService()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            _http = new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(5); // Fast fail for preview
        }

        /// <summary>
        /// Gets a preview thumbnail for the given stream URL.
        /// Uses rtp2httpd X-Request-Snapshot HTTP header only (does NOT modify URL).
        /// Returns null if snapshot is unavailable or URL is not a HTTP/HTTPS rtp2httpd proxy URL.
        /// </summary>
        public Task<BitmapImage?> GetPreviewAsync(string streamUrl)
        {
            if (string.IsNullOrWhiteSpace(streamUrl))
            {
                Logger.Debug("[Thumbnail] 预览跳过 reason=empty-url");
                return Task.FromResult<BitmapImage?>(null);
            }
            // Snapshots are unauthenticated HTTP GETs. A protected gateway origin needs its
            // credential, so hover/preload previews are disabled (fail closed) for those URLs.
            if (GatewayPlaybackPolicy.IsProtectedOriginUrl(streamUrl))
            {
                Logger.Debug($"[Thumbnail] 预览跳过 reason=protected-gateway url={streamUrl}");
                return Task.FromResult<BitmapImage?>(null);
            }

            // Check LRU cache first
            if (_cache.TryGetValue(streamUrl, out var cached) && !cached.IsExpired)
            {
                Logger.Debug($"[Thumbnail] 缓存命中 url={streamUrl}");
                return Task.FromResult<BitmapImage?>(cached.Image);
            }

            // Deduplicate concurrent requests for the same URL
            if (_pendingRequests.TryGetValue(streamUrl, out var pending))
            {
                Logger.Debug($"[Thumbnail] 请求去重 url={streamUrl}");
                return pending;
            }
            var task = _pendingRequests.GetOrAdd(streamUrl, url => FetchSnapshotAsync(url));
            return task;
        }

        private async Task<BitmapImage?> FetchSnapshotAsync(string streamUrl)
        {
            if (GatewayPlaybackPolicy.IsProtectedOriginUrl(streamUrl))
            {
                Logger.Debug("[Thumbnail] 快照跳过 reason=protected-gateway");
                return null;
            }
            var sw = Stopwatch.StartNew();
            try
            {
                await AcquireSlotAsync().ConfigureAwait(false);
                try
                {
                    // Double-check cache after acquiring the slot (another request might have populated it)
                    if (_cache.TryGetValue(streamUrl, out var cached) && !cached.IsExpired)
                    {
                        Logger.Debug($"[Thumbnail] 缓存命中（等待后） url={streamUrl}");
                        return cached.Image;
                    }

                    // Only request snapshot for HTTP/HTTPS URLs (rtp2httpd proxy URLs).
                    // Raw UDP/RTP/file URLs are NOT proxy URLs — skip them entirely.
                    if (!streamUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !streamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.Debug($"[Thumbnail] 快照跳过 reason=non-http url={streamUrl}");
                        return null;
                    }

                    // Use X-Request-Snapshot HTTP header ONLY — does NOT modify the URL
                    using var request = new HttpRequestMessage(HttpMethod.Get, streamUrl);
                    request.Headers.TryAddWithoutValidation("X-Request-Snapshot", "1");

                    using var response = await _http.SendAsync(request).ConfigureAwait(false);

                    if (!response.IsSuccessStatusCode)
                    {
                        Logger.Debug($"[Thumbnail] 快照获取失败 url={streamUrl} status={(int)response.StatusCode} elapsed={sw.ElapsedMilliseconds}ms");
                        return null;
                    }

                    var contentType = response.Content.Headers.ContentType?.MediaType;
                    if (string.IsNullOrEmpty(contentType) || !contentType.Contains("image/jpeg", StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.Debug($"[Thumbnail] 快照获取失败 url={streamUrl} reason=content-type contentType={contentType} elapsed={sw.ElapsedMilliseconds}ms");
                        return null;
                    }

                    var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (bytes == null || bytes.Length == 0)
                    {
                        Logger.Debug($"[Thumbnail] 快照获取失败 url={streamUrl} reason=empty-data elapsed={sw.ElapsedMilliseconds}ms");
                        return null;
                    }

                    // Validate minimum JPEG size (SOI marker = 0xFF 0xD8)
                    if (bytes.Length < 2 || bytes[0] != 0xFF || bytes[1] != 0xD8)
                    {
                        Logger.Debug($"[Thumbnail] 快照获取失败 url={streamUrl} reason=invalid-jpeg bytes={bytes.Length} elapsed={sw.ElapsedMilliseconds}ms");
                        return null;
                    }

                    var bitmap = LoadBitmapFromBytes(bytes, streamUrl);
                    if (bitmap != null)
                    {
                        // Evict oldest entries if cache is full
                        EvictIfNeeded();
                        _cache[streamUrl] = new CachedThumbnail(bitmap);
                        Logger.Debug($"[Thumbnail] 快照获取成功 url={streamUrl} bytes={bytes.Length} cached=true elapsed={sw.ElapsedMilliseconds}ms");
                    }
                    return bitmap;
                }
                finally
                {
                    ReleaseSlot();
                }
            }
            catch (TaskCanceledException)
            {
                Logger.Debug($"[Thumbnail] 快照获取超时 url={streamUrl} timeout=5s elapsed={sw.ElapsedMilliseconds}ms");
                return null;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Thumbnail] 快照获取异常 url={streamUrl} error={ex.GetType().Name} message={ex.Message} elapsed={sw.ElapsedMilliseconds}ms");
                return null;
            }
            finally
            {
                _pendingRequests.TryRemove(streamUrl, out _);
            }
        }

        private static BitmapImage? LoadBitmapFromBytes(byte[] bytes, string url)
        {
            try
            {
                using var ms = new System.IO.MemoryStream(bytes);
                // Decode JPEG using BitmapDecoder (more reliable than BitmapImage for network streams)
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapSource source = decoder.Frames[0];

                // Downscale to 160px width to save memory
                if (source.PixelWidth > 160)
                {
                    double scale = 160.0 / source.PixelWidth;
                    source = new TransformedBitmap(source, new System.Windows.Media.ScaleTransform(scale, scale));
                }

                // Convert BitmapSource to BitmapImage (required for BitmapImage-specific features)
                // Write to a MemoryStream as PNG to create a clean bitmap that BitmapImage can decode reliably
                using var outMs = new System.IO.MemoryStream();
                var encoder = new PngBitmapEncoder(); // PNG avoids JPEG recompression artifacts
                encoder.Frames.Add(BitmapFrame.Create(source));
                encoder.Save(outMs);
                outMs.Position = 0;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = outMs;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Thumbnail] 快照解码失败 url={url} error={ex.GetType().Name} message={ex.Message}");
                return null;
            }
        }

        private void EvictIfNeeded()
        {
            // Remove expired entries first, then oldest if still over limit
            var expiredKeys = _cache.Where(kvp => kvp.Value.IsExpired).Select(kvp => kvp.Key).ToList();
            foreach (var key in expiredKeys)
                _cache.TryRemove(key, out _);

            while (_cache.Count > MAX_CACHE_SIZE)
            {
                var oldest = _cache.OrderBy(kvp => kvp.Value.CachedAt).FirstOrDefault();
                if (!string.IsNullOrEmpty(oldest.Key))
                    _cache.TryRemove(oldest.Key, out _);
                else
                    break;
            }
        }

        /// <summary>
        /// Preloads preview thumbnails for the given URLs in the background.
        /// </summary>
        public void Preload(IEnumerable<string> streamUrls)
        {
            var tasks = new List<Task<bool>>();
            int skipped = 0;
            foreach (var url in streamUrls.Take(20))
            {
                if (string.IsNullOrWhiteSpace(url))
                {
                    skipped++;
                    Logger.Debug("[Thumbnail] 预加载跳过 reason=empty-url");
                    continue;
                }
                if (GatewayPlaybackPolicy.IsProtectedOriginUrl(url))
                {
                    skipped++;
                    Logger.Debug($"[Thumbnail] 预加载跳过 reason=protected-gateway url={url}");
                    continue;
                }
                if (_cache.ContainsKey(url))
                {
                    skipped++;
                    Logger.Debug($"[Thumbnail] 预加载跳过 reason=cached url={url}");
                    continue;
                }
                if (_pendingRequests.ContainsKey(url))
                {
                    skipped++;
                    Logger.Debug($"[Thumbnail] 预加载跳过 reason=in-flight url={url}");
                    continue;
                }

                // Fire-and-forget background preload
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        var preview = await GetPreviewAsync(url).ConfigureAwait(false);
                        return preview != null;
                    }
                    catch (Exception ex)
                    {
                        Logger.Debug($"[Thumbnail] 预加载异常 url={url} error={ex.GetType().Name} message={ex.Message}");
                        return false;
                    }
                }));
            }

            if (tasks.Count == 0)
            {
                Logger.Debug($"[Thumbnail] 预加载跳过 total=0 skipped={skipped}");
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                    var ok = results.Count(r => r);
                    var failed = results.Length - ok;
                    if (failed > 0)
                        Logger.Warn($"[Thumbnail] 预加载失败汇总 total={results.Length} ok={ok} failed={failed} skipped={skipped}");
                    else
                        Logger.Debug($"[Thumbnail] 预加载完成 total={results.Length} ok={ok} failed=0 skipped={skipped}");
                }
                catch (Exception ex)
                {
                    Logger.Debug($"[Thumbnail] 预加载汇总异常 error={ex.GetType().Name} message={ex.Message}");
                }
            });
        }

        /// <summary>
        /// Clears the thumbnail cache.
        /// </summary>
        public void ClearCache()
        {
            var count = _cache.Count;
            _cache.Clear();
            Logger.Debug($"[Thumbnail] 缓存已清空 entries={count}");
        }

        private class CachedThumbnail
        {
            public BitmapImage Image { get; }
            public DateTime CachedAt { get; }

            public CachedThumbnail(BitmapImage image)
            {
                Image = image;
                CachedAt = DateTime.UtcNow;
            }

            public bool IsExpired => (DateTime.UtcNow - CachedAt).TotalSeconds > CACHE_TTL_SECONDS;
        }
    }
}
