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
            Diagnostics.Logger.Debug($"[Gateway] 拉取播放列表开始 type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} timeoutMs={timeoutMs} maxBytes={maxBytes} hasBinding={binding != null}");
            string? token = null;
            if (binding != null)
            {
                if (!string.Equals(GatewayUrlPolicy.NormalizeOriginText(binding.Origin), origin, StringComparison.OrdinalIgnoreCase))
                {
                    Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=origin-mismatch type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} bindingOrigin={binding.Origin}");
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.CredentialInvalid };
                }
                var secret = GatewayCredentialCodec.Unprotect(binding.ProtectedToken);
                if (secret.State == GatewaySecretState.Invalid)
                {
                    Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=credential-invalid type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} credentialState={secret.State}");
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.CredentialInvalid };
                }
                if (secret.State == GatewaySecretState.Missing && binding.RequiresCredential)
                {
                    Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=credential-missing type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} credentialState={secret.State}");
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.CredentialMissing };
                }
                if (secret.State == GatewaySecretState.Valid) token = secret.Token;
            }
            Diagnostics.Logger.Debug($"[Gateway] 拉取播放列表请求 type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} hasToken={!string.IsNullOrEmpty(token)}");
            var issued = GatewayUrlPolicy.IssueUri(binding, token, canonicalPlaylistUri);
            var response = await _http.GetAsync(issued, cancellationToken, timeoutMs, maxBytes).ConfigureAwait(false);
            if (response.Outcome != GatewayHttpOutcome.Response)
            {
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=transport type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} outcome={response.Outcome}");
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
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表被拒绝 type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} status={response.StatusCode} hasToken={token != null}");
                return new GatewayPlaylistFetch
                {
                    Failure = token == null
                        ? GatewayPlaylistFailure.CredentialMissing
                        : GatewayPlaylistFailure.CredentialRejected
                };
            }
            if (!response.IsSuccess)
            {
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=http-error type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} status={response.StatusCode}");
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.HttpError };
            }

            try
            {
                var text = await M3UParser.DecodePlaylistAsync(response.Body, maxBytes).ConfigureAwait(false);
                if (!GatewayProbeMapping.LooksLikeM3u(text))
                {
                    Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=invalid-playlist type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} bytes={response.Body.Length}");
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.InvalidPlaylist };
                }
                var parser = new M3UParser();
                var channels = parser.Parse(text, canonicalPlaylistUri);
                if (channels.Count == 0)
                {
                    Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=empty-playlist type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} bytes={response.Body.Length}");
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.EmptyPlaylist };
                }
                GatewayPlaylistNormalizer.SanitizeChannels(channels, canonicalPlaylistUri, GatewayType.Rtp2Httpd);
                var tvg = GatewayPlaylistNormalizer.NormalizeEpgUrl(parser.TvgUrl, canonicalPlaylistUri, GatewayType.Rtp2Httpd);
                Diagnostics.Logger.Debug($"[Gateway] 拉取播放列表成功 type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} channels={channels.Count} epg={(string.IsNullOrEmpty(tvg) ? "none" : tvg)}");
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.None, Channels = channels, SafeTvgUrl = tvg };
            }
            catch (InvalidOperationException)
            {
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=response-too-large type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri}");
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.ResponseTooLarge };
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表异常 type=rtp2httpd url={canonicalPlaylistUri.AbsoluteUri} error={ex.GetType().Name} message={ex.Message}");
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
            Diagnostics.Logger.Debug($"[Gateway] 拉取播放列表开始 type=omni url={canonicalPlaylistUri.AbsoluteUri} timeoutMs={timeoutMs} maxBytes={maxBytes} credential=anonymous");
            var response = await _http.GetAsync(canonicalPlaylistUri, cancellationToken, timeoutMs, maxBytes).ConfigureAwait(false);
            if (response.Outcome != GatewayHttpOutcome.Response)
            {
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=transport type=omni url={canonicalPlaylistUri.AbsoluteUri} outcome={response.Outcome}");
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
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表被拒绝 type=omni url={canonicalPlaylistUri.AbsoluteUri} status={response.StatusCode}");
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.AccessDenied };
            }
            if (!response.IsSuccess)
            {
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=http-error type=omni url={canonicalPlaylistUri.AbsoluteUri} status={response.StatusCode}");
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.HttpError };
            }
            try
            {
                var text = await M3UParser.DecodePlaylistAsync(response.Body, maxBytes).ConfigureAwait(false);
                if (!GatewayProbeMapping.LooksLikeM3u(text))
                {
                    Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=invalid-playlist type=omni url={canonicalPlaylistUri.AbsoluteUri} bytes={response.Body.Length}");
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.InvalidPlaylist };
                }
                var parser = new M3UParser();
                var channels = parser.Parse(text, canonicalPlaylistUri);
                if (channels.Count == 0)
                {
                    Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=empty-playlist type=omni url={canonicalPlaylistUri.AbsoluteUri} bytes={response.Body.Length}");
                    return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.EmptyPlaylist };
                }
                GatewayPlaylistNormalizer.SanitizeChannels(channels, canonicalPlaylistUri, GatewayType.OmniIptvEngine);
                var tvg = GatewayPlaylistNormalizer.NormalizeEpgUrl(parser.TvgUrl, canonicalPlaylistUri, GatewayType.OmniIptvEngine);
                Diagnostics.Logger.Debug($"[Gateway] 拉取播放列表成功 type=omni url={canonicalPlaylistUri.AbsoluteUri} channels={channels.Count} epg={(string.IsNullOrEmpty(tvg) ? "none" : tvg)}");
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.None, Channels = channels, SafeTvgUrl = tvg };
            }
            catch (InvalidOperationException)
            {
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表失败 reason=response-too-large type=omni url={canonicalPlaylistUri.AbsoluteUri}");
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.ResponseTooLarge };
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Gateway] 拉取播放列表异常 type=omni url={canonicalPlaylistUri.AbsoluteUri} error={ex.GetType().Name} message={ex.Message}");
                return new GatewayPlaylistFetch { Failure = GatewayPlaylistFailure.InvalidPlaylist };
            }
        }

        public void Dispose()
        {
            if (_ownsHttp)
            {
                _http.Dispose();
                Diagnostics.Logger.Debug("[Gateway] 播放列表客户端已释放 ownsHttp=true");
            }
        }
    }
}
