using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.Vod;

namespace LibmpvIptvClient.Services.WebRemote.VodWeb
{
    /// <summary>
    /// Proxies VOD posters through short-lived opaque tickets so hotlink-protected artwork still
    /// loads without exposing upstream image URLs or credentials to the browser. Upstream bytes are
    /// cached in memory and on disk (shared with the desktop loader) and concurrent requests for the
    /// same poster are coalesced, so re-rendered cards, retries and the detail sheet never refetch
    /// the same image from a slow collection-site CDN.
    /// </summary>
    public sealed class VodPosterProxy : IDisposable
    {
        static readonly TimeSpan ImageLifetime = TimeSpan.FromHours(6);
        static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);
        static readonly TimeSpan FailureTtl = TimeSpan.FromSeconds(20);
        const int FetchAttempts = 2;
        const int MaxBytes = 8 * 1024 * 1024;
        const long MaxCacheBytes = 96L * 1024 * 1024;
        const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/126.0 Safari/537.36 SrcBox";
        const string AcceptHeader = "image/jpeg,image/png,image/webp,image/*;q=0.8,*/*;q=0.5";

        sealed class CachedPoster
        {
            public CachedPoster(byte[] bytes, string contentType)
            {
                Bytes = bytes;
                ContentType = contentType;
                LastUsedUtc = DateTime.UtcNow;
            }

            public byte[] Bytes { get; }
            public string ContentType { get; }
            public DateTime LastUsedUtc { get; set; }
        }

        readonly HttpClient _http;
        readonly bool _useDiskCache;
        readonly ConcurrentDictionary<string, (string Url, DateTime ExpiresUtc)> _tickets = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, (string Id, DateTime ExpiresUtc)> _images = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, CachedPoster> _cache = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, Task<CachedPoster?>> _inflight = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, DateTime> _failures = new(StringComparer.Ordinal);
        long _cacheBytes;

        public VodPosterProxy(HttpMessageHandler? handler = null, bool useDiskCache = true)
        {
            _useDiskCache = useDiskCache;
            handler ??= new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        }

        public string Issue(string? upstreamUrl)
        {
            if (!IsHttpUrl(upstreamUrl))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 封面票据创建失败 reason=invalid_url url={upstreamUrl ?? ""}");
                return "";
            }
            if (_images.TryGetValue(upstreamUrl!, out var existing) && existing.ExpiresUtc > DateTime.UtcNow)
            {
                Diagnostics.Logger.Debug($"[WebRemote] 封面票据复用 ticket={existing.Id} url={upstreamUrl}");
                return "/vod/poster/" + existing.Id;
            }
            Prune();
            var id = NewId();
            var expires = DateTime.UtcNow + ImageLifetime;
            if (_images.Count > 1200)
            {
                foreach (var pair in _images.Where(p => p.Value.ExpiresUtc <= DateTime.UtcNow).Take(400).ToList())
                    _images.TryRemove(pair.Key, out _);
            }
            _images[upstreamUrl!] = (id, expires);
            _tickets[id] = (upstreamUrl!, expires);
            Diagnostics.Logger.Debug($"[WebRemote] 封面票据已创建 ticket={id} url={upstreamUrl}");
            return "/vod/poster/" + id;
        }

        void Prune()
        {
            foreach (var pair in _tickets)
                if (pair.Value.ExpiresUtc <= DateTime.UtcNow) _tickets.TryRemove(pair.Key, out _);
            foreach (var pair in _images)
                if (pair.Value.ExpiresUtc <= DateTime.UtcNow) _images.TryRemove(pair.Key, out _);
        }

        /// <summary>Relays an issued poster URL; all other ticket values are rejected.</summary>
        public async Task ServeAsync(Stream output, string ticketId, bool headOnly, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(ticketId) || ticketId.Length > 64 || !_tickets.TryGetValue(ticketId, out var ticket)
                || ticket.ExpiresUtc <= DateTime.UtcNow || !IsHttpUrl(ticket.Url))
            {
                Diagnostics.Logger.Debug($"[WebRemote] 封面代理拒绝请求 reason=ticket_invalid ticket={ticketId} head={headOnly}");
                await WriteTextAsync(output, 404, "Not Found", "Not found", ct, headOnly).ConfigureAwait(false);
                return;
            }

            try
            {
                var poster = await GetPosterAsync(ticket.Url, ct).ConfigureAwait(false);
                if (poster == null)
                {
                    Diagnostics.Logger.Debug($"[WebRemote] 封面代理失败 reason=poster_unavailable ticket={ticketId} url={ticket.Url}");
                    await WriteTextAsync(output, 404, "Not Found", "Poster unavailable", ct, headOnly).ConfigureAwait(false);
                    return;
                }

                var headers = new StringBuilder();
                headers.Append("HTTP/1.1 200 OK\r\n");
                headers.Append($"Content-Type: {SanitizeHeader(poster.ContentType)}\r\n");
                headers.Append("Connection: close\r\n");
                headers.Append("Cache-Control: private, max-age=21600\r\n");
                headers.Append("X-Content-Type-Options: nosniff\r\n");
                headers.Append($"Content-Length: {poster.Bytes.Length}\r\n");
                headers.Append("\r\n");
                await output.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), ct).ConfigureAwait(false);
                if (headOnly)
                {
                    await output.FlushAsync(ct).ConfigureAwait(false);
                    return;
                }
                await output.WriteAsync(poster.Bytes, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
                Diagnostics.Logger.Debug($"[WebRemote] 封面代理成功 ticket={ticketId} bytes={poster.Bytes.Length} contentType={poster.ContentType} url={ticket.Url}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[WebRemote] 封面代理失败 ticket={ticketId} url={ticket.Url} error={ex.GetType().Name}: {ex.Message}");
                try { await WriteTextAsync(output, 502, "Bad Gateway", "Poster unavailable", ct, headOnly).ConfigureAwait(false); }
                catch { }
            }
        }

        async Task<CachedPoster?> GetPosterAsync(string url, CancellationToken ct)
        {
            if (_cache.TryGetValue(url, out var cached))
            {
                cached.LastUsedUtc = DateTime.UtcNow;
                Diagnostics.Logger.Debug($"[WebRemote] 封面命中内存缓存 url={url}");
                return cached;
            }

            if (_useDiskCache && VodPosterDiskCache.TryRead(url, out var disk))
            {
                var poster = new CachedPoster(disk, VodPosterDiskCache.SniffContentType(disk) ?? "image/jpeg");
                Store(url, poster);
                Diagnostics.Logger.Debug($"[WebRemote] 封面命中磁盘缓存 bytes={poster.Bytes.Length} url={url}");
                return poster;
            }

            if (_failures.TryGetValue(url, out var retryAfter))
            {
                if (retryAfter > DateTime.UtcNow)
                {
                    Diagnostics.Logger.Debug($"[WebRemote] 封面获取跳过 reason=recent_failure retryIn={(int)Math.Max(0, (retryAfter - DateTime.UtcNow).TotalSeconds)}s url={url}");
                    return null;
                }
                _failures.TryRemove(url, out _);
            }

            // One upstream fetch serves every concurrent browser request for the same poster; the
            // fetch is not tied to a single client connection so a disconnect cannot abort the cache fill.
            var fetch = _inflight.GetOrAdd(url, _ => FetchAndStoreAsync(url));
            try
            {
                return await fetch.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                Diagnostics.Logger.Debug($"[WebRemote] 封面等待并发获取失败 url={url}");
                return null;
            }
        }

        async Task<CachedPoster?> FetchAndStoreAsync(string url)
        {
            try
            {
                var poster = await FetchAsync(url).ConfigureAwait(false);
                if (poster == null)
                {
                    _failures[url] = DateTime.UtcNow + FailureTtl;
                    return null;
                }
                Store(url, poster);
                if (_useDiskCache)
                {
                    var payload = poster.Bytes;
                    _ = Task.Run(() => VodPosterDiskCache.Write(url, payload));
                }
                return poster;
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[WebRemote] 封面获取异常 url={url} error={ex.GetType().Name}: {ex.Message}");
                _failures[url] = DateTime.UtcNow + FailureTtl;
                return null;
            }
            finally
            {
                _inflight.TryRemove(url, out _);
            }
        }

        async Task<CachedPoster?> FetchAsync(string url)
        {
            for (var attempt = 1; attempt <= FetchAttempts; attempt++)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(AttemptTimeout);
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                    request.Headers.TryAddWithoutValidation("Accept", AcceptHeader);
                    // Douban's image CDN rejects hotlinks without a same-origin referer (HTTP 418);
                    // the retry drops it for CDNs whose hotlink rules dislike a mismatched referer.
                    if (attempt == 1 && Uri.TryCreate(url, UriKind.Absolute, out var posterUri))
                        request.Headers.TryAddWithoutValidation("Referer", posterUri.GetLeftPart(UriPartial.Authority) + "/");
                    using var upstream = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    var status = (int)upstream.StatusCode;
                    var declared = upstream.Content.Headers.ContentType?.MediaType ?? "";
                    if (status < 200 || status >= 300)
                    {
                        if (attempt < FetchAttempts && IsTransient(upstream.StatusCode))
                        {
                            Diagnostics.Logger.Debug($"[WebRemote] 封面获取重试 url={url} attempt={attempt} status={status}");
                            await Task.Delay(150).ConfigureAwait(false);
                            continue;
                        }
                        Diagnostics.Logger.Warn($"[WebRemote] 封面获取失败 url={url} status={status} attempt={attempt}");
                        return null;
                    }
                    if (IsRejectedMediaType(declared))
                    {
                        Diagnostics.Logger.Debug($"[WebRemote] 封面获取失败 reason=unsupported_media_type url={url} contentType={declared}");
                        return null;
                    }
                    var length = upstream.Content.Headers.ContentLength ?? 0;
                    if (length > MaxBytes)
                    {
                        Diagnostics.Logger.Debug($"[WebRemote] 封面获取失败 reason=too_large url={url} contentLength={length}");
                        return null;
                    }

                    var bytes = await ReadBodyAsync(upstream.Content, timeout.Token).ConfigureAwait(false);
                    if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes)
                    {
                        Diagnostics.Logger.Debug($"[WebRemote] 封面获取失败 reason=empty_or_oversize url={url} bytes={bytes?.Length ?? 0}");
                        return null;
                    }

                    // Cheap collection-site CDNs often label images as application/octet-stream or
                    // send no content type at all. Trust the magic bytes there instead of rejecting
                    // artwork the browser could display perfectly well.
                    var sniffed = VodPosterDiskCache.SniffContentType(bytes);
                    string contentType;
                    if (declared.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) contentType = declared;
                    else if (sniffed != null) contentType = sniffed;
                    else return null;
                    Diagnostics.Logger.Debug($"[WebRemote] 封面下载成功 url={url} attempt={attempt} bytes={bytes.Length} contentType={contentType}");
                    return new CachedPoster(bytes, contentType);
                }
                catch (OperationCanceledException)
                {
                    Diagnostics.Logger.Debug($"[WebRemote] 封面获取超时 url={url} attempt={attempt}");
                    if (attempt < FetchAttempts) await Task.Delay(150).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Diagnostics.Logger.Warn($"[WebRemote] 封面获取异常 url={url} attempt={attempt} error={ex.GetType().Name}: {ex.Message}");
                    if (attempt < FetchAttempts) await Task.Delay(150).ConfigureAwait(false);
                }
            }
            return null;
        }

        static async Task<byte[]?> ReadBodyAsync(HttpContent content, CancellationToken ct)
        {
            using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[32 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxBytes) return null;
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }

        static bool IsRejectedMediaType(string mediaType)
        {
            if (string.IsNullOrWhiteSpace(mediaType)) return false;
            if (mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return false;
            return mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                   || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
                   || mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase)
                   || mediaType.Contains("html", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsTransient(System.Net.HttpStatusCode status) =>
            status is System.Net.HttpStatusCode.Forbidden
                   or System.Net.HttpStatusCode.RequestTimeout
                   or System.Net.HttpStatusCode.TooManyRequests
            || (int)status >= 500;

        void Store(string url, CachedPoster poster)
        {
            if (!_cache.TryAdd(url, poster)) return;
            Interlocked.Add(ref _cacheBytes, poster.Bytes.Length);
            if (Interlocked.Read(ref _cacheBytes) <= MaxCacheBytes) return;

            // Evict the least recently used half so a long session browsing many sites stays bounded.
            foreach (var pair in _cache.ToArray().OrderBy(p => p.Value.LastUsedUtc).ToList())
            {
                if (Interlocked.Read(ref _cacheBytes) <= MaxCacheBytes / 2) break;
                if (_cache.TryRemove(pair.Key, out var removed))
                    Interlocked.Add(ref _cacheBytes, -removed.Bytes.Length);
            }
        }

        public static bool IsHttpUrl(string? value)
            => !string.IsNullOrWhiteSpace(value)
               && Uri.TryCreate(value, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(uri.Host);

        static string SanitizeHeader(string value) => value.Replace("\r", "").Replace("\n", "");

        static string NewId()
        {
            var bytes = RandomNumberGenerator.GetBytes(18);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        static async Task WriteTextAsync(Stream output, int status, string reason, string body, CancellationToken ct, bool headOnly)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            var header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\n\r\n";
            await output.WriteAsync(Encoding.ASCII.GetBytes(header), ct).ConfigureAwait(false);
            if (!headOnly) await output.WriteAsync(bytes, ct).ConfigureAwait(false);
            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Dispose()
        {
            Diagnostics.Logger.Debug("[WebRemote] 封面代理已释放");
            _http.Dispose();
        }
    }
}
