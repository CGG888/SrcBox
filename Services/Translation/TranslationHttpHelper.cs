using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Translation
{
    internal static class TranslationHttpHelper
    {
        public static HttpClient CreateClient() => new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        public static TranslationResult ClassifyHttpFailure(
            int statusCode,
            string responseBody,
            string providerId,
            string providerName,
            int retryAfterSeconds)
        {
            var message = ExtractErrorMessage(responseBody);
            var kind = statusCode switch
            {
                401 or 403 => TranslationErrorKind.Auth,
                404 => TranslationErrorKind.ModelNotFound,
                408 => TranslationErrorKind.Timeout,
                429 => TranslationErrorKind.RateLimited,
                >= 500 => TranslationErrorKind.Server,
                _ => TranslationErrorKind.InvalidResponse
            };
            if (statusCode == 400 && message.Contains("quota", StringComparison.OrdinalIgnoreCase))
                kind = TranslationErrorKind.Quota;
            if (message.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("insufficient", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("余额", StringComparison.OrdinalIgnoreCase))
            {
                if (kind is TranslationErrorKind.InvalidResponse or TranslationErrorKind.RateLimited)
                    kind = TranslationErrorKind.Quota;
            }

            var text = string.IsNullOrWhiteSpace(message) ? $"HTTP {statusCode}" : $"HTTP {statusCode}: {message}";
            if (kind == TranslationErrorKind.Auth)
                text = "Authentication failed (HTTP " + statusCode + "). Check the API key.";
            else if (kind == TranslationErrorKind.RateLimited)
                text = "Rate limited (HTTP 429).";
            else if (kind == TranslationErrorKind.ModelNotFound)
                text = "Model or endpoint not found (HTTP 404).";
            else if (kind == TranslationErrorKind.Quota)
                text = "Quota exceeded: " + message;

            return new TranslationResult
            {
                Success = false,
                ErrorKind = kind,
                ErrorMessage = Truncate(text, 240),
                ProviderId = providerId,
                ProviderName = providerName,
                RetryAfterSeconds = retryAfterSeconds
            };
        }

        public static int ParseRetryAfter(HttpResponseMessage response)
        {
            var retry = response.Headers.RetryAfter;
            if (retry == null) return 60;
            if (retry.Delta.HasValue) return Math.Clamp((int)retry.Delta.Value.TotalSeconds, 1, 3600);
            if (retry.Date.HasValue)
                return Math.Clamp((int)(retry.Date.Value - DateTimeOffset.UtcNow).TotalSeconds, 1, 3600);
            return 60;
        }

        public static string Truncate(string? value, int max)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Length <= max ? value : value.Substring(0, max);
        }

        public static void AddExtraHeaders(HttpRequestMessage request, TranslationProviderConfig config)
        {
            if (config.ExtraHeaders == null) return;
            foreach (var kv in config.ExtraHeaders)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                request.Headers.TryAddWithoutValidation(kv.Key.Trim(), kv.Value ?? "");
            }
        }

        public static TranslationResult ClassifyException(
            Exception ex,
            CancellationToken outerCancellationToken,
            string providerId,
            string providerName)
        {
            if (outerCancellationToken.IsCancellationRequested)
                return TranslationResult.Fail(TranslationErrorKind.Cancelled, "Cancelled", providerId, providerName);
            if (ex is OperationCanceledException || ex is TimeoutException)
                return TranslationResult.Fail(TranslationErrorKind.Timeout, "Request timed out.", providerId, providerName);
            if (ex is HttpRequestException || ex is IOException)
                return TranslationResult.Fail(TranslationErrorKind.Network, "Network error: " + ex.Message, providerId, providerName);
            if (ex is JsonException)
                return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Invalid JSON response.", providerId, providerName);
            return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, ex.Message, providerId, providerName);
        }

        public static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken ct)
        {
            try
            {
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), Encoding.UTF8);
                var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                // Model catalogues (OpenRouter, Gemini, Cloudflare) can be several hundred KB.
                return Truncate(body, 2_000_000);
            }
            catch
            {
                return "";
            }
        }

        public static string? TryReadJsonError(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.String) return err.GetString();
                    if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m))
                        return m.GetString();
                }
                if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                    return msg.GetString();
                if (root.TryGetProperty("Message", out var msg2) && msg2.ValueKind == JsonValueKind.String)
                    return msg2.GetString();
                if (root.TryGetProperty("responseDetails", out var details) && details.ValueKind == JsonValueKind.String)
                    return details.GetString();
            }
            catch { }
            return null;
        }

        private static string ExtractErrorMessage(string body)
            => TryReadJsonError(body) ?? Truncate(body?.Trim(), 240) ?? "";
    }
}
