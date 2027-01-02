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
            {
                Diagnostics.Logger.Warn($"[Translation] Azure 翻译配置无效 provider={providerName} providerId={providerId} reason=base_url_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "BaseUrl is required.", providerId, providerName);
            }
            var key = config.ResolveApiKey();
            if (string.IsNullOrWhiteSpace(key))
            {
                Diagnostics.Logger.Warn($"[Translation] Azure 翻译配置无效 provider={providerName} providerId={providerId} reason=api_key_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "API key is required.", providerId, providerName);
            }

            var target = TranslationLanguageMap.ToAzure(request.TargetLanguage);
            if (string.IsNullOrWhiteSpace(target))
            {
                Diagnostics.Logger.Warn($"[Translation] Azure 翻译配置无效 provider={providerName} providerId={providerId} reason=target_language_unsupported target={request.TargetLanguage}");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Target language is not supported.", providerId, providerName);
            }

            var source = request.SourceLanguage == "auto" ? "" : TranslationLanguageMap.ToAzure(request.SourceLanguage);
            var baseUrl = config.BaseUrl.Trim().TrimEnd('/');
            var url = $"{baseUrl}/translate?api-version=3.0&to={Uri.EscapeDataString(target)}";
            if (!string.IsNullOrWhiteSpace(source))
                url += "&from=" + Uri.EscapeDataString(source);

            var payload = new[] { new { Text = request.Text ?? "" } };
            Diagnostics.Logger.Debug($"[Translation] Azure 翻译请求开始 provider={providerName} providerId={providerId} url={url} source={source} target={target} chars={(request.Text ?? "").Length}");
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
                    Diagnostics.Logger.Warn($"[Translation] Azure 翻译失败 provider={providerName} providerId={providerId} status={(int)response.StatusCode} kind={failed.ErrorKind} elapsed={sw.ElapsedMilliseconds}ms url={url}");
                    return failed;
                }

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                {
                    Diagnostics.Logger.Debug($"[Translation] Azure 翻译响应解析失败 provider={providerName} providerId={providerId} reason=unexpected_shape");
                    return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);
                }
                var first = doc.RootElement[0];
                var text = "";
                if (first.TryGetProperty("translations", out var translations) &&
                    translations.ValueKind == JsonValueKind.Array && translations.GetArrayLength() > 0 &&
                    translations[0].TryGetProperty("text", out var textElement))
                {
                    text = textElement.GetString() ?? "";
                }
                if (string.IsNullOrWhiteSpace(text))
                {
                    Diagnostics.Logger.Debug($"[Translation] Azure 翻译响应为空 provider={providerName} providerId={providerId}");
                    return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);
                }

                var detected = "";
                if (first.TryGetProperty("detectedLanguage", out var dl) &&
                    dl.TryGetProperty("language", out var langElement))
                    detected = langElement.GetString() ?? "";

                Diagnostics.Logger.Debug($"[Translation] Azure 翻译成功 provider={providerName} providerId={providerId} chars={text.Length} detected={detected} elapsed={sw.ElapsedMilliseconds}ms");
                return TranslationResult.Ok(text, providerId, providerName, (int)sw.ElapsedMilliseconds, detected);
            }
            catch (Exception ex)
            {
                sw.Stop();
                var failed = TranslationHttpHelper.ClassifyException(ex, cancellationToken, providerId, providerName);
                failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                Diagnostics.Logger.Warn($"[Translation] Azure 翻译异常 provider={providerName} providerId={providerId} kind={failed.ErrorKind} elapsed={sw.ElapsedMilliseconds}ms error={ex.GetType().Name}: {ex.Message}");
                return failed;
            }
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }
}
