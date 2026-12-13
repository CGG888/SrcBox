using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// One kind of collection protocol. Implementations are stateless and must never throw for a
    /// single bad record: the aggregator reports a failed site instead of dropping the whole search.
    /// </summary>
    public interface IVodProvider
    {
        VodSiteFormat Format { get; }

        Task<IReadOnlyList<VodItem>> SearchAsync(
            VodSite site,
            string keyword,
            int page,
            int timeoutSeconds,
            CancellationToken cancellationToken);

        /// <summary>
        /// Loads one title from a site (<c>ac=detail&amp;ids=</c>). Default implementation returns
        /// null so lightweight test doubles only need the search half of the protocol.
        /// </summary>
        Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeoutSeconds, CancellationToken cancellationToken)
            => Task.FromResult<VodItem?>(null);
    }

    /// <summary>AppleCMS style query string handling shared by the JSON and XML providers.</summary>
    public static class VodApiUrl
    {
        public static string Append(string api, string query)
        {
            if (string.IsNullOrWhiteSpace(api)) return string.Empty;
            var trimmed = api.Trim();
            if (trimmed.EndsWith("?", System.StringComparison.Ordinal) || trimmed.EndsWith("&", System.StringComparison.Ordinal))
                return trimmed + query;
            return trimmed + (trimmed.Contains('?') ? "&" : "?") + query;
        }

        public static string SearchUrl(string api, string keyword, int page)
        {
            var safeKeyword = System.Uri.EscapeDataString((keyword ?? string.Empty).Trim());
            return Append(api, $"ac=videolist&wd={safeKeyword}&pg={(page < 1 ? 1 : page)}");
        }

        public static string ListUrl(string api, int page)
            // `ac=list` strips vod_pic on many AppleCMS forks (金鹰 returns 9 fields), so the
            // "latest" feed and the list fallback would show placeholder tiles. `ac=videolist`
            // returns the full record (poster included) for the same single request.
            => Append(api, $"ac=videolist&pg={(page < 1 ? 1 : page)}");

        public static string DetailUrl(string api, string vodId)
            => Append(api, $"ac=detail&ids={System.Uri.EscapeDataString(vodId ?? string.Empty)}");
    }
}
