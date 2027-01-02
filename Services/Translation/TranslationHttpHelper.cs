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
            if (IsQuotaMessage(message))
            {
                // 429 bodies from free tiers often explain an exhausted quota (e.g. OpenCode Zen
                // FreeUsageLimitError or MyMemory's daily limit) instead of a transient rate limit.
                if (kind is TranslationErrorKind.InvalidResponse or TranslationErrorKind.RateLimited or TranslationErrorKind.Server)
                    kind = TranslationErrorKind.Quota;
            }
            Diagnostics.Logger.Debug($"[Translation] HTTP 失败分类 provider={providerName} providerId={providerId} status={statusCode} kind={kind} retryAfter={retryAfterSeconds}s");

            var detail = string.IsNullOrWhiteSpace(message) ? "" : message;
            var text = kind switch
            {
                TranslationErrorKind.Auth => $"Authentication failed (HTTP {statusCode}). Check the API key."
                    + (detail.Length > 0 ? " " + detail : ""),
                TranslationErrorKind.RateLimited => $"Rate limited (HTTP {statusCode})."
                    + (detail.Length > 0 ? " " + detail : ""),
                TranslationErrorKind.ModelNotFound => $"Model or endpoint not found (HTTP {statusCode})."
                    + (detail.Length > 0 ? " " + detail : ""),
                TranslationErrorKind.Quota => $"Quota or usage limit exceeded (HTTP {statusCode}): {detail}",
                TranslationErrorKind.Timeout => $"Request timed out (HTTP {statusCode})." + (detail.Length > 0 ? " " + detail : ""),
                TranslationErrorKind.Server => $"Provider server error (HTTP {statusCode})." + (detail.Length > 0 ? " " + detail : ""),
                _ => detail.Length > 0 ? $"HTTP {statusCode}: {detail}" : $"HTTP {statusCode}"
            };

            return new TranslationResult
            {
                Success = false,
                ErrorKind = kind,
                ErrorMessage = Truncate(text, 320),
                ProviderId = providerId,
                ProviderName = providerName,
                RetryAfterSeconds = retryAfterSeconds
            };
        }

        public static int ParseRetryAfter(HttpResponseMessage response)
        {
            var retry = response.Headers.RetryAfter;
            if (retry == null) return 0;
            if (retry.Delta.HasValue) return Math.Clamp((int)retry.Delta.Value.TotalSeconds, 1, 3600);
            if (retry.Date.HasValue)
                return Math.Clamp((int)(retry.Date.Value - DateTimeOffset.UtcNow).TotalSeconds, 1, 3600);
            return 0;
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
            Diagnostics.Logger.Debug($"[Translation] 翻译异常分类 provider={providerName} providerId={providerId} exception={ex.GetType().Name} message={ex.Message}");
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
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Translation] 读取翻译响应体失败 error={ex.GetType().Name}: {ex.Message}");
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
                if (root.ValueKind != JsonValueKind.Object) return null;
                if (root.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.String) return err.GetString();
                    if (err.ValueKind == JsonValueKind.Object)
                    {
                        if (err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                            return m.GetString();
                        if (err.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
                            return typeEl.GetString();
                        if (err.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.String)
                            return codeEl.GetString();
                    }
                }
                if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in errors.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object &&
                            item.TryGetProperty("message", out var em) && em.ValueKind == JsonValueKind.String)
                            return em.GetString();
                        if (item.ValueKind == JsonValueKind.String) return item.GetString();
                    }
                }
                if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                    return msg.GetString();
                if (root.TryGetProperty("Message", out var msg2) && msg2.ValueKind == JsonValueKind.String)
                    return msg2.GetString();
                if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                    return detail.GetString();
                if (root.TryGetProperty("responseDetails", out var details) && details.ValueKind == JsonValueKind.String)
                    return details.GetString();
                if (root.TryGetProperty("responseData", out var data) && data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("translatedText", out var translated) && translated.ValueKind == JsonValueKind.String)
                    return translated.GetString();
            }
            catch { }
            return null;
        }

        /// <summary>Detects provider bodies that indicate an exhausted quota rather than a transient 429.</summary>
        public static bool IsQuotaMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            var m = message.ToLowerInvariant();
            return m.Contains("quota")
                || m.Contains("insufficient")
                || m.Contains("freeusagelimiterror")
                || m.Contains("usage limit")
                || m.Contains("limit reached")
                || m.Contains("billing")
                || m.Contains("subscribe")
                || m.Contains("free translations")
                || m.Contains("mymemory warning")
                || m.Contains("余额")
                || m.Contains("额度")
                || m.Contains("配额")
                || m.Contains("已用完");
        }

        private static string ExtractErrorMessage(string body)
            => TryReadJsonError(body) ?? Truncate(body?.Trim(), 240) ?? "";
    }
}
