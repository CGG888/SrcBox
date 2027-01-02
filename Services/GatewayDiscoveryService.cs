using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public sealed class GatewayEndpoint
    {
        public GatewayType Type { get; init; }
        public Uri PlaylistUri { get; init; } = null!;
    }

    /// <summary>
    /// Discovery-only orchestration. Results are ephemeral probes; nothing here persists tokens,
    /// writes sources, registers channels or caches playlists.
    /// </summary>
    public sealed class GatewayDiscoveryService : IDisposable
    {
        public const int DefaultScanConcurrency = 160;
        public const int SweepConnectTimeoutMs = 300;
        public const int PriorityConnectTimeoutMs = 1000;

        /// <summary>
        /// Frequently used alternate HTTP ports for the built-in gateways. Include 8089 because
        /// OmniIPTV deployments may be assigned a custom port next to the usual 8080 range.
        /// Arbitrary ports cannot be inferred without a service advertisement, so explicit manual
        /// host:port stays available.
        /// </summary>
        public static IReadOnlyList<int> AlternatePorts { get; } = Array.AsReadOnly(new[]
        {
            8089, 8081, 8088, 8090, 8000, 80, 8008, 8082, 8091, 8181, 8888, 9000, 9090, 3000, 5000, 10000, 18080
        });

        private static readonly int[] DefaultPorts = { 5140, 8080 };
        private sealed class ScanPortTarget
        {
            public string Host { get; init; } = "";
            public int Port { get; init; }
        }

        private readonly GatewayHttpClient _http;
        private readonly bool _ownsHttp;
        private readonly Rtp2HttpdDiscoveryAdapter _rtp;
        private readonly OmniIptvDiscoveryAdapter _omni;

        public GatewayDiscoveryService(GatewayHttpClient? http = null)
        {
            _http = http ?? new GatewayHttpClient();
            _ownsHttp = http == null;
            _rtp = new Rtp2HttpdDiscoveryAdapter(_http);
            _omni = new OmniIptvDiscoveryAdapter(_http);
        }

        public IReadOnlyList<GatewayScanRange> GetAutomaticScanRanges()
        {
            var ranges = LanGatewayScanner.GetScanRanges();
            Diagnostics.Logger.Debug($"[Gateway] 自动扫描网段 count={ranges.Count} ranges={string.Join(",", ranges.Select(r => r.Network))}");
            return ranges;
        }

        public static IReadOnlyList<GatewayEndpoint> BuildDefaultEndpoints(string host, int port, string scheme = "http")
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Host is required.", nameof(host));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            if (scheme != Uri.UriSchemeHttp && scheme != Uri.UriSchemeHttps)
                throw new ArgumentException("Only HTTP(S) endpoints are supported.", nameof(scheme));
            var endpoints = new[]
            {
                new GatewayEndpoint { Type = GatewayType.Rtp2Httpd, PlaylistUri = BuildUri(scheme, host, port, "/playlist.m3u") },
                new GatewayEndpoint { Type = GatewayType.OmniIptvEngine, PlaylistUri = BuildUri(scheme, host, port, "/iptv.m3u") }
            };
            Diagnostics.Logger.Debug($"[Gateway] 构造默认端点 scheme={scheme} host={host} port={port} count={endpoints.Length}");
            return endpoints;
        }

        /// <summary>Accepts only an HTTP(S) host:port (optional trailing slash), never paths/credentials.</summary>
        public static bool TryParseManualHost(string? input, out Uri origin)
        {
            origin = null!;
            if (string.IsNullOrWhiteSpace(input)) return false;
            var text = input.Trim();
            if (text.Any(char.IsWhiteSpace)) return false;
            var hasScheme = text.Contains("://", StringComparison.Ordinal);
            if (!hasScheme) text = "http://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
            if (string.IsNullOrEmpty(uri.Host) || uri.HostNameType == UriHostNameType.Unknown) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return false;
            if (uri.AbsolutePath != "/" && uri.AbsolutePath.Length != 0) return false;
            var builder = new UriBuilder(uri.Scheme, uri.Host, uri.Port);
            origin = builder.Uri;
            return true;
        }

        private static Uri BuildUri(string scheme, string host, int port, string path)
        {
            // UriBuilder handles IPv6 literals and IDN hosts without manual bracket juggling.
            return new UriBuilder(scheme, host, port, path).Uri;
        }

        public Task<GatewayProbe> ProbeAsync(
            GatewayType candidateType,
            Uri canonicalPlaylistUri,
            string? transientRtpToken,
            CancellationToken cancellationToken,
            int timeoutMs = GatewayHttpClient.DefaultTimeoutMs)
        {
            if (canonicalPlaylistUri == null) throw new ArgumentNullException(nameof(canonicalPlaylistUri));
            if (!canonicalPlaylistUri.IsAbsoluteUri ||
                (canonicalPlaylistUri.Scheme != Uri.UriSchemeHttp && canonicalPlaylistUri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(canonicalPlaylistUri.UserInfo) ||
                !string.IsNullOrEmpty(canonicalPlaylistUri.Query) ||
                !string.IsNullOrEmpty(canonicalPlaylistUri.Fragment))
                throw new ArgumentException("A canonical HTTP(S) URL is required.", nameof(canonicalPlaylistUri));
            var expectedPath = candidateType == GatewayType.Rtp2Httpd ? "/playlist.m3u" : "/iptv.m3u";
            if (!string.Equals(canonicalPlaylistUri.AbsolutePath, expectedPath, StringComparison.Ordinal))
                throw new ArgumentException("Unexpected gateway playlist path.", nameof(canonicalPlaylistUri));

            IGatewayDiscoveryAdapter adapter = candidateType == GatewayType.Rtp2Httpd ? _rtp : _omni;
            Diagnostics.Logger.Debug($"[Gateway] 开始探测 type={candidateType} url={canonicalPlaylistUri.AbsoluteUri} hasToken={!string.IsNullOrEmpty(transientRtpToken)} timeoutMs={timeoutMs}");
            return adapter.ProbeAsync(canonicalPlaylistUri, candidateType == GatewayType.Rtp2Httpd ? transientRtpToken : null,
                cancellationToken, timeoutMs);
        }

        public IReadOnlyList<GatewayEndpoint> BuildManualEndpoints(string hostPortInput)
        {
            if (!TryParseManualHost(hostPortInput, out var origin))
                throw new ArgumentException("Enter a host and port, for example 192.168.1.10:8080.", nameof(hostPortInput));
            return BuildDefaultEndpoints(origin.Host, origin.Port, origin.Scheme);
        }

        /// <summary>
        /// Bounded local scan: default gateways/local addresses first, then default ports, then
        /// alternate ports. Each closed/silent port is rejected by a short TCP preflight; HTTP
        /// probes only run on open ports. Open-port results are delivered progressively.
        /// </summary>
        public Task ScanAsync(
            IReadOnlyList<GatewayScanRange> ranges,
            Func<GatewayProbe, Task> onResult,
            CancellationToken cancellationToken,
            int maxConcurrency = DefaultScanConcurrency,
            int timeoutMs = GatewayHttpClient.DefaultTimeoutMs)
            => ScanCoreAsync(
                ranges, onResult, cancellationToken, maxConcurrency, timeoutMs,
                IsTcpPortOpenAsync,
                (type, uri, token, requestTimeoutMs) => ProbeAsync(type, uri, null, token, requestTimeoutMs));

        internal Task ScanForTestAsync(
            IReadOnlyList<GatewayScanRange> ranges,
            Func<GatewayProbe, Task> onResult,
            Func<string, int, int, CancellationToken, Task<bool>> canConnect,
            Func<GatewayType, Uri, CancellationToken, int, Task<GatewayProbe>> probeOne,
            CancellationToken cancellationToken,
            int maxConcurrency = DefaultScanConcurrency)
            => ScanCoreAsync(ranges, onResult, cancellationToken, maxConcurrency,
                GatewayHttpClient.DefaultTimeoutMs, canConnect, probeOne);

        private async Task ScanCoreAsync(
            IReadOnlyList<GatewayScanRange> ranges,
            Func<GatewayProbe, Task> onResult,
            CancellationToken cancellationToken,
            int maxConcurrency,
            int timeoutMs,
            Func<string, int, int, CancellationToken, Task<bool>> canConnect,
            Func<GatewayType, Uri, CancellationToken, int, Task<GatewayProbe>> probeOne)
        {
            if (ranges == null) throw new ArgumentNullException(nameof(ranges));
            if (onResult == null) throw new ArgumentNullException(nameof(onResult));
            if (canConnect == null) throw new ArgumentNullException(nameof(canConnect));
            if (probeOne == null) throw new ArgumentNullException(nameof(probeOne));
            var (priorityHosts, sweepHosts) = BuildHostPriority(ranges);
            var workerCount = Math.Clamp(maxConcurrency, 1, 256);
            var clock = Stopwatch.StartNew();
            Diagnostics.Logger.Info($"[Gateway] 网络扫描开始 ranges={ranges.Count} priorityHosts={priorityHosts.Count} sweepHosts={sweepHosts.Count} concurrency={workerCount} timeoutMs={timeoutMs}");

            // Priority hosts are completed first so a local/default gateway appears immediately.
            // Then default ports are exhausted across the subnet before alternate ports are tried.
            try
            {
                await RunStageAsync(BuildTargets(priorityHosts, DefaultPorts), PriorityConnectTimeoutMs).ConfigureAwait(false);
                await RunStageAsync(BuildTargets(priorityHosts, AlternatePorts), PriorityConnectTimeoutMs).ConfigureAwait(false);
                await RunStageAsync(BuildTargets(sweepHosts, DefaultPorts), SweepConnectTimeoutMs).ConfigureAwait(false);
                await RunStageAsync(BuildTargets(sweepHosts, AlternatePorts), SweepConnectTimeoutMs).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Diagnostics.Logger.Info($"[Gateway] 网络扫描已取消 ranges={ranges.Count} elapsed={clock.ElapsedMilliseconds}ms");
                throw;
            }
            Diagnostics.Logger.Info($"[Gateway] 网络扫描完成 ranges={ranges.Count} elapsed={clock.ElapsedMilliseconds}ms");

            async Task RunStageAsync(IReadOnlyList<ScanPortTarget> targets, int connectTimeoutMs)
            {
                if (targets.Count == 0) return;
                Diagnostics.Logger.Debug($"[Gateway] 扫描阶段开始 targets={targets.Count} connectTimeoutMs={connectTimeoutMs}");
                var options = new ParallelOptions
                {
                    CancellationToken = cancellationToken,
                    MaxDegreeOfParallelism = workerCount
                };
                await Parallel.ForEachAsync(targets, options, async (target, token) =>
                {
                    bool open;
                    try
                    {
                        open = await canConnect(target.Host, target.Port, connectTimeoutMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    if (!open) return;
                    Diagnostics.Logger.Debug($"[Gateway] TCP 端口开放 host={target.Host} port={target.Port}");

                    // A user-chosen port may run either gateway type. Probe both protocols, but only
                    // after TCP has confirmed that the port is open. No credentials are ever sent.
                    GatewayProbe[] probes;
                    try
                    {
                        var rtpUri = BuildUri("http", target.Host, target.Port, "/playlist.m3u");
                        var omniUri = BuildUri("http", target.Host, target.Port, "/iptv.m3u");
                        probes = await Task.WhenAll(
                            probeOne(GatewayType.Rtp2Httpd, rtpUri, token, timeoutMs),
                            probeOne(GatewayType.OmniIptvEngine, omniUri, token, timeoutMs)).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    foreach (var probe in probes)
                        await onResult(probe).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
        }

        private static (IReadOnlyList<string> Priority, IReadOnlyList<string> Sweep) BuildHostPriority(
            IReadOnlyList<GatewayScanRange> ranges)
        {
            var priority = new List<string>();
            var prioritySeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sweep = new List<string>();
            var sweepSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddPriority(string? host)
            {
                if (string.IsNullOrWhiteSpace(host)) return;
                var text = host.Trim();
                if (prioritySeen.Add(text)) priority.Add(text);
            }

            // Router/default gateway first, then this machine's LAN address and loopback. This makes
            // the most likely gateway and a locally hosted gateway visible without waiting for /24.
            foreach (var range in ranges)
            {
                if (range == null) continue;
                if (range.GatewayAddresses != null)
                    foreach (var gateway in range.GatewayAddresses) AddPriority(gateway);
            }
            foreach (var range in ranges)
                if (range != null) AddPriority(range.LocalAddress);
            AddPriority("127.0.0.1");

            foreach (var range in ranges)
            {
                if (range == null) continue;
                for (var host = range.Start; host <= range.End; host++)
                {
                    var ip = LanGatewayScanner.GetHostAddress(range, host);
                    if (prioritySeen.Contains(ip) || !sweepSeen.Add(ip)) continue;
                    sweep.Add(ip);
                }
            }
            return (priority, sweep);
        }

        private static IReadOnlyList<ScanPortTarget> BuildTargets(IReadOnlyList<string> hosts, IReadOnlyList<int> ports)
        {
            // Port-major order: all hosts are checked on the most likely default/alternate port first.
            var targets = new List<ScanPortTarget>(hosts.Count * ports.Count);
            foreach (var port in ports)
                foreach (var host in hosts)
                    targets.Add(new ScanPortTarget { Host = host, Port = port });
            return targets;
        }

        private static async Task<bool> IsTcpPortOpenAsync(
            string host, int port, int timeoutMs, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Math.Max(1, timeoutMs));
            using var client = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
                return client.Connected;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (SocketException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (_ownsHttp)
            {
                _http.Dispose();
                Diagnostics.Logger.Debug("[Gateway] 发现服务已释放 ownsHttp=true");
            }
        }
    }
}
