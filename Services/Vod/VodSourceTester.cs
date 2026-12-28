using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>Result of one source probe: latency until headers, and body download throughput.</summary>
    public sealed record VodSourceTestResult(bool Ok, int LatencyMs, long Bytes, double BytesPerSecond, string Error)
    {
        public static VodSourceTestResult Failed(string error, int latencyMs = 0) => new(false, latencyMs, 0, 0, error);
    }

    /// <summary>
    /// Measures one playback source's API latency and download speed. Latency is the time until the
    /// response headers arrive (DNS + connect + TLS + server think time); speed is the body download
    /// rate after the first byte. One request yields both numbers, bounded by a timeout and a byte cap
    /// so probing a slow site never stalls the UI or downloads an unbounded response.
    /// </summary>
    public static class VodSourceTester
    {
        static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(6);
        const int MaxTestBytes = 2 * 1024 * 1024;

        public static async Task<VodSourceTestResult> TestAsync(VodSettings? settings, VodSourceRef source, CancellationToken cancellationToken)
        {
            if (settings == null || source == null) return VodSourceTestResult.Failed("unavailable");
            var site = settings.Sites?.FirstOrDefault(s => string.Equals(s.Id, source.SiteId, StringComparison.Ordinal));
            if (site == null || !site.Enabled || string.IsNullOrWhiteSpace(site.Api))
                return VodSourceTestResult.Failed("unavailable");
            var url = !string.IsNullOrWhiteSpace(source.VodId)
                ? VodApiUrl.DetailUrl(site.Api, source.VodId)
                : VodApiUrl.CategoryListUrl(site.Api);
            return await MeasureAsync(HttpClientService.Instance.Client, url, cancellationToken).ConfigureAwait(false);
        }

        internal static async Task<VodSourceTestResult> MeasureAsync(
            HttpClient client,
            string url,
            CancellationToken cancellationToken,
            TimeSpan? timeout = null)
        {
            if (client == null || string.IsNullOrWhiteSpace(url)) return VodSourceTestResult.Failed("unavailable");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout ?? DefaultTimeout);
            var watch = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Accept", "application/json,text/xml,*/*;q=0.8");
                using var response = await client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);
                var latencyMs = (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue);
                if (!response.IsSuccessStatusCode)
                    return VodSourceTestResult.Failed("http " + (int)response.StatusCode, latencyMs);

                var downloadWatch = Stopwatch.StartNew();
                long total = 0;
                using (var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false))
                {
                    var buffer = new byte[32 * 1024];
                    int read;
                    while (total < MaxTestBytes
                           && (read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                    }
                }
                // Small JSON payloads finish in a few milliseconds; a short floor keeps the reported
                // rate from swinging wildly on sub-millisecond timer noise.
                var seconds = Math.Max(downloadWatch.Elapsed.TotalSeconds, 0.05);
                return new VodSourceTestResult(true, latencyMs, total, total / seconds, string.Empty);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return VodSourceTestResult.Failed("timeout", (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return VodSourceTestResult.Failed(ex.Message, (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue));
            }
        }

        public static string FormatLatency(int latencyMs) => latencyMs <= 0 ? "—" : latencyMs + " ms";

        public static string FormatSpeed(double bytesPerSecond)
        {
            if (bytesPerSecond <= 0) return "—";
            if (bytesPerSecond >= 1024 * 1024) return (bytesPerSecond / (1024 * 1024)).ToString("0.0") + " MB/s";
            return Math.Max(1, Math.Round(bytesPerSecond / 1024)).ToString("0") + " KB/s";
        }

        /// <summary>good / fair / slow / unknown buckets shared by the desktop and web badges.</summary>
        public static string LatencyQuality(int latencyMs)
            => latencyMs <= 0 ? "unknown" : latencyMs <= 300 ? "good" : latencyMs <= 800 ? "fair" : "slow";

        public static string SpeedQuality(double bytesPerSecond)
            => bytesPerSecond <= 0 ? "unknown" : bytesPerSecond >= 512 * 1024 ? "good" : bytesPerSecond >= 128 * 1024 ? "fair" : "slow";
    }
}
