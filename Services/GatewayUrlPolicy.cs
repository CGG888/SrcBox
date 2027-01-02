using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Pure URL rules shared by discovery, HTTP fetching and final playback signing.
    /// Query text is edited as raw text so signatures, parameter order and unresolved
    /// catch-up placeholders survive byte-for-byte.
    /// </summary>
    public static class GatewayUrlPolicy
    {
        public const string RtpTokenParameter = "r2h-token";
        public const string OmniTokenParameter = "admin_token";

        public static bool TryGetHttpUri(string? raw, out Uri uri)
        {
            uri = null!;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var value = raw.Trim();
            if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed)) return false;
            if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;
            if (parsed.HostNameType == UriHostNameType.Unknown || string.IsNullOrEmpty(parsed.Host)) return false;
            if (!string.IsNullOrEmpty(parsed.UserInfo)) return false;
            uri = parsed;
            return true;
        }

        /// <summary>scheme://host[:port] with scheme/host case-normalized and default port omitted.</summary>
        public static string GetOrigin(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri) return "";
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";
            var builder = new UriBuilder(uri.Scheme, uri.IdnHost, uri.IsDefaultPort ? -1 : uri.Port);
            return builder.Uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        }

        public static bool IsSameOrigin(Uri candidate, string origin)
        {
            if (candidate == null || !candidate.IsAbsoluteUri || string.IsNullOrWhiteSpace(origin)) return false;
            if (candidate.Scheme != Uri.UriSchemeHttp && candidate.Scheme != Uri.UriSchemeHttps) return false;
            if (!string.IsNullOrEmpty(candidate.UserInfo)) return false;
            return string.Equals(GetOrigin(candidate), NormalizeOriginText(origin), StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSameOriginUrl(string? rawUrl, string? origin)
        {
            if (string.IsNullOrWhiteSpace(origin) || !TryGetHttpUri(rawUrl, out var uri)) return false;
            return IsSameOrigin(uri, origin);
        }

        public static string NormalizeOriginText(string origin)
        {
            if (Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return GetOrigin(uri);
            }
            return origin.Trim().TrimEnd('/');
        }

        /// <summary>
        /// Removes only the named query parameters from a same-origin absolute HTTP(S) URL.
        /// Third-party URLs and their query strings are never touched.
        /// </summary>
        public static string StripQueryParameters(string? rawUrl, string origin, params string[] parameterNames)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return rawUrl ?? "";
            if (!TryParseRawHttpUrl(rawUrl.Trim(), out var split)) return rawUrl;
            if (!string.Equals(split.Origin, NormalizeOriginText(origin), StringComparison.OrdinalIgnoreCase))
                return rawUrl;

            var names = new HashSet<string>(parameterNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (names.Count == 0 || string.IsNullOrEmpty(split.Query)) return rawUrl;
            var kept = new List<string>();
            foreach (var piece in split.Query.Split('&'))
            {
                var rawName = piece.Split('=', 2)[0];
                var decodedName = DecodeQueryComponent(rawName);
                if (!names.Contains(decodedName)) kept.Add(piece);
            }
            if (kept.Count == split.Query.Split('&').Length) return rawUrl;
            return split.BasePart + (kept.Count > 0 ? "?" + string.Join("&", kept) : "") + split.FragmentPart;
        }

        public static string StripRtpToken(string? rawUrl, string origin)
            => StripQueryParameters(rawUrl, origin, RtpTokenParameter);

        public static string StripGatewayTokens(string? rawUrl, string origin, GatewayType type)
            => type == GatewayType.Rtp2Httpd
                ? StripQueryParameters(rawUrl, origin, RtpTokenParameter)
                : StripQueryParameters(rawUrl, origin, RtpTokenParameter, OmniTokenParameter);

        /// <summary>
        /// Sanitizes the query of an absolute same-origin URL or a relative catch-up template.
        /// Relative templates are never treated as foreign origins: only the named credential
        /// parameters are removed, while placeholders, encoding and remaining parameters survive.
        /// </summary>
        public static string StripGatewayTokensFromTemplate(string? rawUrl, Uri playlistUri, GatewayType type)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return rawUrl ?? "";
            var value = rawUrl.Trim();
            if (TryParseRawHttpUrl(value, out _))
                return StripGatewayTokens(value, GetOrigin(playlistUri), type);
            // Other absolute schemes are not gateway URLs and must be left byte-for-byte intact.
            if (value.Contains("://", StringComparison.Ordinal)) return rawUrl;

            var names = type == GatewayType.Rtp2Httpd
                ? new[] { RtpTokenParameter }
                : new[] { RtpTokenParameter, OmniTokenParameter };
            return StripQueryNames(value, names);
        }

        private static string StripQueryNames(string rawUrl, IEnumerable<string> parameterNames)
        {
            var queryIndex = rawUrl.IndexOf('?');
            if (queryIndex < 0) return rawUrl;
            var fragmentIndex = rawUrl.IndexOf('#', queryIndex + 1);
            var queryEnd = fragmentIndex >= 0 ? fragmentIndex : rawUrl.Length;
            var query = rawUrl.Substring(queryIndex + 1, queryEnd - queryIndex - 1);
            var names = new HashSet<string>(parameterNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var kept = new List<string>();
            foreach (var piece in query.Split('&'))
            {
                var rawName = piece.Split('=', 2)[0];
                if (!names.Contains(DecodeQueryComponent(rawName))) kept.Add(piece);
            }
            if (kept.Count == query.Split('&').Length) return rawUrl;
            var fragment = fragmentIndex >= 0 ? rawUrl.Substring(fragmentIndex) : "";
            if (kept.Count == 0)
            {
                var prefix = rawUrl.Substring(0, queryIndex);
                // A leading '&' is a parameter-only template too; an empty result means no template.
                return prefix == "&" ? "" : prefix + fragment;
            }
            return rawUrl.Substring(0, queryIndex) + "?" + string.Join("&", kept) + fragment;
        }

        public static string StripRtpTokenFromTemplate(string? rawUrl, string origin)
            => StripQueryParameters(rawUrl, origin, RtpTokenParameter);

        /// <summary>
        /// Appends the source's token to a final same-origin URL. Existing parameters are kept
        /// in their original encoding and order; any conflicting token parameter is replaced.
        /// </summary>
        public static string IssueUrl(GatewayBinding? binding, string? token, string? rawUrl)
        {
            if (binding == null || binding.Type != GatewayType.Rtp2Httpd || string.IsNullOrEmpty(token))
                return rawUrl ?? "";
            if (string.IsNullOrWhiteSpace(rawUrl)) return rawUrl ?? "";
            var trimmed = rawUrl.Trim();
            if (!TryParseRawHttpUrl(trimmed, out var split))
            {
                Diagnostics.Logger.Debug($"[Gateway] 令牌未附加 reason=unparseable-url target={trimmed} bindingOrigin={binding.Origin}");
                return rawUrl;
            }
            if (!string.Equals(split.Origin, NormalizeOriginText(binding.Origin), StringComparison.OrdinalIgnoreCase))
            {
                Diagnostics.Logger.Debug($"[Gateway] 令牌未附加 reason=origin-mismatch target={trimmed} bindingOrigin={binding.Origin}");
                return rawUrl;
            }

            var kept = new List<string>();
            if (!string.IsNullOrEmpty(split.Query))
            {
                foreach (var piece in split.Query.Split('&'))
                {
                    var rawName = piece.Split('=', 2)[0];
                    if (!string.Equals(DecodeQueryComponent(rawName), RtpTokenParameter, StringComparison.OrdinalIgnoreCase))
                        kept.Add(piece);
                }
            }
            kept.Add(RtpTokenParameter + "=" + Uri.EscapeDataString(token));
            var issued = split.BasePart + "?" + string.Join("&", kept) + split.FragmentPart;
            Diagnostics.Logger.Debug($"[Gateway] 播放地址已附加令牌 origin={split.Origin} url={issued}");
            return issued;
        }

        public static Uri IssueUri(GatewayBinding? binding, string? token, Uri canonicalUri)
        {
            if (binding == null || binding.Type != GatewayType.Rtp2Httpd || string.IsNullOrEmpty(token))
                return canonicalUri;
            if (!IsSameOrigin(canonicalUri, binding.Origin)) return canonicalUri;
            var issued = IssueUrl(binding, token, canonicalUri.AbsoluteUri);
            return Uri.TryCreate(issued, UriKind.Absolute, out var uri) ? uri : canonicalUri;
        }

        public static bool TryResolveSameOriginHttpUri(string? rawValue, Uri baseUri, out Uri resolved)
        {
            resolved = null!;
            if (string.IsNullOrWhiteSpace(rawValue)) return false;
            var value = rawValue.Trim();
            if (value.Contains('{', StringComparison.Ordinal) || value.Contains('}', StringComparison.Ordinal))
                return false;
            if (!Uri.TryCreate(baseUri, value, out var candidate)) return false;
            if (!IsSameOrigin(candidate, GetOrigin(baseUri))) return false;
            resolved = candidate;
            return true;
        }

        private static string DecodeQueryComponent(string value)
        {
            try { return Uri.UnescapeDataString(value.Replace("+", " ")); }
            catch { return value; }
        }

        private readonly struct RawUrlParts
        {
            public string Origin { get; init; }
            public string BasePart { get; init; }
            public string Query { get; init; }
            public string FragmentPart { get; init; }
        }

        private static bool TryParseRawHttpUrl(string raw, out RawUrlParts parts)
        {
            parts = default;
            var schemeEnd = raw.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd <= 0) return false;
            var scheme = raw.Substring(0, schemeEnd);
            if (!scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                !scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return false;
            var authorityStart = schemeEnd + 3;
            var authorityEnd = raw.IndexOfAny(new[] { '/', '?', '#' }, authorityStart);
            if (authorityEnd < 0) authorityEnd = raw.Length;
            var authority = raw.Substring(authorityStart, authorityEnd - authorityStart);
            if (string.IsNullOrWhiteSpace(authority) || authority.Contains('@')) return false;

            var probe = scheme + "://" + authority + "/";
            if (!Uri.TryCreate(probe, UriKind.Absolute, out var authorityUri)) return false;
            if (authorityUri.Scheme != Uri.UriSchemeHttp && authorityUri.Scheme != Uri.UriSchemeHttps) return false;
            if (!string.IsNullOrEmpty(authorityUri.UserInfo)) return false;
            var normalizedOrigin = GetOrigin(authorityUri);

            var fragmentIndex = raw.IndexOf('#', authorityEnd);
            var fragment = fragmentIndex >= 0 ? raw.Substring(fragmentIndex) : "";
            var beforeFragment = fragmentIndex >= 0 ? raw.Substring(0, fragmentIndex) : raw;
            var queryIndex = beforeFragment.IndexOf('?', authorityEnd);
            var query = queryIndex >= 0 ? beforeFragment.Substring(queryIndex + 1) : "";
            var beforeQuery = queryIndex >= 0 ? beforeFragment.Substring(0, queryIndex) : beforeFragment;
            parts = new RawUrlParts
            {
                Origin = normalizedOrigin,
                BasePart = beforeQuery,
                Query = query,
                FragmentPart = fragment
            };
            return true;
        }
    }
}
