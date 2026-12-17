using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public interface IGatewayDiscoveryAdapter
    {
        GatewayType Type { get; }
        Task<GatewayProbe> ProbeAsync(Uri canonicalPlaylistUri, string? token, CancellationToken cancellationToken, int timeoutMs);
    }

    internal static class GatewayProbeMapping
    {
        public static GatewayProbe Failed(GatewayType type, Uri canonical, GatewayProbeIssue issue,
            bool reachable = false, bool identityConfirmed = false)
            => new GatewayProbe
            {
                Type = type,
                Host = canonical.Host,
                Port = canonical.Port,
                DisplayName = (type == GatewayType.Rtp2Httpd ? "rtp2httpd" : "OmniIPTV") + " @ " + canonical.Authority,
                PlaylistUri = canonical,
                IsReachable = reachable,
                IsIdentityConfirmed = identityConfirmed,
                Issue = issue,
                AuthState = GatewayAuthState.Unverified
            };

        public static GatewayProbeIssue TransportIssue(GatewayHttpResult result) => result.Outcome switch
        {
            GatewayHttpOutcome.Timeout => GatewayProbeIssue.Timeout,
            GatewayHttpOutcome.Cancelled => GatewayProbeIssue.Cancelled,
            GatewayHttpOutcome.ResponseTooLarge => GatewayProbeIssue.ResponseTooLarge,
            _ => GatewayProbeIssue.Unreachable
        };

        public static bool LooksLikeM3u(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.TrimStart('\uFEFF', '\u200B', ' ', '\t', '\r');
                if (line.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }

    public sealed class Rtp2HttpdDiscoveryAdapter : IGatewayDiscoveryAdapter
    {
        private readonly GatewayHttpClient _http;
        public Rtp2HttpdDiscoveryAdapter(GatewayHttpClient http) => _http = http;
        public GatewayType Type => GatewayType.Rtp2Httpd;

        public async Task<GatewayProbe> ProbeAsync(Uri canonicalPlaylistUri, string? token,
            CancellationToken cancellationToken, int timeoutMs)
        {
            var binding = string.IsNullOrEmpty(token) ? null : new GatewayBinding
            {
                Type = GatewayType.Rtp2Httpd,
                Origin = GatewayUrlPolicy.GetOrigin(canonicalPlaylistUri)
            };
            var issued = GatewayUrlPolicy.IssueUri(binding, token, canonicalPlaylistUri);
            var response = await _http.GetAsync(issued, cancellationToken, timeoutMs).ConfigureAwait(false);
            if (response.Outcome != GatewayHttpOutcome.Response)
            {
                return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri,
                    GatewayProbeMapping.TransportIssue(response));
            }

            if (response.StatusCode is 401 or 403)
            {
                return new GatewayProbe
                {
                    Type = Type,
                    Host = canonicalPlaylistUri.Host,
                    Port = canonicalPlaylistUri.Port,
                    DisplayName = "rtp2httpd @ " + canonicalPlaylistUri.Authority,
                    PlaylistUri = canonicalPlaylistUri,
                    IsReachable = true,
                    AuthState = string.IsNullOrEmpty(token) ? GatewayAuthState.NeedsToken : GatewayAuthState.TokenInvalid,
                    Issue = GatewayProbeIssue.AccessDenied
                };
            }
            if (!response.IsSuccess)
            {
                return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.HttpError, reachable: true);
            }

            try
            {
                var text = await M3UParser.DecodePlaylistAsync(response.Body, GatewayHttpClient.DefaultMaxBytes).ConfigureAwait(false);
                if (!GatewayProbeMapping.LooksLikeM3u(text))
                    return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.NotPlaylist,
                        reachable: true, identityConfirmed: true);
                var parser = new M3UParser();
                var channels = parser.Parse(text, canonicalPlaylistUri);
                if (channels.Count == 0)
                    return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.EmptyPlaylist,
                        reachable: true, identityConfirmed: true);
                Uri? epg = null;
                var epgText = GatewayPlaylistNormalizer.NormalizeEpgUrl(parser.TvgUrl, canonicalPlaylistUri, Type);
                if (GatewayUrlPolicy.TryGetHttpUri(epgText, out var parsedEpg)) epg = parsedEpg;
                return new GatewayProbe
                {
                    Type = Type,
                    Host = canonicalPlaylistUri.Host,
                    Port = canonicalPlaylistUri.Port,
                    DisplayName = "rtp2httpd @ " + canonicalPlaylistUri.Authority,
                    PlaylistUri = canonicalPlaylistUri,
                    EpgUri = epg,
                    IsReachable = true,
                    IsIdentityConfirmed = true,
                    AuthState = string.IsNullOrEmpty(token) ? GatewayAuthState.NoAuthRequired : GatewayAuthState.Authenticated,
                    Issue = GatewayProbeIssue.None,
                    ChannelCount = channels.Count
                };
            }
            catch (InvalidOperationException)
            {
                return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.ResponseTooLarge,
                    reachable: true, identityConfirmed: true);
            }
            catch (Exception)
            {
                return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.InvalidResponse,
                    reachable: true, identityConfirmed: true);
            }
        }
    }

    public sealed class OmniIptvDiscoveryAdapter : IGatewayDiscoveryAdapter
    {
        private readonly GatewayHttpClient _http;
        public OmniIptvDiscoveryAdapter(GatewayHttpClient http) => _http = http;
        public GatewayType Type => GatewayType.OmniIptvEngine;

        public async Task<GatewayProbe> ProbeAsync(Uri canonicalPlaylistUri, string? token,
            CancellationToken cancellationToken, int timeoutMs)
        {
            // Omni is a no-credential adapter: its admin token is never accepted, sent or saved here.
            var origin = GatewayUrlPolicy.GetOrigin(canonicalPlaylistUri);
            var healthUri = new Uri(origin + "/api/health", UriKind.Absolute);
            var health = await _http.GetAsync(healthUri, cancellationToken, timeoutMs).ConfigureAwait(false);
            if (health.Outcome != GatewayHttpOutcome.Response)
            {
                return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri,
                    GatewayProbeMapping.TransportIssue(health));
            }
            if (!health.IsSuccess)
            {
                return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.NotGateway, reachable: true);
            }

            string? version = null;
            string? healthStatus = null;
            try
            {
                var text = await M3UParser.DecodePlaylistAsync(health.Body, GatewayHttpClient.DefaultMaxBytes).ConfigureAwait(false);
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (string.Equals(property.Name, "status", StringComparison.OrdinalIgnoreCase))
                        {
                            healthStatus = property.Value.ValueKind == JsonValueKind.String
                                ? property.Value.GetString()
                                : "__invalid__";
                            continue;
                        }
                        if (!string.Equals(property.Name, "version", StringComparison.OrdinalIgnoreCase)) continue;
                        if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            var value = property.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(value)) version = value.Trim();
                        }
                        else if (property.Value.ValueKind == JsonValueKind.Number)
                        {
                            version = property.Value.GetRawText();
                        }
                        break;
                    }
                }
            }
            catch (InvalidOperationException)
            {
                return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.ResponseTooLarge, reachable: true);
            }
            catch (Exception)
            {
                version = null;
            }
            if (string.IsNullOrWhiteSpace(version) ||
                (healthStatus != null &&
                 !string.Equals(healthStatus, "ok", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(healthStatus, "healthy", StringComparison.OrdinalIgnoreCase)))
            {
                return GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.NotGateway, reachable: true);
            }

            var response = await _http.GetAsync(canonicalPlaylistUri, cancellationToken, timeoutMs).ConfigureAwait(false);
            if (response.Outcome != GatewayHttpOutcome.Response)
            {
                return new GatewayProbe
                {
                    Type = Type,
                    Host = canonicalPlaylistUri.Host,
                    Port = canonicalPlaylistUri.Port,
                    DisplayName = "OmniIPTV @ " + canonicalPlaylistUri.Authority,
                    PlaylistUri = canonicalPlaylistUri,
                    IsReachable = true,
                    IsIdentityConfirmed = true,
                    Version = version,
                    Issue = GatewayProbeMapping.TransportIssue(response)
                };
            }
            if (response.StatusCode is 401 or 403)
            {
                return new GatewayProbe
                {
                    Type = Type,
                    Host = canonicalPlaylistUri.Host,
                    Port = canonicalPlaylistUri.Port,
                    DisplayName = "OmniIPTV @ " + canonicalPlaylistUri.Authority,
                    PlaylistUri = canonicalPlaylistUri,
                    IsReachable = true,
                    IsIdentityConfirmed = true,
                    Version = version,
                    Issue = GatewayProbeIssue.AccessDenied
                };
            }
            if (!response.IsSuccess)
            {
                return new GatewayProbe
                {
                    Type = Type,
                    Host = canonicalPlaylistUri.Host,
                    Port = canonicalPlaylistUri.Port,
                    DisplayName = "OmniIPTV @ " + canonicalPlaylistUri.Authority,
                    PlaylistUri = canonicalPlaylistUri,
                    IsReachable = true,
                    IsIdentityConfirmed = true,
                    Version = version,
                    Issue = GatewayProbeIssue.HttpError
                };
            }

            try
            {
                var text = await M3UParser.DecodePlaylistAsync(response.Body, GatewayHttpClient.DefaultMaxBytes).ConfigureAwait(false);
                if (!GatewayProbeMapping.LooksLikeM3u(text))
                {
                    var bad = GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.NotPlaylist,
                        reachable: true, identityConfirmed: true);
                    bad.Version = version;
                    return bad;
                }
                var parser = new M3UParser();
                var channels = parser.Parse(text, canonicalPlaylistUri);
                if (channels.Count == 0)
                {
                    var empty = GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.EmptyPlaylist,
                        reachable: true, identityConfirmed: true);
                    empty.Version = version;
                    return empty;
                }
                Uri? epg = null;
                var epgText = GatewayPlaylistNormalizer.NormalizeEpgUrl(parser.TvgUrl, canonicalPlaylistUri, Type);
                if (GatewayUrlPolicy.TryGetHttpUri(epgText, out var parsedEpg)) epg = parsedEpg;
                return new GatewayProbe
                {
                    Type = Type,
                    Host = canonicalPlaylistUri.Host,
                    Port = canonicalPlaylistUri.Port,
                    DisplayName = "OmniIPTV @ " + canonicalPlaylistUri.Authority,
                    PlaylistUri = canonicalPlaylistUri,
                    EpgUri = epg,
                    IsReachable = true,
                    IsIdentityConfirmed = true,
                    AuthState = GatewayAuthState.NoAuthRequired,
                    Issue = GatewayProbeIssue.None,
                    ChannelCount = channels.Count,
                    Version = version
                };
            }
            catch (InvalidOperationException)
            {
                var tooLarge = GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.ResponseTooLarge,
                    reachable: true, identityConfirmed: true);
                tooLarge.Version = version;
                return tooLarge;
            }
            catch (Exception)
            {
                var invalid = GatewayProbeMapping.Failed(Type, canonicalPlaylistUri, GatewayProbeIssue.InvalidResponse,
                    reachable: true, identityConfirmed: true);
                invalid.Version = version;
                return invalid;
            }
        }
    }
}
