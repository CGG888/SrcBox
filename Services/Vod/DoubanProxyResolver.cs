using System;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Resolves Douban metadata and image URLs through the built-in public proxy presets or a
    /// user-supplied proxy prefix/template. Pure functions so the routing can be unit tested offline.
    /// </summary>
    public static class DoubanProxyResolver
    {
        public const string CorsProxyZweiPrefix = "https://ciao-cors.is-an.org/";
        public const string CmliussssTencentSuffix = ".cmliussss.net";
        public const string CmliussssAliSuffix = ".cmliussss.com";
        public const string ImageCdnTencentHost = "img.doubanio.cmliussss.net";
        public const string ImageCdnAliHost = "img.doubanio.cmliussss.com";
        public const string Img3Host = "img3.doubanio.com";

        public static string ResolveDataUrl(string url, VodSettings? settings)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            var trimmed = url.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return trimmed;

            var mode = settings?.DoubanDataProxy ?? DoubanDataProxy.Direct;
            return mode switch
            {
                DoubanDataProxy.CorsProxyZwei => CorsProxyZweiPrefix + Uri.EscapeDataString(trimmed),
                DoubanDataProxy.CmliusssTencent => RewriteHost(uri, CmliussssTencentSuffix),
                DoubanDataProxy.CmliusssAli => RewriteHost(uri, CmliussssAliSuffix),
                DoubanDataProxy.Custom => WrapCustom(trimmed, settings?.DoubanDataProxyUrl),
                _ => trimmed
            };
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
            return mode switch
            {
                DoubanImageProxy.Img3 => ReplaceHost(uri, Img3Host),
                DoubanImageProxy.CmliusssTencent => ReplaceHost(uri, ImageCdnTencentHost),
                DoubanImageProxy.CmliusssAli => ReplaceHost(uri, ImageCdnAliHost),
                DoubanImageProxy.Custom => WrapCustom(trimmed, settings?.DoubanImageProxyUrl),
                _ => trimmed
            };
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

        static string RewriteHost(Uri uri, string suffix)
        {
            if (!uri.Host.EndsWith("douban.com", StringComparison.OrdinalIgnoreCase)) return uri.ToString();
            // e.g. movie.douban.com .cmliussss.net -> movie.douban.cmliussss.net
            var stem = uri.Host.Substring(0, uri.Host.Length - "douban.com".Length) + "douban";
            var builder = new UriBuilder(uri) { Host = stem + suffix };
            return builder.Uri.ToString();
        }

        static string ReplaceHost(Uri uri, string host)
        {
            var builder = new UriBuilder(uri) { Host = host };
            return builder.Uri.ToString();
        }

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
