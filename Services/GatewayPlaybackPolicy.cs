using System;
using System.Linq;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Result of signing a channel URL. A blocked request carries an empty URL and must never be
    /// loaded, probed or fetched unsigned.
    /// </summary>
    public readonly struct GatewayPlaybackUrl
    {
        public GatewayPlaybackUrl(string? url, bool isBlocked)
        {
            Url = url ?? "";
            IsBlocked = isBlocked;
        }

        public string Url { get; }
        public bool IsBlocked { get; }

        public static GatewayPlaybackUrl Allowed(string? url) => new GatewayPlaybackUrl(url, false);
        public static GatewayPlaybackUrl Blocked() => new GatewayPlaybackUrl("", true);
    }

    /// <summary>
    /// The only place where a gateway credential may be attached to a playback or EPG URL.
    /// rtp2httpd URLs are signed for the exact bound origin; Omni never receives credentials.
    /// Anything protected that cannot be signed for its owner fails closed.
    /// </summary>
    public static class GatewayPlaybackPolicy
    {
        /// <summary>
        /// True for rtp2httpd sources that need a token. A source imported with a credential stays
        /// protected even if the credential later went missing, so it cannot silently become anonymous.
        /// </summary>
        public static bool IsProtectedRtp(M3uSource? source)
            => source?.Gateway != null
               && source.Gateway.Type == GatewayType.Rtp2Httpd
               && (source.Gateway.RequiresCredential || !string.IsNullOrEmpty(source.Gateway.ProtectedToken));

        public static M3uSource? ResolveOwner(Channel? channel)
        {
            if (channel == null || string.IsNullOrWhiteSpace(channel.OwnerSourceId)) return null;
            var sources = AppSettings.Current?.SavedSources;
            if (sources == null) return null;
            var owner = sources.FirstOrDefault(s => s.Gateway != null &&
                string.Equals(s.Id, channel.OwnerSourceId, StringComparison.Ordinal));
            if (owner == null || !GatewayUrlPolicy.TryGetHttpUri(owner.Url, out var uri) ||
                !GatewayUrlPolicy.IsSameOrigin(uri, owner.Gateway!.Origin)) return null;
            return owner;
        }

        /// <summary>True when the channel belongs to a protected rtp2httpd source.</summary>
        public static bool IsProtectedChannel(Channel? channel)
            => IsProtectedRtp(ResolveOwner(channel));

        /// <summary>
        /// True when the URL targets the origin of any saved protected rtp2httpd source. Used for
        /// token-less background requests (probes, preheat, thumbnails, EPG) and as the fail-closed
        /// fallback when no owning channel can be resolved for a URL.
        /// </summary>
        public static bool IsProtectedOriginUrl(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return false;
            var sources = AppSettings.Current?.SavedSources;
            if (sources == null) return false;
            foreach (var source in sources)
            {
                if (!IsProtectedRtp(source)) continue;
                if (GatewayUrlPolicy.IsSameOriginUrl(rawUrl, source.Gateway!.Origin)) return true;
            }
            return false;
        }

        public static GatewayPlaybackUrl ResolveForChannel(Channel? channel, string? rawUrl)
        {
            var raw = rawUrl ?? "";
            if (channel != null && !string.IsNullOrEmpty(channel.OwnerSourceId))
            {
                var owner = ResolveOwner(channel);
                // The channel claims a gateway owner that cannot be resolved: never play it bare.
                if (owner == null)
                {
                    Diagnostics.Logger.Warn($"[Gateway] 播放地址被阻止 reason=owner-unresolved channel='{channel.Name}' ownerSourceId={channel.OwnerSourceId} url={raw}");
                    return GatewayPlaybackUrl.Blocked();
                }
                return Resolve(owner, raw);
            }
            // No owner marker: either an ordinary channel or a URL without channel context.
            // Ordinary sources stay exactly as they were; a URL aimed at a protected gateway
            // origin cannot be played without owner-aware signing.
            if (IsProtectedOriginUrl(raw))
            {
                Diagnostics.Logger.Warn($"[Gateway] 播放地址被阻止 reason=protected-origin-without-owner channel='{channel?.Name}' url={raw}");
                return GatewayPlaybackUrl.Blocked();
            }
            Diagnostics.Logger.Debug($"[Gateway] 播放地址无需签名 channel='{channel?.Name}' url={raw}");
            return GatewayPlaybackUrl.Allowed(raw);
        }

        public static string ApplyForChannel(Channel? channel, string? rawUrl)
            => ResolveForChannel(channel, rawUrl).Url;

        public static GatewayPlaybackUrl Resolve(M3uSource? source, string? rawUrl)
        {
            var raw = rawUrl ?? "";
            if (source?.Gateway == null || source.Gateway.Type != GatewayType.Rtp2Httpd)
            {
                Diagnostics.Logger.Debug($"[Gateway] 播放地址无需签名 source='{source?.Name}' type={source?.Gateway?.Type.ToString() ?? "none"} url={raw}");
                return GatewayPlaybackUrl.Allowed(raw);
            }
            if (!IsProtectedRtp(source))
            {
                Diagnostics.Logger.Debug($"[Gateway] 播放地址无需签名 source='{source.Name}' type=Rtp2Httpd reason=not-protected url={raw}");
                return GatewayPlaybackUrl.Allowed(raw);
            }

            // A protected source is only allowed to talk to its bound origin with its own token.
            if (!GatewayUrlPolicy.IsSameOriginUrl(raw, source.Gateway.Origin))
            {
                Diagnostics.Logger.Warn($"[Gateway] 播放地址被阻止 reason=origin-mismatch source='{source.Name}' origin={source.Gateway.Origin} url={raw}");
                return GatewayPlaybackUrl.Blocked();
            }
            var secret = GatewayCredentialCodec.Unprotect(source.Gateway.ProtectedToken);
            if (secret.State != GatewaySecretState.Valid || string.IsNullOrEmpty(secret.Token))
            {
                Diagnostics.Logger.Warn($"[Gateway] 播放地址被阻止 reason=credential-{secret.State} source='{source.Name}' url={raw}");
                return GatewayPlaybackUrl.Blocked();
            }
            var issued = GatewayUrlPolicy.IssueUrl(source.Gateway, secret.Token, raw);
            if (!GatewayUrlPolicy.IsSameOriginUrl(issued, source.Gateway.Origin))
            {
                Diagnostics.Logger.Warn($"[Gateway] 播放地址被阻止 reason=issued-origin-mismatch source='{source.Name}' url={issued}");
                return GatewayPlaybackUrl.Blocked();
            }
            // Verify that a token parameter really made it into the final URL (IssueUrl may
            // have returned the raw value when it could not parse it).
            var stripped = GatewayUrlPolicy.StripRtpToken(issued, source.Gateway.Origin);
            if (string.Equals(stripped, issued, StringComparison.Ordinal))
            {
                Diagnostics.Logger.Warn($"[Gateway] 播放地址被阻止 reason=token-not-attached source='{source.Name}' url={issued}");
                return GatewayPlaybackUrl.Blocked();
            }
            Diagnostics.Logger.Debug($"[Gateway] 播放地址已签名 source='{source.Name}' url={issued}");
            return GatewayPlaybackUrl.Allowed(issued);
        }

        public static string Apply(M3uSource? source, string? rawUrl)
            => Resolve(source, rawUrl).Url;

        public static Uri? GetRequestUri(M3uSource? source, string? rawUrl, out string safeUrl)
        {
            var resolved = Resolve(source, rawUrl);
            safeUrl = GatewayUrlPolicy.IsSameOriginUrl(rawUrl, source?.Gateway?.Origin)
                ? StripOriginCredential(rawUrl!, source!.Gateway!.Origin)
                : rawUrl ?? "";
            if (resolved.IsBlocked) return null;
            return Uri.TryCreate(resolved.Url, UriKind.Absolute, out var uri) ? uri : null;
        }

        private static string StripOriginCredential(string value, string origin)
            => GatewayUrlPolicy.StripQueryParameters(value, origin, GatewayUrlPolicy.RtpTokenParameter, GatewayUrlPolicy.OmniTokenParameter);

        public static string GetSafeDisplayUrl(M3uSource? source, string? rawUrl)
        {
            if (rawUrl == null) return "";
            var origin = source?.Gateway?.Origin;
            if (source?.Gateway == null || string.IsNullOrWhiteSpace(origin)) return rawUrl;
            return StripOriginCredential(rawUrl, origin);
        }
    }
}
