using System;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Resolves Douban metadata and image URLs through a user-supplied proxy prefix/template.
    /// Direct is the default and the only built-in route: no third-party public proxy is shipped.
    /// </summary>
    public static class DoubanProxyResolver
    {
        public static string ResolveDataUrl(string url, VodSettings? settings)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            var trimmed = url.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return trimmed;

            var mode = settings?.DoubanDataProxy ?? DoubanDataProxy.Direct;
            if (mode != DoubanDataProxy.Custom) return trimmed;
            var resolved = WrapCustom(trimmed, settings?.DoubanDataProxyUrl);
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣资料代理已应用 url={trimmed} proxyUrl={resolved}");
            return resolved;
        }

        public static string ResolveImageUrl(string url, VodSettings? settings)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            var trimmed = url.Trim();
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) trimmed = "https:" + trimmed;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return trimmed;

            // Only Douban image hosts are rewritten; source-site posters stay untouched.
            if (!IsDoubanImageHost(uri.Host)) return trimmed;

            var mode = settings?.DoubanImageProxy ?? DoubanImageProxy.Direct;
            if (mode != DoubanImageProxy.Custom) return trimmed;
            var resolved = WrapCustom(trimmed, settings?.DoubanImageProxyUrl);
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 豆瓣图片代理已应用 url={trimmed} proxyUrl={resolved}");
            return resolved;
        }

        public static bool IsValidCustomProxyUrl(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            var trimmed = value.Trim();
            var probe = trimmed.Replace("{url}", "https%3A%2F%2Fexample.com");
            return Uri.TryCreate(probe, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        static bool IsDoubanImageHost(string host) =>
            host.EndsWith(".doubanio.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("doubanio.com", StringComparison.OrdinalIgnoreCase);

        static string WrapCustom(string url, string? custom)
        {
            var prefix = (custom ?? string.Empty).Trim();
            if (prefix.Length == 0) return url;
            var escaped = Uri.EscapeDataString(url);
            return prefix.Contains("{url}", StringComparison.Ordinal)
                ? prefix.Replace("{url}", escaped, StringComparison.Ordinal)
                : prefix + escaped;
        }
    }
}
