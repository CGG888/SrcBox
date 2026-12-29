using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>Azure AI Translator REST API (v3.0), including the free F0 tier.</summary>
    public sealed class AzureTranslatorService : ITranslationService
    {
        private readonly HttpClient _http;

        public AzureTranslatorService(HttpClient? http = null)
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
            var key = config.ResolveApiKey();
            if (string.IsNullOrWhiteSpace(key))
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "API key is required.", providerId, providerName);

            var target = TranslationLanguageMap.ToAzure(request.TargetLanguage);
            if (string.IsNullOrWhiteSpace(target))
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Target language is not supported.", providerId, providerName);

            var source = request.SourceLanguage == "auto" ? "" : TranslationLanguageMap.ToAzure(request.SourceLanguage);
            var baseUrl = config.BaseUrl.Trim().TrimEnd('/');
            var url = $"{baseUrl}/translate?api-version=3.0&to={Uri.EscapeDataString(target)}";
            if (!string.IsNullOrWhiteSpace(source))
                url += "&from=" + Uri.EscapeDataString(source);

            var payload = new[] { new { Text = request.Text ?? "" } };
            var sw = Stopwatch.StartNew();
            try
            {
                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url);
                httpRequest.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                httpRequest.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", key.Trim());
                if (!string.IsNullOrWhiteSpace(config.Region))
                    httpRequest.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Region", config.Region.Trim());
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

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                    return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);
                var first = doc.RootElement[0];
                var text = "";
                if (first.TryGetProperty("translations", out var translations) &&
                    translations.ValueKind == JsonValueKind.Array && translations.GetArrayLength() > 0 &&
                    translations[0].TryGetProperty("text", out var textElement))
                {
                    text = textElement.GetString() ?? "";
                }
                if (string.IsNullOrWhiteSpace(text))
                    return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);

                var detected = "";
                if (first.TryGetProperty("detectedLanguage", out var dl) &&
                    dl.TryGetProperty("language", out var langElement))
                    detected = langElement.GetString() ?? "";

                return TranslationResult.Ok(text, providerId, providerName, (int)sw.ElapsedMilliseconds, detected);
            }
            catch (Exception ex)
            {
                sw.Stop();
                var failed = TranslationHttpHelper.ClassifyException(ex, cancellationToken, providerId, providerName);
                failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                return failed;
            }
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }
}
