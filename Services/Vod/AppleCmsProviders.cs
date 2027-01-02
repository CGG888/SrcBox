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

        public async Task<IReadOnlyList<VodItem>> SearchAsync(
            VodSite site,
            string keyword,
            int page,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            if (site == null) throw new ArgumentNullException(nameof(site));
            if (string.IsNullOrWhiteSpace(site.Api)) throw new InvalidOperationException("site has no api url");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));
            var client = VodHttpClient.Instance;
            var needle = VodText.Normalize(keyword);
            var results = await SearchByNameAsync(client, site, keyword, page, needle, cancellationToken, cts.Token)
                .ConfigureAwait(false);

            if (results.Count == 0)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点搜索无结果 site={site.Name} siteId={site.Id} keyword={keyword} page={page}");
                return Array.Empty<VodItem>();
            }

            // Same title can be hit by the keyword search and the list fallback.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var unique = results.Where(item => string.IsNullOrEmpty(item.VodId) || seen.Add(item.VodId)).ToList();
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点搜索响应 site={site.Name} siteId={site.Id} keyword={keyword} page={page} raw={results.Count} items={unique.Count}");
            return unique;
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
                // An empty keyword means "latest releases": the paged list costs one request and is
                // what the dock shows before the user types anything.
                var url = string.IsNullOrWhiteSpace(keyword)
                    ? VodApiUrl.ListUrl(site.Api, page)
                    : VodApiUrl.SearchUrl(site.Api, keyword, page);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点搜索请求 site={site.Name} siteId={site.Id} keyword={keyword} page={page} url={url}");
                var payload = await GetStringAsync(client, url, budgetToken).ConfigureAwait(false);
                items = Parse(payload, site);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点搜索超时 site={site.Name} siteId={site.Id} keyword={keyword} page={page} reason=timeout");
                throw new TimeoutException("search timed out");
            }

            if (items.Count == 0 && !string.IsNullOrWhiteSpace(keyword))
            {
                // Some forks ignore `wd` and only support the paged list; filter that page locally
                // rather than reporting "no results" for a site that actually has the title.
                try
                {
                    var fallbackUrl = VodApiUrl.ListUrl(site.Api, 1);
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点关键字搜索无结果，回退列表过滤 site={site.Name} siteId={site.Id} keyword={keyword} page=1 url={fallbackUrl}");
                    var fallback = await GetStringAsync(client, fallbackUrl, budgetToken).ConfigureAwait(false);
                    items = FilterByKeyword(Parse(fallback, site), keyword);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点列表回退超时 site={site.Name} siteId={site.Id} keyword={keyword} reason=timeout");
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
                var url = VodApiUrl.DetailUrl(site.Api, vodId);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点详情请求 site={site.Name} siteId={site.Id} vodId={vodId} url={url}");
                var payload = await GetStringAsync(VodHttpClient.Instance, url, cts.Token).ConfigureAwait(false);
                var detail = Parse(payload, site).FirstOrDefault();
                if (detail == null)
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点详情无结果 site={site.Name} siteId={site.Id} vodId={vodId} url={url}");
                else
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点详情响应 site={site.Name} siteId={site.Id} vodId={vodId} title={detail.Title} url={url}");
                return detail;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点详情超时 site={site.Name} siteId={site.Id} vodId={vodId} reason=timeout");
                throw new TimeoutException("detail timed out");
            }
        }

        public async Task<IReadOnlyList<VodSiteCategory>> LoadCategoriesAsync(VodSite site, int timeoutSeconds, CancellationToken cancellationToken)
        {
            if (site == null) throw new ArgumentNullException(nameof(site));
            if (string.IsNullOrWhiteSpace(site.Api)) throw new InvalidOperationException("site has no api url");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));
            try
            {
                var url = VodApiUrl.CategoryListUrl(site.Api);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点分类请求 site={site.Name} siteId={site.Id} url={url}");
                var payload = await GetStringAsync(VodHttpClient.Instance, url, cts.Token).ConfigureAwait(false);
                var trimmed = payload.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                if (trimmed.Length == 0)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点分类无结果 site={site.Name} siteId={site.Id} url={url} reason=empty-response");
                    return Array.Empty<VodSiteCategory>();
                }
                var categories = trimmed[0] == '<'
                    ? AppleCmsXmlParser.ParseCategories(payload, site)
                    : AppleCmsJsonParser.ParseCategories(payload, site);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点分类响应 site={site.Name} siteId={site.Id} url={url} count={categories.Count}");
                return categories;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点分类超时 site={site.Name} siteId={site.Id} reason=timeout");
                throw new TimeoutException("category list timed out");
            }
        }

        public async Task<IReadOnlyList<VodItem>> LoadCategoryAsync(VodSite site, string categoryId, int page, int timeoutSeconds, CancellationToken cancellationToken)
        {
            if (site == null) throw new ArgumentNullException(nameof(site));
            if (string.IsNullOrWhiteSpace(site.Api) || string.IsNullOrWhiteSpace(categoryId))
                return Array.Empty<VodItem>();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 30)));
            try
            {
                var url = VodApiUrl.CategoryUrl(site.Api, categoryId, page);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点分类页请求 site={site.Name} siteId={site.Id} categoryId={categoryId} page={page} url={url}");
                var payload = await GetStringAsync(VodHttpClient.Instance, url, cts.Token).ConfigureAwait(false);
                var items = Parse(payload, site);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 站点分类页响应 site={site.Name} siteId={site.Id} categoryId={categoryId} page={page} items={items.Count} url={url}");
                return items;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点分类页超时 site={site.Name} siteId={site.Id} categoryId={categoryId} page={page} reason=timeout");
                throw new TimeoutException("category page timed out");
            }
        }

        static async Task<string> GetStringAsync(HttpClient client, string url, CancellationToken cancellationToken)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 站点请求失败 url={url} status={(int)response.StatusCode} reason=http-error");
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} ({response.StatusCode})", null, response.StatusCode);
            }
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
