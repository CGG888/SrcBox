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

        /// <summary>
        /// Loads the site's category list (<c>ac=list</c>). Default implementation returns an empty
        /// list so lightweight test doubles do not need to implement browsing.
        /// </summary>
        Task<IReadOnlyList<VodSiteCategory>> LoadCategoriesAsync(VodSite site, int timeoutSeconds, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<VodSiteCategory>>(Array.Empty<VodSiteCategory>());

        /// <summary>
        /// Loads one page of a site category (<c>ac=videolist&amp;t=id&amp;pg=</c>). Default returns
        /// an empty list.
        /// </summary>
        Task<IReadOnlyList<VodItem>> LoadCategoryAsync(VodSite site, string categoryId, int page, int timeoutSeconds, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<VodItem>>(Array.Empty<VodItem>());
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

        public static string CategoryListUrl(string api) => Append(api, "ac=list");

        public static string CategoryUrl(string api, string categoryId, int page)
            => Append(api, $"ac=videolist&t={System.Uri.EscapeDataString(categoryId ?? string.Empty)}&pg={(page < 1 ? 1 : page)}");
    }
}
