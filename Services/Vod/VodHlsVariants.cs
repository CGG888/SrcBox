using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>One selectable quality variant from an HLS master playlist.</summary>
    public sealed record VodHlsVariant(string Label, int Width, int Height, long Bandwidth, string Url);

    /// <summary>
    /// Parses HLS master playlists into selectable quality levels. A "line" in the collection-site
    /// data is a different source, not a quality, so this is the only way to expose real 1080P/720P
    /// switching for multi-bitrate streams.
    /// </summary>
    public static class VodHlsVariants
    {
        static readonly Regex ResolutionRegex = new(@"RESOLUTION=(\d+)x(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex BandwidthRegex = new(@"BANDWIDTH=(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool IsMasterPlaylist(string? playlist)
            => !string.IsNullOrWhiteSpace(playlist) && playlist!.IndexOf("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase) >= 0;

        public static IReadOnlyList<VodHlsVariant> Parse(string? playlist, string baseUrl)
        {
            if (!IsMasterPlaylist(playlist) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
                return Array.Empty<VodHlsVariant>();

            var result = new List<VodHlsVariant>();
            var lines = playlist!.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (!line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase)) continue;
                var next = NextUriLine(lines, i + 1);
                if (next == null || !Uri.TryCreate(baseUri, next, out var uri)) continue;

                var height = 0;
                var width = 0;
                var resolution = ResolutionRegex.Match(line);
                if (resolution.Success)
                {
                    int.TryParse(resolution.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out width);
                    int.TryParse(resolution.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
                }
                long bandwidth = 0;
                var bw = BandwidthRegex.Match(line);
                if (bw.Success) long.TryParse(bw.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out bandwidth);

                var label = height > 0
                    ? height.ToString(CultureInfo.InvariantCulture) + "P"
                    : bandwidth > 0 ? (bandwidth / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + " Mbps" : "自动";
                result.Add(new VodHlsVariant(label, width, height, bandwidth, uri.ToString()));
            }

            return result
                .GroupBy(v => v.Height > 0 ? "h" + v.Height : "b" + v.Bandwidth)
                .Select(g => g.OrderByDescending(v => v.Bandwidth).First())
                .OrderByDescending(v => v.Height)
                .ThenByDescending(v => v.Bandwidth)
                .ToList();
        }

        /// <summary>
        /// Picks the next lower quality for adaptive downgrade. Variants are sorted high to low;
        /// auto (-1) downgrades to the lowest level, an explicit level moves one step down.
        /// </summary>
        public static int? LowerVariantIndex(IReadOnlyList<VodHlsVariant>? variants, int selectedIndex)
        {
            if (variants == null || variants.Count < 2) return null;
            if (selectedIndex < 0) return variants.Count - 1;
            if (selectedIndex + 1 < variants.Count) return selectedIndex + 1;
            return null;
        }

        static string? NextUriLine(string[] lines, int start)
        {
            for (var i = start; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#", StringComparison.Ordinal)) continue;
                return line;
            }
            return null;
        }

        /// <summary>Downloads and parses a playlist; returns an empty list for media playlists or errors.</summary>
        public static async Task<IReadOnlyList<VodHlsVariant>> LoadAsync(HttpClient client, string mediaUrl, CancellationToken cancellationToken)
        {
            if (client == null || string.IsNullOrWhiteSpace(mediaUrl)) return Array.Empty<VodHlsVariant>();
            if (!Uri.TryCreate(mediaUrl, UriKind.Absolute, out var uri))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] HLS清晰度解析跳过 mediaUrl={mediaUrl} reason=invalid-url");
                return Array.Empty<VodHlsVariant>();
            }
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] HLS清晰度解析失败 mediaUrl={mediaUrl} status={(int)response.StatusCode}");
                    return Array.Empty<VodHlsVariant>();
                }
                var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                var variants = Parse(text, mediaUrl);
                if (variants.Count > 0)
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] HLS清晰度解析成功 mediaUrl={mediaUrl} count={variants.Count} labels={string.Join("/", variants.Select(v => v.Label))}");
                else
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] HLS清单无多清晰度 mediaUrl={mediaUrl} reason=media-playlist-or-single");
                return variants;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] HLS清晰度解析异常 mediaUrl={mediaUrl} error={ex.Message}");
                return Array.Empty<VodHlsVariant>();
            }
        }
    }
}
