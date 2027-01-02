using System;
using System.Net;
using LibmpvIptvClient.Diagnostics;
using Microsoft.Win32;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Reads proxy settings directly from the Windows Registry to bypass .NET's caching mechanisms.
    /// Uses a short TTL cache to reduce per-connection registry overhead.
    /// </summary>
    public class RegistryProxyProvider : IWebProxy
    {
        public ICredentials? Credentials { get; set; }

        // Cache proxy result for 5 seconds to avoid per-connection registry reads (OPT-1)
        private static (Uri? proxy, string[] overrides, DateTime cachedAt) _cachedProxy = (null, Array.Empty<string>(), DateTime.MinValue);
        private const int ProxyCacheTtlMs = 5000;

        private static (Uri? proxy, string[] overrides) GetProxyConfig()
        {
            if ((DateTime.Now - _cachedProxy.cachedAt).TotalMilliseconds < ProxyCacheTtlMs)
            {
                return (_cachedProxy.proxy, _cachedProxy.overrides);
            }

            Uri? proxy = null;
            string[] overrides = Array.Empty<string>();
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (key == null)
                    {
                        Logger.Debug("[App] 系统代理注册表键不存在，回退直连");
                    }
                    else
                    {
                        var proxyEnable = key.GetValue("ProxyEnable") as int?;
                        if (proxyEnable == 1)
                        {
                            var proxyServer = key.GetValue("ProxyServer") as string;
                            proxy = ParseProxyServer(proxyServer);
                            var proxyOverride = key.GetValue("ProxyOverride") as string;
                            if (!string.IsNullOrWhiteSpace(proxyOverride))
                            {
                                overrides = proxyOverride.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries);
                            }
                            Logger.Debug($"[App] 系统代理读取完成 enabled=True proxyServer={proxyServer ?? ""} proxy={proxy?.ToString() ?? "direct"} overrides=[{string.Join(",", overrides)}]");
                        }
                        else
                        {
                            Logger.Debug($"[App] 系统代理未启用，使用直连 proxyEnable={(proxyEnable.HasValue ? proxyEnable.Value.ToString() : "null")}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Fallback: ignore
                Logger.Warn($"[App] 读取系统代理失败，回退直连: {ex.GetType().Name}: {ex.Message}");
            }

            _cachedProxy = (proxy, overrides, DateTime.Now);
            return (proxy, overrides);
        }

        public Uri? GetProxy(Uri destination)
        {
            if (destination != null && IsBypassed(destination)) return null;
            return GetProxyConfig().proxy;
        }

        /// <summary>
        /// Parses the Windows "ProxyServer" registry value. It is either a single "host:port" or a
        /// per-protocol list such as "http=host:port;https=host:port" (also "socks=...", "ftp=...").
        /// The previous implementation nested "!Contains('=')" inside "Contains('=')", which can never be
        /// true, so every per-protocol value was silently ignored and the app went direct.
        /// </summary>
        public static Uri? ParseProxyServer(string? proxyServer)
        {
            if (string.IsNullOrWhiteSpace(proxyServer))
            {
                Logger.Debug($"[App] 系统代理地址为空，回退直连 value={proxyServer ?? ""}");
                return null;
            }

            var value = proxyServer.Trim();

            if (value.Contains('='))
            {
                string? httpEntry = null;
                string? firstEntry = null;

                foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = part.Split('=', 2);
                    if (kv.Length != 2) continue;

                    var scheme = kv[0].Trim().ToLowerInvariant();
                    var host = kv[1].Trim();
                    if (host.Length == 0 || scheme.Length == 0) continue;

                    firstEntry ??= host;
                    if (scheme == "http") httpEntry ??= host;
                }

                value = httpEntry ?? firstEntry ?? "";
                Logger.Debug($"[App] 系统代理按协议解析 raw={proxyServer} selected={value} source={(httpEntry != null ? "http" : firstEntry != null ? "first" : "none")}");
            }

            if (value.Length == 0)
            {
                Logger.Warn($"[App] 系统代理地址无有效主机，回退直连 raw={proxyServer}");
                return null;
            }
            if (!value.Contains("://")) value = "http://" + value;

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            {
                Logger.Warn($"[App] 系统代理地址解析失败，回退直连 raw={proxyServer} parsed={value}");
                return null;
            }
            Logger.Debug($"[App] 系统代理地址解析完成 proxy={uri}");
            return uri;
        }

        public bool IsBypassed(Uri host)
        {
            if (host == null) return true;
            if (IsPrivateOrLocalUri(host)) return true;

            var (_, overrides) = GetProxyConfig();
            if (overrides.Length > 0)
            {
                var hostName = host.Host;
                foreach (var raw in overrides)
                {
                    var pattern = raw.Trim();
                    if (pattern.Length == 0) continue;
                    if (string.Equals(pattern, "<local>", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!hostName.Contains('.')) return true;
                        continue;
                    }
                    // Strip optional scheme or port from override entry
                    var schemeIdx = pattern.IndexOf("://", StringComparison.Ordinal);
                    if (schemeIdx >= 0) pattern = pattern.Substring(schemeIdx + 3);
                    var colonIdx = pattern.LastIndexOf(':');
                    if (colonIdx > 0 && !pattern.Contains(']')) pattern = pattern.Substring(0, colonIdx);

                    if (MatchesWildcard(hostName, pattern)) return true;
                }
            }

            return false;
        }

        public static bool IsPrivateOrLocalUri(Uri? uri)
        {
            if (uri == null) return false;
            if (uri.IsLoopback) return true;

            var host = uri.Host;
            if (string.IsNullOrWhiteSpace(host)) return false;
            if (!host.Contains('.') && !host.Contains(':')) return true;

            if (IPAddress.TryParse(host, out var ip))
            {
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                if (IPAddress.IsLoopback(ip)) return true;

                if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    var b = ip.GetAddressBytes();
                    if (b[0] == 10) return true;                                  // 10.0.0.0/8
                    if (b[0] == 127) return true;                                 // 127.0.0.0/8
                    if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;     // 172.16.0.0/12
                    if (b[0] == 192 && b[1] == 168) return true;                  // 192.168.0.0/16
                    if (b[0] == 169 && b[1] == 254) return true;                  // 169.254.0.0/16
                    if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;    // 100.64.0.0/10 (CGNAT/Tailscale)
                }
                else if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                {
                    if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
                    var b = ip.GetAddressBytes();
                    if ((b[0] & 0xFE) == 0xFC) return true;                       // fc00::/7 (ULA)
                }
            }
            return false;
        }

        private static bool MatchesWildcard(string text, string pattern)
        {
            if (string.Equals(pattern, "*", StringComparison.Ordinal)) return true;
            var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
                .Replace(@"\*", ".*")
                .Replace(@"\?", ".") + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(text, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
    }
}
