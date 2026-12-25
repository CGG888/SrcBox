using System;
using System.Net;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    public readonly record struct MpegTsProbeOptions(string ProbeSize, string AnalyzeDuration);

    /// <summary>
    /// Selects mpv/libavformat probe parameters for MPEG-TS streams based on playback mode and
    /// source locality. Tight low-latency probing is scoped to real-time / LAN-paced TS streams
    /// (e.g. /rtp/, udp://, proto=http, or LAN/loopback gateways) so public high-bitrate 4K HEVC
    /// and multi-audio-track VOD TS sources keep the full track-detection probe budget.
    /// </summary>
    public static class MpegTsProbeRules
    {
        public static readonly MpegTsProbeOptions Recording = new("5000000", "1000000");
        public static readonly MpegTsProbeOptions VodDefault = new("262144", "1.0");
        public static readonly MpegTsProbeOptions VodRealtimeOrLan = new("32768", "0.2");
        public static readonly MpegTsProbeOptions Live = new("32", "0");

        public static bool IsMpegTsUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var u = url.Trim().ToLowerInvariant();
            var pathOnly = u.Split('?')[0];
            return u.Contains("/rtp/")
                || pathOnly.EndsWith(".ts", StringComparison.Ordinal)
                || u.Contains("proto=http")
                || u.StartsWith("udp://", StringComparison.Ordinal);
        }

        public static bool IsRealtimeOrLanTsUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var u = url.Trim().ToLowerInvariant();
            if (u.Contains("/rtp/") || u.Contains("proto=http") || u.StartsWith("udp://", StringComparison.Ordinal))
                return true;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
                return false;
            return IsLanOrLoopbackHost(uri.Host);
        }

        public static MpegTsProbeOptions Resolve(string? url, PlaybackBufferMode bufferMode, bool recordingMode)
        {
            if (recordingMode) return Recording;
            if (bufferMode == PlaybackBufferMode.Vod)
                return IsRealtimeOrLanTsUrl(url) ? VodRealtimeOrLan : VodDefault;
            return Live;
        }

        static bool IsLanOrLoopbackHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            var h = host.Trim().Trim('[', ']');
            if (string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase) ||
                h.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                h.EndsWith(".lan", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!IPAddress.TryParse(h, out var ip)) return false;
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                if (bytes[0] == 10) return true;
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
                if (bytes[0] == 192 && bytes[1] == 168) return true;
                if (bytes[0] == 169 && bytes[1] == 254) return true;
                return false;
            }
            if (bytes.Length == 16)
            {
                if ((bytes[0] & 0xfe) == 0xfc) return true;
                if (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80) return true;
            }
            return false;
        }
    }
}
