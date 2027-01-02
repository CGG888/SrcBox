using System;
using System.Diagnostics;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Some AppleCMS forks expose a player page instead of a direct <c>.m3u8</c> address. When the
    /// user picked "smart M3U8" we fetch that page and look for the first stream link it embeds, so
    /// the built-in player can still take it. Pure HTML parsing is separated for offline tests.
    /// </summary>
    public static class VodPlayUrlExtractor
    {
        static readonly Regex M3u8Regex = new(
            "https?://[^\"'\\s<>\\\\]+\\.m3u8(?:\\?[^\"'\\s<>\\\\]*)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex EscapedUrlRegex = new(
            "https?:\\\\/\\\\/[^\"'\\s<>]+?\\.m3u8(?:[?\\\\][^\"'\\s<>]*)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string ExtractFromHtml(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return string.Empty;

            var match = M3u8Regex.Match(html);
            if (match.Success) return Unescape(match.Value);

            // JSON-embedded players often escape the slashes ("https:\/\/cdn\/x.m3u8").
            match = EscapedUrlRegex.Match(html);
            return match.Success ? Unescape(match.Value) : string.Empty;
        }

        /// <summary>Downloads the page and returns the first direct stream address, or empty.</summary>
        public static async Task<string> ExtractAsync(string pageUrl, int timeoutSeconds, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(pageUrl)) return string.Empty;
            if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 播放页解析跳过 pageUrl={pageUrl} reason=invalid-url");
                return string.Empty;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));
            var watch = Stopwatch.StartNew();

            try
            {
                using var response = await VodHttpClient.Instance
                    .GetAsync(pageUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 播放页请求失败 pageUrl={pageUrl} status={(int)response.StatusCode} elapsed={watch.ElapsedMilliseconds}ms");
                    return string.Empty;
                }
                var html = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var extracted = ExtractFromHtml(html);
                if (string.IsNullOrWhiteSpace(extracted))
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 播放页未解析到媒体地址 pageUrl={pageUrl} htmlLength={html.Length} elapsed={watch.ElapsedMilliseconds}ms");
                else
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 播放页解析成功 pageUrl={pageUrl} mediaUrl={extracted} htmlLength={html.Length} elapsed={watch.ElapsedMilliseconds}ms");
                return extracted;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 播放页解析超时 pageUrl={pageUrl} timeout={Math.Clamp(timeoutSeconds, 3, 30)}s elapsed={watch.ElapsedMilliseconds}ms");
                return string.Empty;
            }
        }

        static string Unescape(string value) =>
            value.Replace("\\/", "/", StringComparison.Ordinal).Replace("&amp;", "&", StringComparison.Ordinal);
    }
}
