using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public enum GatewayPlaylistFailure
    {
        None,
        CredentialMissing,
        CredentialInvalid,
        CredentialRejected,
        AccessDenied,
        Timeout,
        Cancelled,
        Unreachable,
        HttpError,
        InvalidPlaylist,
        EmptyPlaylist,
        ResponseTooLarge
    }

    public sealed class GatewayPlaylistFetch
    {
        public bool Success => Failure == GatewayPlaylistFailure.None;
        public GatewayPlaylistFailure Failure { get; init; }
        public List<Channel> Channels { get; init; } = new List<Channel>();
        public string SafeTvgUrl { get; init; } = "";
    }

    /// <summary>
    /// Fresh, credential-aware rtp2httpd playlist loading. The returned channel graph is fully
    /// sanitized (play sources, catch-up templates and same-origin EPG declarations) and no raw
    /// protected playlist is persisted here. OmniIPTV is deliberately not handled by this client:
    /// it uses the ordinary unauthenticated loader with no token injection.
    /// </summary>
    public sealed class GatewayPlaylistClient : IDisposable
    {
        public const int LoadTimeoutMs = 15000;
        public const int LoadMaxBytes = 8 * 1024 * 1024;
        private readonly GatewayHttpClient _http;
        private readonly bool _ownsHttp;

        public GatewayPlaylistClient(GatewayHttpClient? http = null)
        {
            _http = http ?? new GatewayHttpClient();
            _ownsHttp = http == null;
        }

        public async Task<GatewayPlaylistFetch> FetchAsync(
            GatewayBinding? binding,
            Uri canonicalPlaylistUri,
            CancellationToken cancellationToken,
            int timeoutMs = LoadTimeoutMs,
            int maxBytes = LoadMaxBytes)
        {
            if (canonicalPlaylistUri == null) throw new ArgumentNullException(nameof(canonicalPlaylistUri));
            var origin = GatewayUrlPolicy.GetOrigin(canonicalPlaylistUri);
            if (binding != null && binding.Type != GatewayType.Rtp2Httpd)
                throw new ArgumentException("Only rtp2httpd bindings are handled by GatewayPlaylistClient.", nameof(binding));
            string? token = null;
            if (binding != null)
            {
                if (!string.Equals(GatewayUrlPolicy.NormalizeOriginText(binding.Origin), origin, StringComparison.OrdinalIgnoreCase))
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.CredentialInvalid };
                var secret = GatewayCredentialCodec.Unprotect(binding.ProtectedToken);
                if (secret.State == GatewaySecretState.Invalid)
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.CredentialInvalid };
                if (secret.State == GatewaySecretState.Missing && binding.RequiresCredential)
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.CredentialMissing };
                if (secret.State == GatewaySecretState.Valid) token = secret.Token;
            }
            var issued = GatewayUrlPolicy.IssueUri(binding, token, canonicalPlaylistUri);
            var response = await _http.GetAsync(issued, cancellationToken, timeoutMs, maxBytes).ConfigureAwait(false);
            if (response.Outcome != GatewayHttpOutcome.Response)
            {
                return new GatewayPlaylistFetch
                {
                    Failure = response.Outcome switch
                    {
                        GatewayHttpOutcome.Timeout => GatewayPlaylistFailure.Timeout,
                        GatewayHttpOutcome.Cancelled => GatewayPlaylistFailure.Cancelled,
                        GatewayHttpOutcome.ResponseTooLarge => GatewayPlaylistFailure.ResponseTooLarge,
                        _ => GatewayPlaylistFailure.Unreachable
                    }
                };
            }
            if (response.StatusCode is 401 or 403)
            {
                return new GatewayPlaylistFetch
                {
                    Failure = token == null
                        ? GatewayPlaylistFailure.CredentialMissing
                        : GatewayPlaylistFailure.CredentialRejected
                };
            }
            if (!response.IsSuccess) return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.HttpError };

            try
            {
                var text = await M3UParser.DecodePlaylistAsync(response.Body, maxBytes).ConfigureAwait(false);
                if (!GatewayProbeMapping.LooksLikeM3u(text))
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.InvalidPlaylist };
                var parser = new M3UParser();
                var channels = parser.Parse(text, canonicalPlaylistUri);
                if (channels.Count == 0) return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.EmptyPlaylist };
                GatewayPlaylistNormalizer.SanitizeChannels(channels, canonicalPlaylistUri, GatewayType.Rtp2Httpd);
                var tvg = GatewayPlaylistNormalizer.NormalizeEpgUrl(parser.TvgUrl, canonicalPlaylistUri, GatewayType.Rtp2Httpd);
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.None, Channels = channels, SafeTvgUrl = tvg };
            }
            catch (InvalidOperationException)
            {
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.ResponseTooLarge };
            }
            catch (Exception)
            {
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.InvalidPlaylist };
            }
        }

        /// <summary>
        /// Ordinary no-credential playlist fetch for OmniIPTV. It uses the same M3U parser as
        /// manual sources, but strips any gateway credentials before the data can be cached.
        /// </summary>
        public async Task<GatewayPlaylistFetch> FetchOmniAsync(
            Uri canonicalPlaylistUri,
            CancellationToken cancellationToken,
            int timeoutMs = LoadTimeoutMs,
            int maxBytes = LoadMaxBytes)
        {
            if (canonicalPlaylistUri == null) throw new ArgumentNullException(nameof(canonicalPlaylistUri));
            var response = await _http.GetAsync(canonicalPlaylistUri, cancellationToken, timeoutMs, maxBytes).ConfigureAwait(false);
            if (response.Outcome != GatewayHttpOutcome.Response)
            {
                return new GatewayPlaylistFetch
                {
                    Failure = response.Outcome switch
                    {
                        GatewayHttpOutcome.Timeout => GatewayPlaylistFailure.Timeout,
                        GatewayHttpOutcome.Cancelled => GatewayPlaylistFailure.Cancelled,
                        GatewayHttpOutcome.ResponseTooLarge => GatewayPlaylistFailure.ResponseTooLarge,
                        _ => GatewayPlaylistFailure.Unreachable
                    }
                };
            }
            if (response.StatusCode is 401 or 403)
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.AccessDenied };
            if (!response.IsSuccess) return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.HttpError };
            try
            {
                var text = await M3UParser.DecodePlaylistAsync(response.Body, maxBytes).ConfigureAwait(false);
                if (!GatewayProbeMapping.LooksLikeM3u(text))
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.InvalidPlaylist };
                var parser = new M3UParser();
                var channels = parser.Parse(text, canonicalPlaylistUri);
                if (channels.Count == 0) return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.EmptyPlaylist };
                GatewayPlaylistNormalizer.SanitizeChannels(channels, canonicalPlaylistUri, GatewayType.OmniIptvEngine);
                var tvg = GatewayPlaylistNormalizer.NormalizeEpgUrl(parser.TvgUrl, canonicalPlaylistUri, GatewayType.OmniIptvEngine);
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.None, Channels = channels, SafeTvgUrl = tvg };
            }
            catch (InvalidOperationException)
            {
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.ResponseTooLarge };
            }
            catch (Exception)
            {
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.InvalidPlaylist };
            }
        }

        public void Dispose()
        {
            if (_ownsHttp) _http.Dispose();
        }
    }
}
