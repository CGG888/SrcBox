using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.WebRemote.VodWeb
{
    /// <summary>
    /// Proxies VOD posters through short-lived opaque tickets so hotlink-protected artwork still
    /// loads without exposing upstream image URLs or credentials to the browser.
    /// </summary>
    public sealed class VodPosterProxy : IDisposable
    {
        static readonly TimeSpan ImageLifetime = TimeSpan.FromMinutes(30);

        readonly HttpClient _http;
        readonly ConcurrentDictionary<string, (string Url, DateTime ExpiresUtc)> _tickets = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, (string Id, DateTime ExpiresUtc)> _images = new(StringComparer.Ordinal);

        public VodPosterProxy(HttpMessageHandler? handler = null)
        {
            handler ??= new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        }

        public string Issue(string? upstreamUrl)
        {
            if (!IsHttpUrl(upstreamUrl)) return "";
            if (_images.TryGetValue(upstreamUrl!, out var existing) && existing.ExpiresUtc > DateTime.UtcNow)
                return "/vod/poster/" + existing.Id;
            Prune();
            var id = NewId();
            var expires = DateTime.UtcNow + ImageLifetime;
            if (_images.Count > 1200)
            {
                foreach (var pair in _images.Where(p => p.Value.ExpiresUtc <= DateTime.UtcNow).Take(400).ToList())
                    _images.TryRemove(pair.Key, out _);
            }
            _images[upstreamUrl!] = (id, expires);
            _tickets[id] = (upstreamUrl!, expires);
            return "/vod/poster/" + id;
        }

        void Prune()
        {
            foreach (var pair in _tickets)
                if (pair.Value.ExpiresUtc <= DateTime.UtcNow) _tickets.TryRemove(pair.Key, out _);
            foreach (var pair in _images)
                if (pair.Value.ExpiresUtc <= DateTime.UtcNow) _images.TryRemove(pair.Key, out _);
        }

        /// <summary>Relays an issued poster URL; all other ticket values are rejected.</summary>
        public async Task ServeAsync(Stream output, string ticketId, bool headOnly, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(ticketId) || ticketId.Length > 64 || !_tickets.TryGetValue(ticketId, out var ticket)
                || ticket.ExpiresUtc <= DateTime.UtcNow || !IsHttpUrl(ticket.Url))
            {
                await WriteTextAsync(output, 404, "Not Found", "Not found", ct, headOnly).ConfigureAwait(false);
                return;
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, ticket.Url);
                request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/126.0 Safari/537.36 SrcBox");
                request.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
                // Douban's image CDN rejects hotlinks without a same-origin referer (HTTP 418).
                if (Uri.TryCreate(ticket.Url, UriKind.Absolute, out var posterUri))
                    request.Headers.TryAddWithoutValidation("Referer", posterUri.GetLeftPart(UriPartial.Authority) + "/");
                using var upstream = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                var status = (int)upstream.StatusCode;
                var contentType = upstream.Content.Headers.ContentType?.ToString() ?? "";
                if (status < 200 || status >= 300 || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteTextAsync(output, 404, "Not Found", "Poster unavailable", ct, headOnly).ConfigureAwait(false);
                    return;
                }

                var headers = new StringBuilder();
                headers.Append("HTTP/1.1 200 OK\r\n");
                headers.Append($"Content-Type: {SanitizeHeader(contentType)}\r\n");
                headers.Append("Connection: close\r\n");
                headers.Append("Cache-Control: private, max-age=1800\r\n");
                headers.Append("X-Content-Type-Options: nosniff\r\n");
                var contentLength = upstream.Content.Headers.ContentLength;
                if (contentLength.HasValue) headers.Append($"Content-Length: {contentLength.Value}\r\n");
                headers.Append("\r\n");
                await output.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), ct).ConfigureAwait(false);
                if (headOnly) return;

                using var body = await upstream.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var buffer = new byte[32 * 1024];
                int read;
                while ((read = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[VodWeb] Poster proxy failed: {ex.GetType().Name}: {ex.Message}");
                try { await WriteTextAsync(output, 502, "Bad Gateway", "Poster unavailable", ct, headOnly).ConfigureAwait(false); }
                catch { }
            }
        }

        public static bool IsHttpUrl(string? value)
            => !string.IsNullOrWhiteSpace(value)
               && Uri.TryCreate(value, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(uri.Host);

        static string SanitizeHeader(string value) => value.Replace("\r", "").Replace("\n", "");

        static string NewId()
        {
            var bytes = RandomNumberGenerator.GetBytes(18);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        static async Task WriteTextAsync(Stream output, int status, string reason, string body, CancellationToken ct, bool headOnly)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            var header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\n\r\n";
            await output.WriteAsync(Encoding.ASCII.GetBytes(header), ct).ConfigureAwait(false);
            if (!headOnly) await output.WriteAsync(bytes, ct).ConfigureAwait(false);
            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Dispose() => _http.Dispose();
    }
}
