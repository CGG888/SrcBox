using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Shared HTTP plumbing for the AppleCMS list protocol. The two concrete providers only differ in
    /// the format they announce: the payload is sniffed anyway, because more than one site answers
    /// JSON from an XML style URL (and the other way round).
    /// </summary>
    public abstract class AppleCmsProviderBase : IVodProvider
    {
        public abstract VodSiteFormat Format { get; }

        const int MaxCatalogPages = 2;
        const int CatalogMatchTarget = 20;
        const int NameEnoughThreshold = 10;

        public async Task<IReadOnlyList<VodItem>> SearchAsync(
            VodSite site,
            string keyword,
            VodSearchScope scope,
            int page,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            if (site == null) throw new ArgumentNullException(nameof(site));
            if (string.IsNullOrWhiteSpace(site.Api)) throw new InvalidOperationException("site has no api url");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));
            var client = HttpClientService.Instance.Client;
            var needle = VodText.Normalize(keyword);
            var results = new List<VodItem>();
            var nameHits = 0;

            if (scope is VodSearchScope.Name or VodSearchScope.All)
            {
                var byName = await SearchByNameAsync(client, site, keyword, page, needle, cancellationToken, cts.Token)
                    .ConfigureAwait(false);
                results.AddRange(byName);
                nameHits = byName.Count;
            }

            // The protocol's `wd` only searches titles: cast/director queries have to browse the
            // catalog and filter locally. A couple of pages keep the cost close to a name search;
            // star matches beyond that are reported as no hits instead of freezing the dock. The
            // "all fields" scope only pays for the catalog scan when the title search looked thin,
            // so a normal search stays at one request per site.
            var browseCatalog = scope is VodSearchScope.Actor or VodSearchScope.Director
                                || (scope == VodSearchScope.All && nameHits < NameEnoughThreshold);
            if (browseCatalog)
            {
                var matches = 0;
                for (var catalogPage = 1; catalogPage <= MaxCatalogPages && matches < CatalogMatchTarget; catalogPage++)
                {
                    IReadOnlyList<VodItem> pageItems;
                    try
                    {
                        var payload = await GetStringAsync(client, VodApiUrl.BrowseUrl(site.Api, catalogPage), cts.Token)
                            .ConfigureAwait(false);
                        pageItems = Parse(payload, site);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // Shared budget exhausted: keep what the name search already produced.
                        break;
                    }

                    if (pageItems.Count == 0) break;
                    foreach (var item in pageItems)
                    {
                        if (!VodSearchFilter.Matches(item, needle, scope)) continue;
                        results.Add(item);
                        if (++matches >= CatalogMatchTarget) break;
                    }
                }
            }

            if (results.Count == 0) return Array.Empty<VodItem>();

            // Same title can be hit by both the keyword search and the catalog scan.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return results.Where(item => string.IsNullOrEmpty(item.VodId) || seen.Add(item.VodId)).ToList();
        }

        async Task<IReadOnlyList<VodItem>> SearchByNameAsync(
            HttpClient client,
            VodSite site,
            string keyword,
            int page,
            string needle,
            CancellationToken cancellationToken,
            CancellationToken budgetToken)
        {
            IReadOnlyList<VodItem> items;
            try
            {
                var payload = await GetStringAsync(client, VodApiUrl.SearchUrl(site.Api, keyword, page), budgetToken).ConfigureAwait(false);
                items = Parse(payload, site);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("search timed out");
            }

            if (items.Count == 0 && !string.IsNullOrWhiteSpace(keyword))
            {
                // Some forks ignore `wd` and only support the paged list; filter that page locally
                // rather than reporting "no results" for a site that actually has the title.
                try
                {
                    var fallback = await GetStringAsync(client, VodApiUrl.ListUrl(site.Api, 1), budgetToken).ConfigureAwait(false);
                    items = FilterByKeyword(Parse(fallback, site), keyword);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("search timed out");
                }
            }

            return items;
        }

        public async Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeoutSeconds, CancellationToken cancellationToken)
        {
            if (site == null) throw new ArgumentNullException(nameof(site));
            if (string.IsNullOrWhiteSpace(site.Api) || string.IsNullOrWhiteSpace(vodId)) return null;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));

            try
            {
                var payload = await GetStringAsync(HttpClientService.Instance.Client, VodApiUrl.DetailUrl(site.Api, vodId), cts.Token).ConfigureAwait(false);
                return Parse(payload, site).FirstOrDefault();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("detail timed out");
            }
        }

        static async Task<string> GetStringAsync(HttpClient client, string url, CancellationToken cancellationToken)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} ({response.StatusCode})", null, response.StatusCode);
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Chooses the parser from the payload itself, not from the configured format.</summary>
        static IReadOnlyList<VodItem> Parse(string payload, VodSite site)
        {
            if (string.IsNullOrWhiteSpace(payload)) return Array.Empty<VodItem>();
            var trimmed = payload.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (trimmed.Length == 0) return Array.Empty<VodItem>();
            return trimmed[0] == '<'
                ? AppleCmsXmlParser.Parse(payload, site)
                : AppleCmsJsonParser.Parse(payload, site);
        }

        /// <summary>Fallback matching for list-only APIs; matches either direction of containment.</summary>
        static IReadOnlyList<VodItem> FilterByKeyword(IReadOnlyList<VodItem> items, string keyword)
        {
            var needle = VodText.Normalize(keyword);
            if (needle.Length == 0) return items;
            return items.Where(item =>
            {
                var title = VodText.Normalize(item.Title);
                return title.Contains(needle, StringComparison.Ordinal) || needle.Contains(title, StringComparison.Ordinal);
            }).ToList();
        }
    }

    public sealed class AppleCmsJsonProvider : AppleCmsProviderBase
    {
        public override VodSiteFormat Format => VodSiteFormat.Json;
    }

    public sealed class AppleCmsXmlProvider : AppleCmsProviderBase
    {
        public override VodSiteFormat Format => VodSiteFormat.Xml;
    }
}
