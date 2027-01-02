using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using SixLabors.ImageSharp.Processing;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Downloads and decodes VOD posters. AppleCMS sites serve posters from arbitrary CDNs that reject
    /// the default HttpClient user agent, and the WPF string-to-ImageSource converter gives no chance
    /// to add headers or to fail gracefully, so posters go through this small cache instead.
    /// </summary>
    public static class VodPosterLoader
    {
        const int MaxEntries = 240;
        const int MaxBytes = 8 * 1024 * 1024;
        /// <summary>Refuse decompression bombs before decoding a remote image into memory.</summary>
        const long MaxPixels = 40L * 1000 * 1000;
        const int DownloadAttempts = 2;
        const int MaxConcurrentDownloads = 8;
        static readonly int MaxConcurrentDecodes = Math.Max(2, Environment.ProcessorCount / 2);
        /// <summary>Per-attempt cap so one dead CDN cannot hold a download slot for the 30s client timeout.</summary>
        static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(8);
        /// <summary>Short negative cache: a failed poster must not be re-requested by every re-render.</summary>
        static readonly TimeSpan FailureTtl = TimeSpan.FromSeconds(45);
        const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";
        // Never advertise image/avif: WIC cannot decode it on stock Windows and ImageSharp 2.x has no
        // AVIF codec, so a CDN honouring it would turn every poster into a placeholder.
        const string AcceptHeader = "image/jpeg,image/png,image/webp,image/*;q=0.8,*/*;q=0.5";

        /// <summary>Decoded bitmaps keyed by resolved URL + decode width.</summary>
        static readonly ConcurrentDictionary<string, Task<BitmapImage?>> Cache = new(StringComparer.Ordinal);
        /// <summary>In-flight raw downloads keyed by resolved URL, so 240px and 400px share one request.</summary>
        static readonly ConcurrentDictionary<string, Task<byte[]?>> Downloads = new(StringComparer.Ordinal);
        static readonly ConcurrentDictionary<string, DateTime> Failures = new(StringComparer.Ordinal);
        static readonly SemaphoreSlim DownloadGate = new(MaxConcurrentDownloads, MaxConcurrentDownloads);
        static readonly SemaphoreSlim DecodeGate = new(MaxConcurrentDecodes, MaxConcurrentDecodes);

        /// <summary>
        /// Returns a frozen poster bitmap or null. Never throws: a broken poster only falls back to
        /// the card's gradient placeholder.
        /// </summary>
        public static Task<BitmapImage?> GetAsync(string? url, int decodePixelWidth = 240)
        {
            if (string.IsNullOrWhiteSpace(url)) return Task.FromResult<BitmapImage?>(null);
            var absolute = Normalize(url);
            if (absolute == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报地址无效，跳过加载 url={url}");
                return Task.FromResult<BitmapImage?>(null);
            }

            var resolved = DoubanProxyResolver.ResolveImageUrl(absolute, AppSettings.Current?.Vod);
            var width = Math.Clamp(decodePixelWidth, 64, 960);
            if (IsRecentFailure(resolved))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报命中失败缓存，跳过加载 url={resolved}");
                return Task.FromResult<BitmapImage?>(null);
            }
            if (Cache.Count > MaxEntries) TrimCache();

            var key = resolved + "|" + width;
            return LoadOnceAsync(
                Cache.GetOrAdd(key, _ => LoadAsync(resolved, absolute, width)),
                key, resolved);
        }

        static void TrimCache()
        {
            var target = MaxEntries - 32;
            foreach (var pair in Cache)
            {
                if (Cache.Count <= target) break;
                if (pair.Value.IsCompleted) Cache.TryRemove(pair.Key, out _);
            }
        }

        /// <summary>A failed poster is kept as a short negative entry so repeated card renders do not retry.</summary>
        static async Task<BitmapImage?> LoadOnceAsync(Task<BitmapImage?> load, string key, string url)
        {
            var bitmap = await load.ConfigureAwait(false);
            if (bitmap == null)
            {
                Cache.TryRemove(key, out _);
                Failures[url] = DateTime.UtcNow + FailureTtl;
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报加载失败，记录短期失败缓存 url={url} ttlSeconds={FailureTtl.TotalSeconds:0}");
            }
            return bitmap;
        }

        static bool IsRecentFailure(string resolvedUrl)
        {
            if (!Failures.TryGetValue(resolvedUrl, out var expires)) return false;
            if (expires > DateTime.UtcNow) return true;
            Failures.TryRemove(resolvedUrl, out _);
            return false;
        }

        static async Task<BitmapImage?> LoadAsync(string resolvedUrl, string originalUrl, int decodePixelWidth)
        {
            try
            {
                var bytes = await GetBytesAsync(resolvedUrl, originalUrl).ConfigureAwait(false);
                if (bytes == null) return null;

                // Decode outside the network gate: WPF decoding is CPU work and must not keep a
                // download slot busy while other cards wait for their turn.
                await DecodeGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    return Decode(bytes, decodePixelWidth);
                }
                finally
                {
                    DecodeGate.Release();
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报加载异常 url={resolvedUrl} error={ex.Message}");
                return null;
            }
        }

        static Task<byte[]?> GetBytesAsync(string resolvedUrl, string originalUrl)
        {
            if (VodPosterDiskCache.TryRead(resolvedUrl, out var cached))
                return Task.FromResult<byte[]?>(cached);
            return Downloads.GetOrAdd(resolvedUrl, _ => DownloadAndStoreAsync(resolvedUrl, originalUrl));
        }

        static async Task<byte[]?> DownloadAndStoreAsync(string resolvedUrl, string originalUrl)
        {
            try
            {
                var bytes = await DownloadAsync(resolvedUrl, originalUrl).ConfigureAwait(false);
                if (bytes != null)
                {
                    var payload = bytes;
                    _ = Task.Run(() => VodPosterDiskCache.Write(resolvedUrl, payload));
                }
                else
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报下载无可用候选 url={resolvedUrl} originalUrl={originalUrl}");
                }
                return bytes;
            }
            finally
            {
                Downloads.TryRemove(resolvedUrl, out _);
            }
        }

        static async Task<byte[]?> DownloadAsync(string resolvedUrl, string originalUrl)
        {
            foreach (var candidate in BuildCandidates(resolvedUrl, originalUrl))
            {
                var bytes = await DownloadCandidateAsync(candidate).ConfigureAwait(false);
                if (bytes != null) return bytes;
            }
            return null;
        }

        static List<string> BuildCandidates(string resolvedUrl, string originalUrl)
        {
            var list = new List<string>(4);
            void Add(string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                if (!list.Contains(value, StringComparer.Ordinal)) list.Add(value);
            }
            Add(resolvedUrl);
            Add(originalUrl);
            Add(UpgradeToHttps(resolvedUrl));
            Add(UpgradeToHttps(originalUrl));
            return list;
        }

        static string? UpgradeToHttps(string url) =>
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url.Substring(7) : null;

        static async Task<byte[]?> DownloadCandidateAsync(string url)
        {
            for (var attempt = 1; attempt <= DownloadAttempts; attempt++)
            {
                try
                {
                    await DownloadGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        using var timeout = new CancellationTokenSource(AttemptTimeout);
                        using var request = new HttpRequestMessage(HttpMethod.Get, url);
                        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                        request.Headers.TryAddWithoutValidation("Accept", AcceptHeader);
                        // First attempt sends the image host as Referer (Douban and most CDNs need it);
                        // the retry drops it for hotlink rules that reject a mismatched Referer.
                        if (attempt == 1)
                        {
                            try
                            {
                                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                                    request.Headers.TryAddWithoutValidation("Referer", uri.GetLeftPart(UriPartial.Authority) + "/");
                            }
                            catch { }
                        }

                        using var response = await HttpClientService.Instance.Client
                            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                            .ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报下载失败 url={url} status={(int)response.StatusCode} attempt={attempt}");
                            if (attempt < DownloadAttempts && IsTransient(response.StatusCode))
                            {
                                await Task.Delay(150).ConfigureAwait(false);
                                continue;
                            }
                            return null;
                        }

                        var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                        if (IsRejectedMediaType(mediaType))
                        {
                            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报内容非图片 url={url} mediaType={mediaType}");
                            return null;
                        }

                        var length = response.Content.Headers.ContentLength ?? 0;
                        if (length > MaxBytes) return null;

                        var bytes = await ReadBodyAsync(response.Content, timeout.Token).ConfigureAwait(false);
                        if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes) return null;
                        // Generic or missing content types are common on cheap CDNs: trust the magic
                        // bytes there, otherwise an HTML error page served with HTTP 200 would only
                        // fail later inside the decoder.
                        if (mediaType.Length == 0 && VodPosterDiskCache.SniffContentType(bytes) == null)
                        {
                            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报内容非图片 url={url} reason=magic-bytes mediaType=empty");
                            return null;
                        }
                        if (!mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                            && VodPosterDiskCache.SniffContentType(bytes) == null)
                        {
                            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报内容非图片 url={url} reason=magic-bytes mediaType={mediaType}");
                            return null;
                        }
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报下载成功 url={url} bytes={bytes.Length} attempt={attempt}");
                        return bytes;
                    }
                    finally
                    {
                        DownloadGate.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报下载超时 url={url} attempt={attempt} attemptTimeoutSeconds={AttemptTimeout.TotalSeconds:0}");
                    if (attempt < DownloadAttempts) await Task.Delay(150).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报下载异常 url={url} attempt={attempt} error={ex.Message}");
                    if (attempt < DownloadAttempts) await Task.Delay(150).ConfigureAwait(false);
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

        internal static BitmapImage? Decode(byte[] bytes, int decodePixelWidth)
        {
            if (IsWebp(bytes)) return DecodeWebp(bytes, decodePixelWidth);

            try
            {
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = Math.Max(decodePixelWidth, 1);
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报解码失败 type=image error={ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// WIC has no WebP codec unless the "Webp Image Extension" package is installed, which is why
        /// Some sources' posters (served from a webp-only CDN) rendered as gradient placeholders. Decode
        /// those with the bundled managed decoder and hand WPF a PNG stream.
        /// </summary>
        static BitmapImage? DecodeWebp(byte[] bytes, int decodePixelWidth)
        {
            try
            {
                // Validate the container header before decoding so an oversized poster cannot allocate
                // its full pixel buffer first; the post-load check below stays as a second line.
                if (!TryReadWebpDimensions(bytes, out var width, out var height)) return null;
                if ((long)width * height > MaxPixels) return null;

                // Pin the decoder to WebP and skip ICC/EXIF/XMP chunks: SrcBox only needs pixels, and
                // metadata parsing is the one ImageSharp 2.1.13 code path SrcBox could otherwise reach.
                using var image = SixLabors.ImageSharp.Image.Load(bytes, new SixLabors.ImageSharp.Formats.Webp.WebpDecoder
                {
                    IgnoreMetadata = true
                });
                if ((long)image.Width * image.Height > MaxPixels) return null;

                var target = Math.Clamp(decodePixelWidth, 64, 960);
                if (image.Width > target)
                    image.Mutate(x => x.Resize(target, 0));

                using var png = new MemoryStream();
                image.Save(png, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
                png.Position = 0;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = png;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报解码失败 type=webp error={ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Reads canvas dimensions from a RIFF/WEBP header (VP8, VP8L or VP8X) without decoding pixels.
        /// Returns false for truncated or unrecognised headers so they are rejected before allocation.
        /// </summary>
        internal static bool TryReadWebpDimensions(byte[] bytes, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (bytes.Length < 25 || !IsWebp(bytes)) return false;

            switch (bytes[12], bytes[13], bytes[14], bytes[15])
            {
                case ((byte)'V', (byte)'P', (byte)'8', (byte)' '):
                    // Lossy bitstream: 3-byte frame tag, 3-byte start code, then 14-bit width/height.
                    if (bytes.Length < 30 || bytes[23] != 0x9D || bytes[24] != 0x01 || bytes[25] != 0x2A) return false;
                    width = (bytes[26] | (bytes[27] << 8)) & 0x3FFF;
                    height = (bytes[28] | (bytes[29] << 8)) & 0x3FFF;
                    break;

                case ((byte)'V', (byte)'P', (byte)'8', (byte)'L'):
                    // Lossless bitstream: signature byte, then 14-bit width-1 and height-1.
                    if (bytes[20] != 0x2F) return false;
                    var bits = bytes[21] | (bytes[22] << 8) | (bytes[23] << 16) | (bytes[24] << 24);
                    width = (bits & 0x3FFF) + 1;
                    height = ((bits >> 14) & 0x3FFF) + 1;
                    break;

                case ((byte)'V', (byte)'P', (byte)'8', (byte)'X'):
                    // Extended container: 24-bit canvas width-1 and height-1 after flags + reserved.
                    if (bytes.Length < 30) return false;
                    width = (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16)) + 1;
                    height = (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16)) + 1;
                    break;

                default:
                    return false;
            }

            return width > 0 && height > 0;
        }

        static bool IsWebp(byte[] bytes) =>
            bytes.Length >= 12
            && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P';

        /// <summary>AppleCMS often reports protocol-relative or root-relative posters.</summary>
        static string? Normalize(string url)
        {
            var trimmed = (url ?? string.Empty).Trim();
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) trimmed = "https:" + trimmed;
            if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            // Some sites store file names with raw spaces, which System.Uri rejects before any
            // request is sent; escape them so those posters still resolve.
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out _))
            {
                var escaped = trimmed.Replace(" ", "%20");
                if (Uri.TryCreate(escaped, UriKind.Absolute, out _)) return escaped;
                return null;
            }
            return trimmed;
        }

        /// <summary>Drops the whole poster cache (settings change, forced refresh).</summary>
        public static void Clear()
        {
            foreach (var pair in Cache)
                if (pair.Value.IsCompleted) Cache.TryRemove(pair.Key, out _);
            Failures.Clear();
            _ = Task.Run(() => VodPosterDiskCache.Clear());
            LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 点播海报缓存已清空 action=clear-cache");
        }
    }
}
