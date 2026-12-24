using System;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Optional third-party parse interface (解析接口). Users configure a prefix such as
    /// <c>https://host/?url=</c> or a template such as <c>https://host/?url={url}</c>; an empty
    /// value keeps the feature off. The interface is asked for a playable address before the
    /// direct URL is handed to mpv, and a failed/empty answer always falls back to the direct URL
    /// so enabling the interface can never make an otherwise playable source unplayable.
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

        /// <summary>Builds the request URL for a source address, URL-encoding the source once.</summary>
        public static string BuildRequestUrl(string template, string sourceUrl)
        {
            var raw = (template ?? "").Trim();
            var escaped = Uri.EscapeDataString((sourceUrl ?? "").Trim());
            if (PlaceholderRegex.IsMatch(raw))
                return PlaceholderRegex.Replace(raw, _ => escaped);
            if (raw.EndsWith("=", StringComparison.Ordinal) ||
                raw.EndsWith("?", StringComparison.Ordinal) ||
                raw.EndsWith("&", StringComparison.Ordinal) ||
                raw.EndsWith("/", StringComparison.Ordinal))
                return raw + escaped;
            var separator = raw.Contains('?') ? "&" : "?";
            return raw + separator + "url=" + escaped;
        }

        /// <summary>
        /// Queries the parse interface and extracts a directly playable URL from either the final
        /// redirect target, a playlist body, or a player page that embeds the stream address.
        /// Returns null when the interface gives nothing usable.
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

            var requestUrl = BuildRequestUrl(normalized, sourceUrl);
            if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out _)) return null;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));

            try
            {
                var http = client ?? HttpClientService.Instance.Client;
                using var response = await http
                    .GetAsync(requestUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    Diagnostics.Logger.Warn($"[VodParse] 解析接口返回 HTTP {(int)response.StatusCode}，回退直接地址");
                    return null;
                }

                var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? requestUrl;
                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (IsDirectMediaType(mediaType))
                    return finalUrl;

                var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                if (body.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
                    return finalUrl;

                var embedded = VodPlayUrlExtractor.ExtractFromHtml(body);
                if (!string.IsNullOrWhiteSpace(embedded)) return embedded;

                if (!string.Equals(finalUrl, requestUrl, StringComparison.OrdinalIgnoreCase) &&
                    IsDirectUrl(finalUrl))
                    return finalUrl;

                Diagnostics.Logger.Warn("[VodParse] 解析接口未返回可播放地址，回退直接地址");
                return null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Diagnostics.Logger.Warn("[VodParse] 解析接口超时，回退直接地址");
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[VodParse] 解析接口请求失败，回退直接地址: {ex.GetType().Name}: {ex.Message}");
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
