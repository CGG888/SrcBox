using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services
{
    public enum UpstreamProbeOutcome
    {
        Reachable = 0,
        Offline = 1,
        Inconclusive = 2
    }

    public sealed record UpstreamProbeResult(UpstreamProbeOutcome Outcome, string Host, int Port, string Detail)
    {
        public bool IsOffline => Outcome == UpstreamProbeOutcome.Offline;
        public bool IsReachable => Outcome == UpstreamProbeOutcome.Reachable;

        /// <summary>Host:port suitable for logs and user notices (never includes credentials).</summary>
        public string Endpoint => Port > 0 ? $"{Host}:{Port}" : Host;
    }

    /// <summary>
    /// Cheap TCP reachability check used when playback stopped receiving data. It never touches
    /// credentials or application protocol semantics: it only distinguishes "upstream host is
    /// unreachable" from "host accepts connections but sends no media".
    /// </summary>
    public static class UpstreamReachabilityProbe
    {
        public const int DefaultTimeoutMs = 3000;

        public static bool TryGetEndpoint(string? url, out string host, out int port, out string scheme)
        {
            host = "";
            port = 0;
            scheme = "";
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host)) return false;
            scheme = uri.Scheme.ToLowerInvariant();
            host = uri.Host;
            port = uri.Port;
            if (port <= 0)
            {
                port = scheme switch
                {
                    "https" => 443,
                    "rtsp" => 554,
                    _ => 80
                };
            }
            return true;
        }

        public static async Task<UpstreamProbeResult> ProbeAsync(
            string? url, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            if (!TryGetEndpoint(url, out var host, out var port, out var scheme))
            {
                return new UpstreamProbeResult(UpstreamProbeOutcome.Inconclusive, "", 0, "invalid-url");
            }

            // Only connection-oriented protocols have a meaningful TCP endpoint. Multicast RTP and
            // raw UDP have none, so report Inconclusive instead of blaming the network.
            if (scheme != "http" && scheme != "https" && scheme != "rtsp")
            {
                return new UpstreamProbeResult(UpstreamProbeOutcome.Inconclusive, host, port, $"scheme-{scheme}");
            }

            var budget = timeout.HasValue && timeout.Value > TimeSpan.Zero
                ? timeout.Value
                : TimeSpan.FromMilliseconds(DefaultTimeoutMs);

            using var client = new TcpClient();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(budget);
            try
            {
                await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
                return new UpstreamProbeResult(UpstreamProbeOutcome.Reachable, host, port, "tcp-connected");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new UpstreamProbeResult(UpstreamProbeOutcome.Offline, host, port, "connect-timeout");
            }
            catch (SocketException ex)
            {
                return new UpstreamProbeResult(UpstreamProbeOutcome.Offline, host, port, ex.SocketErrorCode.ToString());
            }
            catch (Exception ex)
            {
                return new UpstreamProbeResult(UpstreamProbeOutcome.Inconclusive, host, port, ex.GetType().Name);
            }
        }
    }
}
