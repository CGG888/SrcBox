using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services
{
    public enum GatewayHttpOutcome
    {
        Response,
        Timeout,
        Cancelled,
        Unreachable,
        ResponseTooLarge
    }

    public sealed class GatewayHttpResult
    {
        public GatewayHttpOutcome Outcome { get; init; }
        public int? StatusCode { get; init; }
        public byte[] Body { get; init; } = Array.Empty<byte>();
        public bool IsSuccess => Outcome == GatewayHttpOutcome.Response && StatusCode is >= 200 and < 300;
    }

    /// <summary>
    /// Single-attempt HTTP transport for gateway traffic. No proxy, ambient credentials,
    /// cookies or automatic redirects are enabled; timeout covers headers and bounded body.
    /// Request addresses are logged verbatim; credential fields are never logged on their own.
    /// </summary>
    public sealed class GatewayHttpClient : IDisposable
    {
        public const int DefaultTimeoutMs = 2000;
        public const int DefaultMaxBytes = 8 * 1024 * 1024;
        private readonly HttpClient _client;
        private readonly bool _ownsClient;

        public GatewayHttpClient(HttpMessageHandler? handler = null)
        {
            if (handler == null)
            {
                handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.None,
                    UseCookies = false,
                    UseProxy = false,
                    Credentials = null,
                    PreAuthenticate = false,
                    ConnectTimeout = TimeSpan.FromMilliseconds(DefaultTimeoutMs)
                };
                _ownsClient = true;
            }
            _client = new HttpClient(handler, disposeHandler: _ownsClient)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        public async Task<GatewayHttpResult> GetAsync(
            Uri issuedRequestUri,
            CancellationToken cancellationToken,
            int timeoutMs = DefaultTimeoutMs,
            int maxBytes = DefaultMaxBytes)
        {
            if (issuedRequestUri == null) throw new ArgumentNullException(nameof(issuedRequestUri));
            if (timeoutMs <= 0) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            var logUrl = issuedRequestUri.AbsoluteUri;
            Diagnostics.Logger.Debug($"[Gateway] HTTP 请求开始 url={logUrl} timeoutMs={timeoutMs} maxBytes={maxBytes}");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMs);
            var token = timeoutCts.Token;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, issuedRequestUri);
                using var response = await _client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                var headers = response.Content.Headers;
                if (headers.ContentLength is long declared && declared > maxBytes)
                {
                    Diagnostics.Logger.Debug($"[Gateway] HTTP 响应过大 url={logUrl} status={status} declaredBytes={declared} maxBytes={maxBytes}");
                    return new GatewayHttpResult { Outcome = GatewayHttpOutcome.ResponseTooLarge, StatusCode = status };
                }
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    Diagnostics.Logger.Debug($"[Gateway] HTTP 响应 url={logUrl} status={status} outcome=non-ok");
                    return new GatewayHttpResult { Outcome = GatewayHttpOutcome.Response, StatusCode = status };
                }

                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[16 * 1024];
                while (true)
                {
                    var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), token).ConfigureAwait(false);
                    if (read <= 0) break;
                    if (buffer.Length + read > maxBytes)
                    {
                        Diagnostics.Logger.Debug($"[Gateway] HTTP 响应过大 url={logUrl} status={status} bytesRead={buffer.Length + read} maxBytes={maxBytes}");
                        return new GatewayHttpResult { Outcome = GatewayHttpOutcome.ResponseTooLarge, StatusCode = status };
                    }
                    buffer.Write(chunk, 0, read);
                }
                Diagnostics.Logger.Debug($"[Gateway] HTTP 请求完成 url={logUrl} status={status} bytes={buffer.Length}");
                return new GatewayHttpResult
                {
                    Outcome = GatewayHttpOutcome.Response,
                    StatusCode = status,
                    Body = buffer.ToArray()
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Diagnostics.Logger.Debug($"[Gateway] HTTP 请求已取消 url={logUrl} outcome=cancelled");
                return new GatewayHttpResult { Outcome = GatewayHttpOutcome.Cancelled };
            }
            catch (OperationCanceledException)
            {
                Diagnostics.Logger.Debug($"[Gateway] HTTP 请求超时 url={logUrl} timeoutMs={timeoutMs} outcome=timeout");
                return new GatewayHttpResult { Outcome = GatewayHttpOutcome.Timeout };
            }
            catch (HttpRequestException ex)
            {
                Diagnostics.Logger.Debug($"[Gateway] HTTP 请求异常 url={logUrl} error=HttpRequestException message={ex.Message} outcome=unreachable");
                return new GatewayHttpResult { Outcome = GatewayHttpOutcome.Unreachable };
            }
            catch (IOException ex)
            {
                Diagnostics.Logger.Debug($"[Gateway] HTTP 请求异常 url={logUrl} error=IOException message={ex.Message} outcome=unreachable");
                return new GatewayHttpResult { Outcome = GatewayHttpOutcome.Unreachable };
            }
        }

        public void Dispose()
        {
            if (_ownsClient)
            {
                _client.Dispose();
                Diagnostics.Logger.Debug("[Gateway] HTTP 客户端已释放 ownsClient=true");
            }
        }
    }
}
