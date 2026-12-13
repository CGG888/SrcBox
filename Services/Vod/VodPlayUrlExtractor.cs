using System;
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
                return string.Empty;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));

            try
            {
                using var response = await HttpClientService.Instance.Client
                    .GetAsync(pageUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return string.Empty;
                var html = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                return ExtractFromHtml(html);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return string.Empty;
            }
        }

        static string Unescape(string value) =>
            value.Replace("\\/", "/", StringComparison.Ordinal).Replace("&amp;", "&", StringComparison.Ordinal);
    }
}
