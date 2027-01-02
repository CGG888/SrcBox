using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Debug-only HTTP probe for archive/catch-up URLs. It records the HTTP status chain
    /// (for example 502 / 409 / redirect drops) so field logs can later drive the
    /// archive-window learning rules without changing normal playback traffic.
    /// </summary>
    public static class HttpArchiveProbe
    {
        public const int MaxRedirects = 2;
        private const int MaxBodySnippet = 160;

        private static readonly Regex CredentialsRegex = new Regex(@"://([^:/@]+):([^@/]+)@", RegexOptions.Compiled);

        public static string Describe(string url, int timeoutMs = 2500)
            => DescribeAsync(url, timeoutMs, null).GetAwaiter().GetResult();

        internal static async Task<string> DescribeAsync(
            string url, int timeoutMs = 2500, HttpMessageHandler? handler = null)
        {
            var hops = new List<string>();
            string Finish(string result)
            {
                if (Logger.IsLevelEnabled(LogLevel.Debug))
                    Logger.Debug($"[Probe] HTTP 归档探测 hops={hops.Count} result={result}");
                return result;
            }
            if (string.IsNullOrWhiteSpace(url)) return Finish("无效地址");
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var start)
                || (start.Scheme != Uri.UriSchemeHttp && start.Scheme != Uri.UriSchemeHttps))
                return Finish("非 HTTP 地址");

            var budget = Math.Max(500, timeoutMs);
            using var client = handler != null
                ? new HttpClient(handler, disposeHandler: false)
                : new HttpClient();
            client.Timeout = TimeSpan.FromMilliseconds(budget);

            var current = start;
            try
            {
                for (var hop = 0; hop <= MaxRedirects; hop++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, current);
                    // Ask for one byte so a media response cannot stream into the probe.
                    request.Headers.Range = new RangeHeaderValue(0, 0);
                    using var response = await client
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                        .ConfigureAwait(false);
                    var status = $"{(int)response.StatusCode} {response.ReasonPhrase}".Trim();

                    if (IsRedirect(response.StatusCode) && response.Headers.Location != null)
                    {
                        var next = new Uri(current, response.Headers.Location);
                        hops.Add($"{status} → {Mask(next.ToString())}");
                        current = next;
                        continue;
                    }

                    if ((int)response.StatusCode >= 400)
                    {
                        var snippet = await ReadSnippetAsync(response, budget).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(snippet)) status += $" [{snippet}]";
                    }
                    hops.Add(status);
                    return Finish(hops.Count == 1 ? hops[0] : string.Join(" → ", hops));
                }

                hops.Add("重定向层数过多");
                return Finish(string.Join(" → ", hops));
            }
            catch (TaskCanceledException)
            {
                hops.Add("无响应");
                return Finish(hops.Count == 1 ? hops[0] : string.Join(" → ", hops));
            }
            catch (Exception ex)
            {
                hops.Add(ex.GetType().Name);
                return Finish(hops.Count == 1 ? hops[0] : string.Join(" → ", hops));
            }
        }

        static bool IsRedirect(System.Net.HttpStatusCode code)
            => code == System.Net.HttpStatusCode.MovedPermanently
               || code == System.Net.HttpStatusCode.Found
               || code == System.Net.HttpStatusCode.SeeOther
               || code == System.Net.HttpStatusCode.TemporaryRedirect
               || code == System.Net.HttpStatusCode.PermanentRedirect;

        static async Task<string> ReadSnippetAsync(HttpResponseMessage response, int budgetMs)
        {
            try
            {
                using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                var buffer = new byte[MaxBodySnippet];
                using var cts = new CancellationTokenSource(Math.Min(budgetMs, 800));
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false);
                if (read <= 0) return "";
                var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read)
                    .Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (text.Length > MaxBodySnippet) text = text.Substring(0, MaxBodySnippet);
                return LogRedactor.Redact(text);
            }
            catch
            {
                return "";
            }
        }

        static string Mask(string url) => CredentialsRegex.Replace(url, "://$1:***@");
    }
}
