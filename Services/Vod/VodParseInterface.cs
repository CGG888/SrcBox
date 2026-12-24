using System;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Optional third-party parse interface (解析接口). The configured address is combined with the
    /// actual m3u8 URL, e.g. <c>https://host/?url=</c> + <c>https://cdn/a/index.m3u8</c> gives
    /// <c>https://host/?url=https://cdn/a/index.m3u8</c>. Many "parse" sites only return an HTML
    /// player page that runs JS (which mpv cannot execute), so the combined URL is probed first:
    /// a media/playlist reply or media redirect is used directly, an embedded stream in the HTML is
    /// extracted, and anything else falls back to the original m3u8 so playback never breaks.
    /// Empty template = feature off.
    /// </summary>
    public static class VodParseInterface
    {
        public const string Placeholder = "{url}";

        static readonly Regex PlaceholderRegex = new(
            "\\{url\\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly string[] DirectExtensions =
            { ".m3u8", ".mp4", ".flv", ".mkv", ".ts", ".mov", ".m4v", ".webm", ".mp3", ".m4a" };

        /// <summary>Validates a user-entered parse interface address or template.</summary>
        public static bool TryNormalize(string? input, out string normalized)
        {
            normalized = "";
            var raw = (input ?? "").Trim();
            if (raw.Length == 0) return false;
            var probe = PlaceholderRegex.Replace(raw, "x");
            if (!Uri.TryCreate(probe, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
            if (string.IsNullOrWhiteSpace(uri.Host)) return false;
            normalized = raw;
            return true;
        }

        /// <summary>Returns the configured parse interface when one is set and valid.</summary>
        public static bool TryResolve(VodSettings? settings, out string template)
        {
            template = "";
            if (settings == null || string.IsNullOrWhiteSpace(settings.ParseInterfaceUrl)) return false;
            return TryNormalize(settings.ParseInterfaceUrl, out template);
        }

        /// <summary>
        /// Combines the parse interface address/template with the actual m3u8 address, producing the
        /// URL that is requested/played for this interface.
        /// </summary>
        public static string BuildPlayUrl(string template, string sourceUrl)
        {
            var raw = (template ?? "").Trim();
            var source = (sourceUrl ?? "").Trim();
            if (raw.Length == 0 || source.Length == 0) return source;
            if (PlaceholderRegex.IsMatch(raw))
                return PlaceholderRegex.Replace(raw, _ => source);
            if (raw.EndsWith("=", StringComparison.Ordinal) ||
                raw.EndsWith("?", StringComparison.Ordinal) ||
                raw.EndsWith("&", StringComparison.Ordinal) ||
                raw.EndsWith("/", StringComparison.Ordinal))
                return raw + source;
            var separator = raw.Contains('?') ? "&" : "?";
            return raw + separator + "url=" + source;
        }

        /// <summary>
        /// Probes the combined URL and returns an address mpv can actually play: the final URL when
        /// the interface proxies/redirects to media, an embedded m3u8 found in an HTML player page,
        /// or null when the reply is an unplayable HTML shell (caller falls back to the source URL).
        /// </summary>
        public static async Task<string?> ResolveAsync(
            string template, string sourceUrl, int timeoutSeconds, CancellationToken cancellationToken,
            HttpClient? client = null)
        {
            if (string.IsNullOrWhiteSpace(sourceUrl)) return null;
            if (!TryNormalize(template, out var normalized)) return null;
            if (!Uri.TryCreate(sourceUrl.Trim(), UriKind.Absolute, out var sourceUri) ||
                (sourceUri.Scheme != Uri.UriSchemeHttp && sourceUri.Scheme != Uri.UriSchemeHttps))
                return null;

            var combined = BuildPlayUrl(normalized, sourceUrl);
            if (!Uri.TryCreate(combined, UriKind.Absolute, out _)) return null;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));

            try
            {
                var http = client ?? HttpClientService.Instance.Client;
                using var response = await http
                    .GetAsync(combined, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    Diagnostics.Logger.Warn($"[VodParse] 解析接口返回 HTTP {(int)response.StatusCode}，回退原地址");
                    return null;
                }

                var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? combined;
                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (IsDirectMediaType(mediaType))
                    return finalUrl;

                var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                if (body.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
                    return finalUrl;

                if (!string.Equals(finalUrl, combined, StringComparison.OrdinalIgnoreCase) &&
                    IsDirectUrl(finalUrl))
                    return finalUrl;

                var embedded = VodPlayUrlExtractor.ExtractFromHtml(body);
                if (!string.IsNullOrWhiteSpace(embedded)) return embedded;

                Diagnostics.Logger.Warn("[VodParse] 解析接口返回 HTML 播放页（mpv 无法执行脚本），回退原地址");
                return null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Diagnostics.Logger.Warn("[VodParse] 解析接口超时，回退原地址");
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[VodParse] 解析接口请求失败，回退原地址: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        static bool IsDirectMediaType(string mediaType)
        {
            if (string.IsNullOrWhiteSpace(mediaType)) return false;
            if (mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
                mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                return true;
            return mediaType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsDirectUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var withoutQuery = url;
            var q = withoutQuery.IndexOf('?');
            if (q >= 0) withoutQuery = withoutQuery.Substring(0, q);
            foreach (var ext in DirectExtensions)
            {
                if (withoutQuery.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
