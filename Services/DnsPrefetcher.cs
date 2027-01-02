using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public static class DnsPrefetcher
    {
        static readonly ConcurrentDictionary<string, DateTime> _seen = new(StringComparer.OrdinalIgnoreCase);
        static readonly SemaphoreSlim _gate = new(1, 1);
        static int _maxParallel = Math.Max(2, Environment.ProcessorCount / 2);

        // Windows DNS query for SRV records (OPT-6)
        [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint DnsQuery(string lpstrName, ushort wType, uint options, IntPtr pExtra, out IntPtr ppQueryResults, IntPtr pReserved);

        [DllImport("dnsapi.dll", SetLastError = true)]
        private static extern void DnsRecordListFree(IntPtr pRecordList, int freeType);

        private const ushort DNS_TYPE_SRV = 0x0021;
        private const uint DNS_QUERY_STANDARD = 0x00000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct DNS_SRV_DATA
        {
            public ushort nameTarget;   // offset to target name (relative to record start)
            public ushort priority;
            public ushort weight;
            public ushort port;
            public uint padding;        // for alignment
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DNS_RECORD_HEADER
        {
            public IntPtr pNext;
            public IntPtr pName;
            public ushort wType;
            public ushort wDataLength;
            public uint flags;
            public uint dwTtl;
            public uint dwReserved;
            // DNS_SRV_DATA follows at offset 24+
        }

        public static void PrefetchForChannels(IEnumerable<Channel> channels, int maxHosts = 40)
        {
            if (channels == null)
            {
                Logger.Debug("[Source] DNS 预取跳过 reason=null_channels");
                return;
            }
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ch in channels)
            {
                if (ch?.Sources == null) continue;
                foreach (var s in ch.Sources)
                {
                    var h = ExtractHost(s?.Url);
                    if (!string.IsNullOrEmpty(h)) hosts.Add(h);
                    if (hosts.Count >= maxHosts) break;
                }
                if (hosts.Count >= maxHosts) break;
            }
            if (hosts.Count == 0)
            {
                Logger.Debug("[Source] DNS 预取跳过 reason=no_hosts");
                return;
            }
            Logger.Debug($"[Source] DNS 预取调度 hosts={hosts.Count} maxHosts={maxHosts}");
            Task.Run(() => PrefetchHostsAsync(hosts));
        }

        public static void PrefetchForUrls(IEnumerable<string> urls)
        {
            if (urls == null)
            {
                Logger.Debug("[Source] DNS 预取跳过 reason=null_urls");
                return;
            }
            var hosts = new HashSet<string>(urls.Select(ExtractHost).Where(h => !string.IsNullOrEmpty(h))!, StringComparer.OrdinalIgnoreCase);
            if (hosts.Count == 0)
            {
                Logger.Debug("[Source] DNS 预取跳过 reason=no_hosts");
                return;
            }
            Logger.Debug($"[Source] DNS 预取调度 hosts={hosts.Count} source=urls");
            Task.Run(() => PrefetchHostsAsync(hosts));
        }

        static async Task PrefetchHostsAsync(HashSet<string> hosts)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var warmEnabled = AppSettings.Current?.Optimizations?.EnableWarmPoolTable == true;
                if (warmEnabled)
                {
                    foreach (var h in hosts)
                        WarmPoolService.RecordUsed("dns:" + h, "dns", h, "dns", DateTime.UtcNow);
                }
                var nowUtc = DateTime.UtcNow;
                var seenSkipped = hosts.Count(h => _seen.ContainsKey(h));
                var cooldownSkipped = warmEnabled
                    ? hosts.Count(h => !_seen.ContainsKey(h) && WarmPoolService.IsCoolingDown("dns:" + h, nowUtc))
                    : 0;
                var toResolve = hosts
                    .Where(h => !_seen.ContainsKey(h))
                    .Where(h => !warmEnabled || !WarmPoolService.IsCoolingDown("dns:" + h, nowUtc))
                    .ToArray();
                if (toResolve.Length == 0)
                {
                    Logger.Debug($"[Source] DNS 预取跳过 reason=all_seen_or_cooling hosts={hosts.Count} seen={seenSkipped} cooldown={cooldownSkipped} warmTable={warmEnabled}");
                    return;
                }
                Logger.Debug($"[Source] DNS 预取批次开始 hosts={hosts.Count} pending={toResolve.Length} seen={seenSkipped} cooldown={cooldownSkipped} warmTable={warmEnabled} maxParallel={_maxParallel}");
                using var throttler = new SemaphoreSlim(_maxParallel, _maxParallel);
                var tasks = new List<Task>();
                foreach (var h in toResolve)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        await throttler.WaitAsync().ConfigureAwait(false);
                        var hostSw = Stopwatch.StartNew();
                        try
                        {
                            // Skip literals (IPs)
                            if (IPAddress.TryParse(h, out _))
                            {
                                _seen[h] = DateTime.UtcNow;
                                Logger.Debug($"[Source] DNS 预取跳过 host={h} reason=ip_literal");
                                return;
                            }

                            // Try SRV lookup first (OPT-6: for services like _rtp._udp.example.com)
                            var srvTargets = await ResolveSrvRecordsAsync(h).ConfigureAwait(false);

                            // Then resolve the main A/AAAA record
                            var addrs = await Dns.GetHostAddressesAsync(h).ConfigureAwait(false);
                            _seen[h] = DateTime.UtcNow;

                            var resolved = new List<string>();
                            if (addrs != null && addrs.Length > 0)
                                resolved.AddRange(addrs.Select(a => a.ToString()));
                            if (srvTargets.Count > 0)
                                resolved.AddRange(srvTargets);

                            if (resolved.Count > 0)
                            {
                                WarmPoolService.RecordResult("dns:" + h, true, DateTime.UtcNow);
                                Logger.Debug($"[Source] DNS 预解析成功 host={h} addresses={string.Join(",", resolved.Take(3))} addressCount={resolved.Count} srvTargets={srvTargets.Count} elapsed={hostSw.ElapsedMilliseconds}ms");
                            }
                            else
                            {
                                Logger.Debug($"[Source] DNS 预解析结果为空 host={h} elapsed={hostSw.ElapsedMilliseconds}ms reason=no_address");
                            }
                        }
                        catch (Exception ex)
                        {
                            WarmPoolService.RecordResult("dns:" + h, false, DateTime.UtcNow);
                            Logger.Warn($"[Source] DNS 预解析失败 host={h} elapsed={hostSw.ElapsedMilliseconds}ms: {ex.GetType().Name}: {ex.Message}");
                        }
                        finally
                        {
                            throttler.Release();
                        }
                    }));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                Logger.Debug($"[Source] DNS 预取批次完成 hosts={hosts.Count} requested={toResolve.Length} elapsed={sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Source] DNS 预取批次异常 hosts={hosts.Count} elapsed={sw.ElapsedMilliseconds}ms: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // Query SRV records for a domain (OPT-6)
        static async Task<List<string>> ResolveSrvRecordsAsync(string domain)
        {
            var targets = new List<string>();
            try
            {
                // Try common RTP service discovery patterns
                var srvQueries = new[]
                {
                    $"_rtp._udp.{domain}",
                    $"_rtp._tcp.{domain}",
                    $"_mpegts._udp.{domain}"
                };

                foreach (var srvName in srvQueries)
                {
                    try
                    {
                        var result = await Task.Run(() =>
                        {
                            IntPtr ppQueryResults = IntPtr.Zero;
                            uint status = DnsQuery(srvName, DNS_TYPE_SRV, DNS_QUERY_STANDARD, IntPtr.Zero, out ppQueryResults, IntPtr.Zero);
                            if (status != 0 || ppQueryResults == IntPtr.Zero) return IntPtr.Zero;
                            return ppQueryResults;
                        }).ConfigureAwait(false);

                        if (result == IntPtr.Zero) continue;

                        try
                        {
                            var current = result;
                            while (current != IntPtr.Zero)
                            {
                                var header = Marshal.PtrToStructure<DNS_RECORD_HEADER>(current);
                                if (header.wType == DNS_TYPE_SRV && header.wDataLength >= 12)
                                {
                                    // Read target name offset from SRV data (offset 0 in the data section)
                                    var dataOffset = current + Marshal.SizeOf<DNS_RECORD_HEADER>();
                                    var targetOffset = Marshal.ReadInt16(dataOffset);
                                    var targetPtr = current + targetOffset;
                                    var targetName = Marshal.PtrToStringUni(targetPtr);
                                    if (!string.IsNullOrEmpty(targetName) && !targets.Contains(targetName))
                                        targets.Add(targetName);
                                }
                                current = header.pNext;
                            }
                        }
                        finally
                        {
                            DnsRecordListFree(result, 0);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Debug($"[Source] DNS SRV 查询失败 name={srvName}: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Source] DNS SRV 查询批次失败 domain={domain}，回退 A/AAAA: {ex.GetType().Name}: {ex.Message}");
            }

            return targets;
        }

        static string? ExtractHost(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            try
            {
                if (url.StartsWith("udp://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("rtp://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("srt://", StringComparison.OrdinalIgnoreCase)) return null;
                if (Uri.TryCreate(url, UriKind.Absolute, out var u))
                {
                    return u.Host;
                }
            }
            catch { }
            return null;
        }
    }
}
