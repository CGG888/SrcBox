using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Dedicated HTTP pipeline for collection-site APIs. Keeping API calls on their own connection
    /// pool prevents large EPG/logo/poster downloads from starving list and search requests. Also
    /// offers a throttled warm-up that primes DNS + TCP + TLS for configured site hosts so the first
    /// search does not pay every handshake on the critical path.
    /// </summary>
    public static class VodHttpClient
    {
        static readonly Lazy<HttpClient> LazyClient = new(CreateClient);
        static readonly ConcurrentDictionary<string, DateTime> LastWarmupUtc = new(StringComparer.OrdinalIgnoreCase);
        static readonly TimeSpan WarmupCooldown = TimeSpan.FromSeconds(60);

        public static HttpClient Instance => LazyClient.Value;

        static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = true,
                Proxy = new RegistryProxyProvider(),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                AllowAutoRedirect = true,
                ConnectTimeout = TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 16
            };
            if (HttpClientService.ShouldDisableCertificateValidation(AppSettings.Current?.HttpHeaders))
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true;
            }
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) SrcBox/1.0 Chrome/120.0.0.0 Safari/537.36");
            client.DefaultRequestHeaders.Add("Accept", "*/*");
            return client;
        }

        /// <summary>
        /// Primes connections for enabled site hosts. Fire-and-forget, best effort, and throttled per
        /// host so repeated page loads do not generate extra traffic.
        /// </summary>
        public static Task WarmupAsync(VodSettings? settings)
        {
            if (settings == null) return Task.CompletedTask;
            var sites = settings.GetAvailableSites();
            if (sites.Count == 0) return Task.CompletedTask;
            var tasks = new List<Task>();
            foreach (var site in sites)
            {
                if (!Uri.TryCreate(site.Api, UriKind.Absolute, out var uri)) continue;
                var hostKey = uri.GetLeftPart(UriPartial.Authority);
                var now = DateTime.UtcNow;
                if (LastWarmupUtc.TryGetValue(hostKey, out var last) && now - last < WarmupCooldown) continue;
                LastWarmupUtc[hostKey] = now;
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预热站点连接 site={site.Name} siteId={site.Id} host={hostKey} api={site.Api}");
                tasks.Add(WarmHostAsync(uri));
            }
            return tasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
        }

        /// <summary>
        /// Primes DNS/TCP/TLS for a playback CDN host so the first segment request of an episode
        /// does not pay the handshake on the critical path. Throttled like the site warm-up.
        /// </summary>
        public static Task WarmMediaHostAsync(string? url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return Task.CompletedTask;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return Task.CompletedTask;
            var hostKey = "media:" + uri.GetLeftPart(UriPartial.Authority);
            var now = DateTime.UtcNow;
            if (LastWarmupUtc.TryGetValue(hostKey, out var last) && now - last < WarmupCooldown) return Task.CompletedTask;
            LastWarmupUtc[hostKey] = now;
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 预热媒体主机 url={url}");
            return WarmHostAsync(uri);
        }

        static async Task WarmHostAsync(Uri baseUri)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2.5));
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "/"));
                using var response = await Instance.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                // Headers are enough: DNS, TCP and TLS are now pooled for the real API request.
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 主机预热完成 url={new Uri(baseUri, "/")} status={(int)response.StatusCode}");
            }
            catch (Exception ex)
            {
                // Warm-up is best effort; real requests retry normally.
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 主机预热失败 url={new Uri(baseUri, "/")} error={ex.Message}");
            }
        }
    }
}
