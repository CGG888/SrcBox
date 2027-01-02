using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.WebRemote.VodWeb
{
    /// <summary>
    /// Local HLS relay for the web remote's browser player. It issues opaque tickets for an episode
    /// URL, rewrites playlist URIs to go back through this server, and forwards segments with the
    /// original Referer/User-Agent and Range support. This removes CORS and hotlink blocks that
    /// otherwise break direct browser playback, and lets the browser player resume and retry.
    /// Only hosts seen in the issued URL or its playlists are allowed per ticket.
    /// </summary>
    public sealed class VodStreamProxy : IDisposable
    {
        static readonly TimeSpan TicketLifetime = TimeSpan.FromHours(6);
        const int MaxPlaylistBytes = 2 * 1024 * 1024;
        const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36 SrcBox";
        static readonly Regex UriAttribute = new("URI=\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        sealed class Ticket
        {
            public string MediaUrl { get; init; } = "";
            public HashSet<string> Hosts { get; } = new(StringComparer.OrdinalIgnoreCase);
            /// <summary>Cookies set by the CDN during this ticket's playlist/segment requests (host -> name -> value).</summary>
            public Dictionary<string, Dictionary<string, string>> Cookies { get; } = new(StringComparer.OrdinalIgnoreCase);
            public DateTime ExpiresUtc { get; init; }
            public object Sync { get; } = new();
        }

        readonly HttpClient _http;
        readonly ConcurrentDictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);

        public VodStreamProxy(HttpMessageHandler? handler = null)
        {
            handler ??= new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.None,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            if (handler is SocketsHttpHandler sockets && HttpClientService.ShouldDisableCertificateValidation(AppSettings.Current?.HttpHeaders))
                sockets.SslOptions.RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true;
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) };
        }

        /// <summary>Registers an episode URL and returns the local playlist URL, or "" for invalid input.</summary>
        public string Issue(string? mediaUrl)
        {
            if (!IsHttpUrl(mediaUrl))
            {
                Diagnostics.Logger.Debug($"[WebRemote] HLS 票据创建失败 reason=invalid_url url={mediaUrl ?? ""}");
                return "";
            }
            Prune();
            var id = NewId();
            var uri = new Uri(mediaUrl!);
            var ticket = new Ticket { MediaUrl = mediaUrl!, ExpiresUtc = DateTime.UtcNow + TicketLifetime };
            ticket.Hosts.Add(uri.Host);
            _tickets[id] = ticket;
            Diagnostics.Logger.Debug($"[WebRemote] HLS 票据已创建 ticket={id} url={mediaUrl}");
            return "/vod/hls/" + id;
        }

        void Prune()
        {
            foreach (var pair in _tickets)
                if (pair.Value.ExpiresUtc <= DateTime.UtcNow) _tickets.TryRemove(pair.Key, out _);
        }

        /// <summary>Relays a playlist or segment for a valid ticket.</summary>
        public async Task ServeAsync(Stream output, string ticketId, string? targetUrl, string? rangeHeader, bool headOnly, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(ticketId) || ticketId.Length > 64 || !_tickets.TryGetValue(ticketId, out var ticket)
                || ticket.ExpiresUtc <= DateTime.UtcNow)
            {
                Diagnostics.Logger.Debug($"[WebRemote] HLS 代理拒绝请求 reason=ticket_invalid ticket={ticketId} head={headOnly}");
                await WriteTextAsync(output, 404, "Not Found", "Not found", ct, headOnly).ConfigureAwait(false);
                return;
            }

            var url = string.IsNullOrWhiteSpace(targetUrl) ? ticket.MediaUrl : targetUrl!;
            if (!IsHttpUrl(url) || !IsAllowedHost(ticket, url))
            {
                Diagnostics.Logger.Warn($"[WebRemote] HLS 代理拒绝请求 reason=host_not_allowed ticket={ticketId} url={url}");
                await WriteTextAsync(output, 403, "Forbidden", "Forbidden", ct, headOnly).ConfigureAwait(false);
                return;
            }

            Diagnostics.Logger.Debug($"[WebRemote] HLS 代理请求 ticket={ticketId} url={url} range={rangeHeader ?? ""} head={headOnly}");
            try
            {
                var uri = new Uri(url);
                var upstream = await SendUpstreamAsync(url, uri, rangeHeader, withReferer: true, ticket, ct).ConfigureAwait(false);
                try
                {
                var status = (int)upstream.StatusCode;
                if (status == 401 || status == 403)
                {
                    // Some CDNs reject a mismatched origin Referer; retry once without it.
                    Diagnostics.Logger.Debug($"[WebRemote] HLS 上游鉴权失败重试 ticket={ticketId} status={status} url={url} retry=without_referer");
                    upstream.Dispose();
                    upstream = await SendUpstreamAsync(url, uri, rangeHeader, withReferer: false, ticket, ct).ConfigureAwait(false);
                    status = (int)upstream.StatusCode;
                }
                if (status != 200 && status != 206)
                {
                    Diagnostics.Logger.Warn($"[WebRemote] HLS 上游返回异常状态 ticket={ticketId} status={status} url={url}");
                    await WriteTextAsync(output, 502, "Bad Gateway", "Upstream " + status, ct, headOnly).ConfigureAwait(false);
                    return;
                }

                var contentType = upstream.Content.Headers.ContentType?.MediaType ?? "";
                var isPlaylist = LooksLikePlaylist(url, contentType);
                // Relative URIs inside a playlist resolve against the final URL after redirects,
                // not against the URL the browser asked for.
                var baseUri = upstream.RequestMessage?.RequestUri ?? uri;
                byte[]? prefix = null;
                System.IO.Stream? body = null;
                if (!isPlaylist && !headOnly)
                {
                    body = await upstream.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    prefix = await ReadPrefixAsync(body, 32 * 1024, ct).ConfigureAwait(false);
                    // Some sites serve an HLS playlist from a URL without .m3u8 and a generic
                    // Content-Type; detect it by the mandatory #EXTM3U header instead of streaming
                    // the playlist text to hls.js as if it were a media segment.
                    if (LooksLikePlaylistText(prefix)) isPlaylist = true;
                }
                if (isPlaylist)
                {
                    body ??= await upstream.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    var bytes = await ReadCappedWithPrefixAsync(body, prefix, MaxPlaylistBytes, ct).ConfigureAwait(false);
                    var text = Encoding.UTF8.GetString(bytes);
                    var rewritten = RewritePlaylist(text, baseUri, ticketId, ticket);
                    Diagnostics.Logger.Debug($"[WebRemote] HLS 播放列表已重写 ticket={ticketId} bytes={bytes.Length} baseUri={baseUri} url={url}");
                    await WriteTextAsync(output, 200, "OK", rewritten, ct, headOnly, "application/vnd.apple.mpegurl").ConfigureAwait(false);
                    return;
                }

                var builder = new StringBuilder();
                builder.Append(status == 206 ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                builder.Append($"Content-Type: {(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType)}\r\n");
                builder.Append("Connection: close\r\n");
                builder.Append("Cache-Control: no-store\r\n");
                builder.Append("X-Content-Type-Options: nosniff\r\n");
                if (upstream.Content.Headers.ContentLength.HasValue)
                    builder.Append($"Content-Length: {upstream.Content.Headers.ContentLength.Value}\r\n");
                if (!string.IsNullOrEmpty(upstream.Content.Headers.ContentRange?.ToString()))
                    builder.Append($"Content-Range: {upstream.Content.Headers.ContentRange}\r\n");
                builder.Append("Accept-Ranges: bytes\r\n\r\n");
                await output.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), ct).ConfigureAwait(false);
                if (headOnly)
                {
                    await output.FlushAsync(ct).ConfigureAwait(false);
                    return;
                }
                if (prefix != null && prefix.Length > 0)
                    await output.WriteAsync(prefix, ct).ConfigureAwait(false);
                body ??= await upstream.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await body.CopyToAsync(output, 64 * 1024, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
                Diagnostics.Logger.Debug($"[WebRemote] HLS 媒体分段转发完成 ticket={ticketId} status={status} contentType={contentType} url={url}");
                }
                finally { upstream.Dispose(); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[WebRemote] HLS 代理请求失败 ticket={ticketId} url={url} error={ex.GetType().Name}: {ex.Message}");
                try { await WriteTextAsync(output, 502, "Bad Gateway", "Stream unavailable", ct, headOnly).ConfigureAwait(false); } catch { }
            }
        }

        async Task<HttpResponseMessage> SendUpstreamAsync(string url, Uri uri, string? rangeHeader, bool withReferer, Ticket ticket, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            if (withReferer)
                request.Headers.TryAddWithoutValidation("Referer", uri.GetLeftPart(UriPartial.Authority) + "/");
            if (!string.IsNullOrWhiteSpace(rangeHeader))
                request.Headers.TryAddWithoutValidation("Range", rangeHeader);
            ApplyConfiguredHeaders(request);
            var cookie = BuildCookieHeader(ticket, uri.Host);
            if (cookie.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", cookie);
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            CaptureCookies(ticket, uri.Host, response);
            return response;
        }

        static string BuildCookieHeader(Ticket ticket, string host)
        {
            lock (ticket.Sync)
            {
                if (!ticket.Cookies.TryGetValue(host, out var cookies) || cookies.Count == 0) return "";
                return string.Join("; ", cookies.Select(p => p.Key + "=" + p.Value));
            }
        }

        static void CaptureCookies(Ticket ticket, string requestHost, HttpResponseMessage response)
        {
            if (!response.Headers.TryGetValues("Set-Cookie", out var values)) return;
            var finalHost = response.RequestMessage?.RequestUri?.Host ?? requestHost;
            lock (ticket.Sync)
            {
                foreach (var host in new[] { requestHost, finalHost }.Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!ticket.Cookies.TryGetValue(host, out var cookies))
                    {
                        cookies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        ticket.Cookies[host] = cookies;
                    }
                    foreach (var raw in values)
                    {
                        var pair = raw.Split(';', 2)[0];
                        var eq = pair.IndexOf('=');
                        if (eq <= 0) continue;
                        var name = pair[..eq].Trim();
                        var value = pair[(eq + 1)..].Trim();
                        if (name.Length == 0) continue;
                        if (value.Length == 0) cookies.Remove(name);
                        else cookies[name] = value;
                    }
                }
            }
        }

        /// <summary>
        /// Mirrors the custom HTTP headers the desktop mpv player sends (for CDNs that require a
        /// specific Origin/Referer/UA). Range, Referer and User-Agent are owned by the proxy logic.
        /// </summary>
        static void ApplyConfiguredHeaders(HttpRequestMessage request)
        {
            var raw = AppSettings.Current?.HttpHeaders?.Headers;
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (var line in raw!.Replace("\r\n", "\n").Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                var colon = trimmed.IndexOf(':');
                if (colon <= 0) continue;
                var name = trimmed[..colon].Trim();
                var value = trimmed[(colon + 1)..].Trim();
                if (value.Length == 0) continue;
                if (name.Equals("Range", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Referer", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Host", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase))
                    continue;
                try { request.Headers.TryAddWithoutValidation(name, value); } catch { }
            }
        }

        static bool LooksLikePlaylistText(byte[]? bytes)
        {
            if (bytes == null || bytes.Length == 0) return false;
            var text = Encoding.UTF8.GetString(bytes);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
            return text.TrimStart().StartsWith("#EXTM3U", StringComparison.Ordinal);
        }

        static async Task<byte[]> ReadPrefixAsync(Stream stream, int maxBytes, CancellationToken ct)
        {
            var buffer = new byte[maxBytes];
            var total = 0;
            while (total < maxBytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes - total), ct).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
            }
            if (total == buffer.Length) return buffer;
            var result = new byte[total];
            Array.Copy(buffer, result, total);
            return result;
        }

        static async Task<byte[]> ReadCappedWithPrefixAsync(Stream stream, byte[]? prefix, int maxBytes, CancellationToken ct)
        {
            using var buffer = new MemoryStream();
            if (prefix != null && prefix.Length > 0) buffer.Write(prefix, 0, Math.Min(prefix.Length, maxBytes));
            var chunk = new byte[16 * 1024];
            int read;
            while (buffer.Length < maxBytes && (read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false)) > 0)
                buffer.Write(chunk, 0, read);
            return buffer.ToArray();
        }

        static bool LooksLikePlaylist(string url, string contentType)
        {
            if (url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)) return true;
            if (contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
        {
            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while (buffer.Length < maxBytes && (read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false)) > 0)
                buffer.Write(chunk, 0, read);
            return buffer.ToArray();
        }

        string RewritePlaylist(string playlist, Uri playlistUri, string ticketId, Ticket ticket)
        {
            var lines = playlist.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Length == 0) continue;
                if (line.StartsWith("#", StringComparison.Ordinal))
                {
                    // Rewrite URI="..." attributes used by EXT-X-MAP / EXT-X-KEY / EXT-X-MEDIA.
                    lines[i] = UriAttribute.Replace(line, match =>
                    {
                        var local = TryRewriteUri(match.Groups[1].Value, playlistUri, ticketId, ticket);
                        return local == null ? match.Value : "URI=\"" + local + "\"";
                    });
                    continue;
                }
                var rewritten = TryRewriteUri(line, playlistUri, ticketId, ticket);
                if (rewritten != null) lines[i] = rewritten;
            }
            return string.Join("\n", lines);
        }

        string? TryRewriteUri(string raw, Uri playlistUri, string ticketId, Ticket ticket)
        {
            var trimmed = (raw ?? "").Trim();
            if (trimmed.Length == 0) return null;
            if (!Uri.TryCreate(playlistUri, trimmed, out var absolute)) return null;
            if (absolute.Scheme != Uri.UriSchemeHttp && absolute.Scheme != Uri.UriSchemeHttps) return null;
            AllowHost(ticket, absolute.Host);
            return "/vod/hls/" + ticketId + "?u=" + Uri.EscapeDataString(absolute.ToString());
        }

        static void AllowHost(Ticket ticket, string host)
        {
            lock (ticket.Sync) ticket.Hosts.Add(host);
        }

        static bool IsAllowedHost(Ticket ticket, string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            lock (ticket.Sync) return ticket.Hosts.Contains(uri.Host);
        }

        static bool IsHttpUrl(string? url)
            => !string.IsNullOrWhiteSpace(url)
               && Uri.TryCreate(url, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        static string NewId()
        {
            var bytes = new byte[12];
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        static async Task WriteTextAsync(Stream output, int status, string reason, string text, CancellationToken ct, bool headOnly, string contentType = "text/plain; charset=utf-8")
        {
            var body = Encoding.UTF8.GetBytes(text);
            var headers = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\n\r\n";
            await output.WriteAsync(Encoding.ASCII.GetBytes(headers), ct).ConfigureAwait(false);
            if (!headOnly) await output.WriteAsync(body, ct).ConfigureAwait(false);
            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Dispose()
        {
            Diagnostics.Logger.Debug("[WebRemote] HLS 流代理已释放");
            _http.Dispose();
        }
    }
}
