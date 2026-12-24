using System;
using System.Text.RegularExpressions;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Optional third-party parse interface (解析接口). The configured address is combined with the
    /// actual m3u8 URL to build the address handed straight to mpv, e.g.
    /// <c>https://host/?url=</c> + <c>https://cdn/a/index.m3u8</c> gives
    /// <c>https://host/?url=https://cdn/a/index.m3u8</c>. An empty value keeps the feature off.
    /// </summary>
    public static class VodParseInterface
    {
        public const string Placeholder = "{url}";

        static readonly Regex PlaceholderRegex = new(
            "\\{url\\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Validates a user-entered parse interface address or template.</summary>
        public static bool TryNormalize(string? input, out string normalized)
        {
            normalized = "";
            var raw = (input ?? "").Trim();
            if (raw.Length == 0) return false;
            var probe = PlaceholderRegex.Replace(raw, "x");
            if (!Uri.TryCreate(probe, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
            if (string.IsNullOrWhiteSpace(uri.Host)) return false;
            normalized = raw;
            return true;
        }

        /// <summary>Returns the configured parse interface when one is set and valid.</summary>
        public static bool TryResolve(VodSettings? settings, out string template)
        {
            template = "";
            if (settings == null || string.IsNullOrWhiteSpace(settings.ParseInterfaceUrl)) return false;
            return TryNormalize(settings.ParseInterfaceUrl, out template);
        }

        /// <summary>
        /// Combines the parse interface address/template with the actual m3u8 address. The combined
        /// URL is played directly by mpv; no HTTP probe is performed here.
        /// </summary>
        public static string BuildPlayUrl(string template, string sourceUrl)
        {
            var raw = (template ?? "").Trim();
            var source = (sourceUrl ?? "").Trim();
            if (raw.Length == 0 || source.Length == 0) return source;
            if (PlaceholderRegex.IsMatch(raw))
                return PlaceholderRegex.Replace(raw, _ => source);
            if (raw.EndsWith("=", StringComparison.Ordinal) ||
                raw.EndsWith("?", StringComparison.Ordinal) ||
                raw.EndsWith("&", StringComparison.Ordinal) ||
                raw.EndsWith("/", StringComparison.Ordinal))
                return raw + source;
            var separator = raw.Contains('?') ? "&" : "?";
            return raw + separator + "url=" + source;
        }

        /// <summary>Convenience helper: returns the playable address for the configured interface.</summary>
        public static bool TryBuildPlayUrl(VodSettings? settings, string sourceUrl, out string playUrl)
        {
            playUrl = sourceUrl ?? "";
            if (!TryResolve(settings, out var template)) return false;
            if (string.IsNullOrWhiteSpace(sourceUrl)) return false;
            playUrl = BuildPlayUrl(template, sourceUrl);
            return !string.IsNullOrWhiteSpace(playUrl);
        }
    }
}
