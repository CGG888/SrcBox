using System;
using System.Collections.Concurrent;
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
        const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

        static readonly ConcurrentDictionary<string, Task<BitmapImage?>> Cache = new(StringComparer.Ordinal);
        static readonly SemaphoreSlim Gate = new(4, 4);

        /// <summary>
        /// Returns a frozen poster bitmap or null. Never throws: a broken poster only falls back to
        /// the card's gradient placeholder.
        /// </summary>
        public static Task<BitmapImage?> GetAsync(string? url, int decodePixelWidth = 240)
        {
            if (string.IsNullOrWhiteSpace(url)) return Task.FromResult<BitmapImage?>(null);
            var absolute = Normalize(url);
            if (absolute == null) return Task.FromResult<BitmapImage?>(null);

            var resolved = DoubanProxyResolver.ResolveImageUrl(absolute, AppSettings.Current?.Vod);
            var key = resolved + "|" + Math.Clamp(decodePixelWidth, 64, 960);
            return LoadOnceAsync(
                Cache.GetOrAdd(key, _ => LoadAsync(resolved, absolute, decodePixelWidth)),
                key, resolved);
        }

        /// <summary>A failed poster is not cached: a later search may succeed after a transient CDN error.</summary>
        static async Task<BitmapImage?> LoadOnceAsync(Task<BitmapImage?> load, string key, string url)
        {
            var bitmap = await load.ConfigureAwait(false);
            if (bitmap == null)
            {
                Cache.TryRemove(key, out _);
                Diagnostics.Logger.Debug($"[Vod] poster unavailable ({url})");
            }
            return bitmap;
        }

        static async Task<BitmapImage?> LoadAsync(string resolvedUrl, string originalUrl, int decodePixelWidth)
        {
            var candidates = string.Equals(resolvedUrl, originalUrl, StringComparison.Ordinal)
                ? new[] { resolvedUrl }
                : new[] { resolvedUrl, originalUrl };
            for (var i = 0; i < candidates.Length; i++)
            {
                var candidate = candidates[i];
            try
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                try
                {
                        var bytes = await DownloadAsync(candidate).ConfigureAwait(false);
                        if (bytes != null) return Decode(bytes, decodePixelWidth);
                }
                finally
                {
                    Gate.Release();
                }
            }
            catch (Exception ex)
            {
                    Diagnostics.Logger.Debug($"[Vod] poster load failed ({candidate}): {ex.Message}");
            }
            }
            return null;
        }

        const int DownloadAttempts = 2;

        static async Task<byte[]?> DownloadAsync(string url)
        {
            Exception? lastError = null;
            for (var attempt = 1; attempt <= DownloadAttempts; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                    request.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/*,*/*;q=0.8");
                    try
                    {
                        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                            request.Headers.TryAddWithoutValidation("Referer", uri.GetLeftPart(UriPartial.Authority) + "/");
                    }
                    catch { }

                    using var response = await HttpClientService.Instance.Client
                        .SendAsync(request, HttpCompletionOption.ResponseContentRead)
                        .ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        Diagnostics.Logger.Debug($"[Vod] poster http {(int)response.StatusCode} ({url})");
                        if (attempt < DownloadAttempts && IsTransient(response.StatusCode))
                        {
                            await Task.Delay(250).ConfigureAwait(false);
                            continue;
                        }
                        return null;
                    }

                    var length = response.Content.Headers.ContentLength ?? 0;
                    if (length > MaxBytes) return null;

                    var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    return bytes.Length == 0 || bytes.Length > MaxBytes ? null : bytes;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    if (attempt < DownloadAttempts)
                        await Task.Delay(250).ConfigureAwait(false);
                }
            }

            if (lastError != null)
                Diagnostics.Logger.Debug($"[Vod] poster load failed ({url}): {lastError.Message}");
            return null;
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
                Diagnostics.Logger.Debug($"[Vod] poster decode failed: {ex.Message}");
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
                Diagnostics.Logger.Debug($"[Vod] webp poster decode failed: {ex.Message}");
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
            var trimmed = url.Trim();
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) return "https:" + trimmed;
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return trimmed;
            return null;
        }

        /// <summary>Drops the whole poster cache (settings change, forced refresh).</summary>
        public static void Clear()
        {
            foreach (var pair in Cache)
                if (pair.Value.IsCompleted) Cache.TryRemove(pair.Key, out _);
        }
    }
}
