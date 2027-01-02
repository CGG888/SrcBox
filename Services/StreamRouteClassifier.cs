using System;
using System.Net;
using System.Net.Sockets;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public enum StreamRouteKind
    {
        Unknown = 0,
        MulticastUdp = 1,
        UnicastUdp = 2,
        Rtsp = 3,
        Http = 4,
        Hls = 5,
        File = 6
    }

    public readonly record struct StreamRouteInfo(
        StreamRouteKind Kind,
        string Protocol,
        bool IsMulticastAddress,
        bool IsMulticastRoute,
        string Reason);

    /// <summary>
    /// Read-only CAP-SRC-ROUTE recogniser: identifies the URL protocol and whether its host is inside
    /// the IPv4 multicast block 224.0.0.0/4 (or IPv6 ff00::/8). It never overrides the existing
    /// IsMulticast/FCC/UDP decisions; an unparsable or unrecognised URL stays Unknown so callers
    /// keep their manual setting.
    /// </summary>
    public static class StreamRouteClassifier
    {
        public static bool IsMulticastAddress(IPAddress? address)
        {
            if (address == null) return false;
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = address.GetAddressBytes();
                return (bytes[0] & 0xF0) == 0xE0; // 224.0.0.0/4
            }
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
                return address.IsIPv6Multicast; // ff00::/8
            return false;
        }

        static bool TryParseHostAddress(string? host, out IPAddress? address)
        {
            address = null;
            if (string.IsNullOrWhiteSpace(host)) return false;
            var value = host!.Trim().Trim('[', ']');
            return IPAddress.TryParse(value, out address);
        }

        static bool HasHlsExtension(Uri uri)
        {
            var path = uri.AbsolutePath ?? "";
            return path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase);
        }

        public static StreamRouteInfo Classify(string? url)
        {
            var info = ClassifyCore(url);
            Logger.Debug($"[Source] 路由分类 url={url ?? ""} kind={info.Kind} protocol={info.Protocol} multicastAddress={info.IsMulticastAddress} multicastRoute={info.IsMulticastRoute} reason={info.Reason}");
            return info;
        }

        static StreamRouteInfo ClassifyCore(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return new StreamRouteInfo(StreamRouteKind.Unknown, "", false, false, "empty-url");

            var text = url!.Trim();
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Scheme))
                return new StreamRouteInfo(StreamRouteKind.Unknown, "", false, false, "invalid-url");

            var scheme = uri.Scheme.ToLowerInvariant();
            var multicastAddress = TryParseHostAddress(uri.Host, out var address) && IsMulticastAddress(address);

            switch (scheme)
            {
                case "rtp":
                case "udp":
                    return new StreamRouteInfo(
                        multicastAddress ? StreamRouteKind.MulticastUdp : StreamRouteKind.UnicastUdp,
                        scheme,
                        multicastAddress,
                        multicastAddress,
                        multicastAddress ? "multicast-block" : "unicast-host");
                case "rtsp":
                case "rtsps":
                    return new StreamRouteInfo(StreamRouteKind.Rtsp, scheme, multicastAddress, false, "rtsp-scheme");
                case "http":
                case "https":
                    return new StreamRouteInfo(
                        HasHlsExtension(uri) ? StreamRouteKind.Hls : StreamRouteKind.Http,
                        scheme,
                        multicastAddress,
                        false,
                        HasHlsExtension(uri) ? "hls-extension" : "http-scheme");
                case "file":
                    return new StreamRouteInfo(StreamRouteKind.File, scheme, false, false, "file-scheme");
                default:
                    return new StreamRouteInfo(StreamRouteKind.Unknown, scheme, multicastAddress, false, "unsupported-scheme");
            }
        }
    }
}
