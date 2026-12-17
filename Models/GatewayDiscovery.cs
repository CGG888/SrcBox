using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LibmpvIptvClient.Models
{
    public enum GatewayType
    {
        Rtp2Httpd,
        OmniIptvEngine
    }

    /// <summary>
    /// A source's binding to a gateway. The origin is the exact authority that may receive
    /// the source's token; a token must never be sent to any other origin.
    /// </summary>
    public sealed class GatewayBinding
    {
        public GatewayType Type { get; set; }
        /// <summary>Canonical scheme://host[:port], without path, query, fragment or user info.</summary>
        public string Origin { get; set; } = "";
        /// <summary>Current-user DPAPI ciphertext. Kept only in user_settings.json.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ProtectedToken { get; set; }
        /// <summary>
        /// True when the import supplied a credential. If that credential later disappears or cannot be
        /// decrypted, playback and asset requests must fail closed instead of silently becoming anonymous.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool RequiresCredential { get; set; }

        public override string ToString() => $"{Type} @ {Origin}";
    }

    public enum GatewayAuthState
    {
        Unverified,
        NoAuthRequired,
        NeedsToken,
        TokenInvalid,
        Authenticated
    }

    public enum GatewayProbeIssue
    {
        None,
        Unreachable,
        Timeout,
        Cancelled,
        HttpError,
        AccessDenied,
        InvalidResponse,
        NotPlaylist,
        EmptyPlaylist,
        ResponseTooLarge,
        NotGateway
    }

    /// <summary>A discovery-only result. It never contains a token or an authorized URL.</summary>
    public sealed class GatewayProbe
    {
        public GatewayType Type { get; init; }
        public string Host { get; init; } = "";
        public int Port { get; init; }
        public string DisplayName { get; init; } = "";
        public Uri? PlaylistUri { get; init; }
        public Uri? EpgUri { get; init; }
        public bool IsReachable { get; init; }
        public bool IsIdentityConfirmed { get; init; }
        public GatewayAuthState AuthState { get; init; } = GatewayAuthState.Unverified;
        public GatewayProbeIssue Issue { get; init; } = GatewayProbeIssue.Unreachable;
        public int? ChannelCount { get; init; }
        public string? Version { get; set; }
        public bool IsVerified => Issue == GatewayProbeIssue.None
            && IsIdentityConfirmed
            && (AuthState == GatewayAuthState.NoAuthRequired || AuthState == GatewayAuthState.Authenticated)
            && ChannelCount is > 0;

        public string Origin => PlaylistUri != null ? Services.GatewayUrlPolicy.GetOrigin(PlaylistUri) : "";

        public override string ToString() =>
            $"{Type} {DisplayName} {AuthState} {Issue} channels={ChannelCount}";
    }

    /// <summary>A range exposed by the automatic scan; the UI shows the real range.</summary>
    public sealed class GatewayScanRange
    {
        public string InterfaceName { get; init; } = "";
        public string Network { get; init; } = "";
        public string BaseAddress { get; init; } = "";
        public string LocalAddress { get; init; } = "";
        /// <summary>Default IPv4 gateways reported for this interface, probed before the sweep.</summary>
        public IReadOnlyList<string> GatewayAddresses { get; init; } = Array.Empty<string>();
        public int HostBitMask { get; init; }
        public int Start { get; init; }
        public int End { get; init; }
        public int HostCount => Math.Max(0, End - Start + 1);
    }
}
