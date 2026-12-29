using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>OpenAI /chat/completions adapter. Covers free, paid, custom and local endpoints.</summary>
    public sealed class OpenAiCompatibleTranslationService : ITranslationService
    {
        private readonly HttpClient _http;

        public OpenAiCompatibleTranslationService(HttpClient? http = null)
        {
            _http = http ?? TranslationHttpHelper.CreateClient();
        }

        public async Task<TranslationResult> TranslateAsync(
            TranslationRequest request,
            TranslationProviderConfig config,
            CancellationToken cancellationToken)
        {
            var providerId = config.Id;
            var providerName = config.Name;
            if (string.IsNullOrWhiteSpace(config.BaseUrl))
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "BaseUrl is required.", providerId, providerName);
            if (string.IsNullOrWhiteSpace(config.Model))
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Model is required.", providerId, providerName);

            var url = BuildEndpoint(config.BaseUrl, "chat/completions");
            var systemPrompt = TranslationPromptBuilder.BuildSystemPrompt(
                request.TargetLanguage,
                string.IsNullOrWhiteSpace(request.SystemPrompt) ? config.SystemPrompt : request.SystemPrompt);
            var userText = TranslationPromptBuilder.BuildUserPrompt(request.Text, request.SourceLanguage);

            var payload = new
            {
                model = config.Model.Trim(),
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userText }
                },
                temperature = 0.0,
                stream = false
            };

            var sw = Stopwatch.StartNew();
            try
            {
                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url);
                httpRequest.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                var apiKey = ResolveKey(config);
                if (!string.IsNullOrWhiteSpace(apiKey))
                    httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                TranslationHttpHelper.AddExtraHeaders(httpRequest, config);

                using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var body = await TranslationHttpHelper.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                sw.Stop();

                if (!response.IsSuccessStatusCode)
                {
                    var failed = TranslationHttpHelper.ClassifyHttpFailure(
                        (int)response.StatusCode, body, providerId, providerName,
                        TranslationHttpHelper.ParseRetryAfter(response));
                    failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                    return failed;
                }

                var text = ExtractContent(body);
                if (string.IsNullOrWhiteSpace(text))
                    return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);

                return TranslationResult.Ok(text, providerId, providerName, (int)sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                var failed = TranslationHttpHelper.ClassifyException(ex, cancellationToken, providerId, providerName);
                failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                return failed;
            }
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(config.BaseUrl)) return result;

            var url = BuildEndpoint(config.BaseUrl, "models");
            try
            {
                using var httpRequest = new HttpRequestMessage(HttpMethod.Get, url);
                var apiKey = ResolveKey(config);
                if (!string.IsNullOrWhiteSpace(apiKey))
                    httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                TranslationHttpHelper.AddExtraHeaders(httpRequest, config);

                using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return result;
                var body = await TranslationHttpHelper.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    return result;
                foreach (var item in data.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object &&
                        item.TryGetProperty("id", out var idElement) &&
                        idElement.ValueKind == JsonValueKind.String)
                    {
                        var id = idElement.GetString();
                        if (!string.IsNullOrWhiteSpace(id)) result.Add(id!);
                    }
                }
                result.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                // Model discovery is a convenience; callers fall back to manual input.
            }
            return result;
        }

        private static string BuildEndpoint(string baseUrl, string suffix)
        {
            var trimmed = baseUrl.Trim().TrimEnd('/');
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) && suffix == "chat/completions")
                return trimmed;
            return trimmed + "/" + suffix;
        }

        private static string ResolveKey(TranslationProviderConfig config)
        {
            var key = config.ResolveApiKey();
            foreach (var kv in config.ExtraHeaders ?? new Dictionary<string, string>())
            {
                if (string.IsNullOrEmpty(key) && string.Equals(kv.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
                {
                    var v = (kv.Value ?? "").Trim();
                    if (v.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return v.Substring(7);
                }
            }
            return key ?? "";
        }

        public static string ExtractContent(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return "";
            var first = choices[0];
            if (!first.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
                return "";
            if (message.TryGetProperty("content", out var content))
            {
                if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
                if (content.ValueKind == JsonValueKind.Array)
                {
                    // Some compatible endpoints return content parts.
                    var sb = new StringBuilder();
                    foreach (var part in content.EnumerateArray())
                    {
                        if (part.ValueKind == JsonValueKind.Object &&
                            part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                            sb.Append(t.GetString());
                    }
                    return sb.ToString();
                }
            }
            if (message.TryGetProperty("reasoning_content", out var reasoning) && reasoning.ValueKind == JsonValueKind.String)
                return reasoning.GetString() ?? "";
            return "";
        }
    }
}
