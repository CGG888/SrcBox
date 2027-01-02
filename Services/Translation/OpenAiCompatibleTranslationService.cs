using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

        /// <summary>
        /// Normal (non-streaming) mode. Keeps the original request/response contract: one request
        /// with stream=false and one complete JSON response. Legacy callers that set
        /// <see cref="TranslationRequest.OnDelta"/> with streaming enabled are routed through the
        /// SSE path so existing behaviour stays intact.
        /// </summary>
        public Task<TranslationResult> TranslateAsync(
            TranslationRequest request,
            TranslationProviderConfig config,
            CancellationToken cancellationToken)
        {
            if (config.Streaming && request.AllowStreaming && request.OnDelta != null)
            {
                var delta = request.OnDelta;
                return TranslateStreamAsync(request, config, text =>
                {
                    try { delta(text); } catch { }
                    return Task.CompletedTask;
                }, cancellationToken);
            }
            return TranslateCoreAsync(request, config, null, cancellationToken);
        }

        /// <summary>
        /// Streaming SSE mode. Sends stream=true and pushes cumulative translated text chunk by
        /// chunk; the returned <see cref="TranslationResult"/> is identical to the normal mode.
        /// When streaming is disabled or unsupported the call transparently falls back to a
        /// single normal request (the router emits the final text as one chunk).
        /// </summary>
        public Task<TranslationResult> TranslateStreamAsync(
            TranslationRequest request,
            TranslationProviderConfig config,
            Func<string, Task> onChunk,
            CancellationToken cancellationToken)
        {
            if (onChunk == null || !config.Streaming)
                return TranslateCoreAsync(request, config, null, cancellationToken);
            return TranslateCoreAsync(request, config, onChunk, cancellationToken);
        }

        private async Task<TranslationResult> TranslateCoreAsync(
            TranslationRequest request,
            TranslationProviderConfig config,
            Func<string, Task>? onChunk,
            CancellationToken cancellationToken)
        {
            var providerId = config.Id;
            var providerName = config.Name;
            if (string.IsNullOrWhiteSpace(config.Model))
            {
                Diagnostics.Logger.Warn($"[Translation] 翻译配置无效 provider={providerName} providerId={providerId} reason=model_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Model is required.", providerId, providerName);
            }

            var format = AiApiFormatAdapter.Normalize(config.ApiFormat);
            if (string.IsNullOrWhiteSpace(config.ResolveBaseUrlForFormat(format)))
            {
                Diagnostics.Logger.Warn($"[Translation] 翻译配置无效 provider={providerName} providerId={providerId} reason=base_url_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "BaseUrl is required.", providerId, providerName);
            }
            var resolvedBase = ResolveBaseUrl(config, format);
            if (resolvedBase == null)
            {
                Diagnostics.Logger.Warn($"[Translation] 翻译配置无效 provider={providerName} providerId={providerId} reason=account_id_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Account ID is required for this provider.", providerId, providerName);
            }

            var url = AiApiFormatAdapter.BuildEndpoint(resolvedBase, format);
            var systemPrompt = TranslationPromptBuilder.BuildSystemPrompt(
                request.TargetLanguage,
                string.IsNullOrWhiteSpace(request.SystemPrompt) ? config.SystemPrompt : request.SystemPrompt,
                request.SourceLanguage,
                request.Glossary,
                request.Context);
            var userText = TranslationPromptBuilder.BuildUserPrompt(request.Text, request.SourceLanguage);

            var streaming = onChunk != null;
            var canonical = new AiChatRequest
            {
                Model = config.Model.Trim(),
                System = systemPrompt,
                Messages = new List<AiMessage> { new() { Role = "user", Content = userText } },
                Stream = streaming
            };
            var payloadJson = AiApiFormatAdapter.BuildRequestBody(format, canonical);
            Diagnostics.Logger.Debug($"[Translation] 翻译请求开始 provider={providerName} providerId={providerId} model={config.Model} format={format} streaming={streaming} source={request.SourceLanguage} target={request.TargetLanguage} chars={request.Text?.Length ?? 0} url={url}");

            var sw = Stopwatch.StartNew();
            try
            {
                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url);
                httpRequest.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                ApplyAuth(httpRequest, config, format);
                TranslationHttpHelper.AddExtraHeaders(httpRequest, config);

                using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

                if (streaming && response.IsSuccessStatusCode)
                {
                    var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                    if (mediaType.IndexOf("event-stream", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var streamed = await ReadStreamedTranslationAsync(response, onChunk!, format, cancellationToken).ConfigureAwait(false);
                        sw.Stop();
                        var streamedText = CleanTranslationOutput(streamed);
                        if (string.IsNullOrWhiteSpace(streamedText))
                        {
                            Diagnostics.Logger.Warn($"[Translation] 翻译响应为空 provider={providerName} providerId={providerId} stream=true elapsed={sw.ElapsedMilliseconds}ms");
                            return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);
                        }
                        Diagnostics.Logger.Debug($"[Translation] 翻译请求成功 provider={providerName} providerId={providerId} stream=true chars={streamedText.Length} elapsed={sw.ElapsedMilliseconds}ms");
                        return TranslationResult.Ok(streamedText, providerId, providerName, (int)sw.ElapsedMilliseconds);
                    }
                    // Endpoint ignored stream=true and answered with a normal JSON body.
                    var jsonBody = await TranslationHttpHelper.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                    sw.Stop();
                    var plainText = CleanTranslationOutput(AiApiFormatAdapter.ParseResponse(format, jsonBody).Text);
                    if (string.IsNullOrWhiteSpace(plainText))
                    {
                        Diagnostics.Logger.Warn($"[Translation] 翻译响应为空 provider={providerName} providerId={providerId} stream=false elapsed={sw.ElapsedMilliseconds}ms");
                        return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);
                    }
                    await SafeInvokeAsync(onChunk!, plainText).ConfigureAwait(false);
                    Diagnostics.Logger.Debug($"[Translation] 翻译请求成功 provider={providerName} providerId={providerId} stream=true_fallback chars={plainText.Length} elapsed={sw.ElapsedMilliseconds}ms");
                    return TranslationResult.Ok(plainText, providerId, providerName, (int)sw.ElapsedMilliseconds);
                }

                var body = await TranslationHttpHelper.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                sw.Stop();

                if (!response.IsSuccessStatusCode)
                {
                    var failed = TranslationHttpHelper.ClassifyHttpFailure(
                        (int)response.StatusCode, body, providerId, providerName,
                        TranslationHttpHelper.ParseRetryAfter(response));
                    failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                    Diagnostics.Logger.Warn($"[Translation] 翻译请求失败 provider={providerName} providerId={providerId} status={(int)response.StatusCode} kind={failed.ErrorKind} elapsed={sw.ElapsedMilliseconds}ms url={url}");
                    return failed;
                }

                var text = CleanTranslationOutput(AiApiFormatAdapter.ParseResponse(format, body).Text);
                if (string.IsNullOrWhiteSpace(text))
                {
                    Diagnostics.Logger.Warn($"[Translation] 翻译响应为空 provider={providerName} providerId={providerId} status={(int)response.StatusCode} elapsed={sw.ElapsedMilliseconds}ms");
                    return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);
                }

                Diagnostics.Logger.Debug($"[Translation] 翻译请求成功 provider={providerName} providerId={providerId} stream=false chars={text.Length} elapsed={sw.ElapsedMilliseconds}ms");
                return TranslationResult.Ok(text, providerId, providerName, (int)sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                sw.Stop();
                var failed = TranslationHttpHelper.ClassifyException(ex, cancellationToken, providerId, providerName);
                failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                Diagnostics.Logger.Warn($"[Translation] 翻译请求异常 provider={providerName} providerId={providerId} kind={failed.ErrorKind} elapsed={sw.ElapsedMilliseconds}ms error={ex.GetType().Name}: {ex.Message}");
                return failed;
            }
        }

        /// <summary>
        /// Reads SSE chunks from a streaming chat completion and forwards cumulative text. The
        /// response/stream are disposed on every exit path ([DONE], server close, cancellation or
        /// exception) so the HTTP connection is always released.
        /// </summary>
        private static async Task<string> ReadStreamedTranslationAsync(
            HttpResponseMessage response,
            Func<string, Task> onChunk,
            AiApiFormat format,
            CancellationToken cancellationToken)
        {
            var accumulated = new StringBuilder();
            var sawDone = false;
            var deltaChunks = 0;
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null) break;
                if (line.Length == 0) continue;
                if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                var data = line.Substring(5).Trim();
                if (data.Length == 0) continue;
                var chunk = AiApiFormatAdapter.ParseStreamData(format, data);
                if (chunk == null) continue;
                if (!string.IsNullOrEmpty(chunk.ErrorMessage))
                    throw new InvalidOperationException(chunk.ErrorMessage);
                if (!string.IsNullOrEmpty(chunk.DeltaText))
                {
                    accumulated.Append(chunk.DeltaText);
                    deltaChunks++;
                    await SafeInvokeAsync(onChunk, accumulated.ToString()).ConfigureAwait(false);
                }
                if (chunk.Done)
                {
                    sawDone = true;
                    break;
                }
            }
            if (!sawDone && AiApiFormatAdapter.Normalize(format) != AiApiFormat.OpenAiChat)
            {
                Diagnostics.Logger.Warn($"[Translation] 流式翻译提前结束 chunks={deltaChunks} sawDone={sawDone} chars={accumulated.Length}");
                throw new InvalidOperationException("Translation stream ended before the completion event.");
            }
            Diagnostics.Logger.Debug($"[Translation] 流式翻译响应结束 chunks={deltaChunks} sawDone={sawDone} chars={accumulated.Length}");
            return accumulated.ToString();
        }

        private static async Task SafeInvokeAsync(Func<string, Task> callback, string text)
        {
            try { await callback(text).ConfigureAwait(false); } catch { }
        }

        /// <summary>Extracts delta content from one streaming chat-completion JSON chunk.</summary>
        public static string ExtractStreamDelta(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return "";
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                    return "";
                var first = choices[0];
                if (first.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object
                    && delta.TryGetProperty("content", out var content))
                {
                    if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
                    if (content.ValueKind == JsonValueKind.Array)
                    {
                        var sb = new StringBuilder();
                        foreach (var part in content.EnumerateArray())
                        {
                            if (part.ValueKind == JsonValueKind.String) sb.Append(part.GetString());
                            else if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                                sb.Append(text.GetString());
                        }
                        return sb.ToString();
                    }
                }
                if (first.TryGetProperty("text", out var legacy) && legacy.ValueKind == JsonValueKind.String)
                    return legacy.GetString() ?? "";
            }
            catch { }
            return "";
        }

        /// <summary>
        /// Returns candidate model list URLs. Handles OpenAI-compatible, Gemini native and Cloudflare
        /// Workers AI endpoints because their discovery APIs differ.
        /// </summary>
        public async Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
        {
            var format = AiApiFormatAdapter.Normalize(config.ApiFormat);
            if (string.IsNullOrWhiteSpace(config.ResolveBaseUrlForFormat(format)))
            {
                Diagnostics.Logger.Warn($"[Translation] 模型列表请求配置无效 provider={config.Name} providerId={config.Id} reason=base_url_missing");
                throw new InvalidOperationException("BaseUrl is required.");
            }
            var resolvedBase = ResolveBaseUrl(config, format);
            if (resolvedBase == null)
            {
                Diagnostics.Logger.Warn($"[Translation] 模型列表请求配置无效 provider={config.Name} providerId={config.Id} reason=account_id_missing");
                throw new InvalidOperationException("Account ID is required for this provider.");
            }
            Diagnostics.Logger.Debug($"[Translation] 模型列表请求开始 provider={config.Name} providerId={config.Id} format={format}");

            var errors = new List<string>();
            if (format != AiApiFormat.OpenAiChat)
            {
                try
                {
                    var models = await FetchModelsAsync(
                        AiApiFormatAdapter.BuildModelsEndpoint(resolvedBase, format), config, format, cancellationToken).ConfigureAwait(false);
                    if (models.Count > 0) return models;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                    Diagnostics.Logger.Debug($"[Translation] 模型列表请求失败 provider={config.Name} providerId={config.Id} format={format} error={ex.Message}");
                }
                // Some vendors (e.g. DeepSeek's /anthropic gateway) only expose /models on the
                // OpenAI-compatible base URL; fall back there with Bearer auth.
                var openAiBase = ResolveBaseUrl(config, AiApiFormat.OpenAiChat);
                if (!string.IsNullOrWhiteSpace(openAiBase)
                    && !string.Equals(openAiBase.Trim().TrimEnd('/'), resolvedBase.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var models = await FetchModelsAsync(
                            AiApiFormatAdapter.BuildModelsEndpoint(openAiBase, AiApiFormat.OpenAiChat),
                            config, AiApiFormat.OpenAiChat, cancellationToken).ConfigureAwait(false);
                        if (models.Count > 0) return models;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        errors.Add(ex.Message);
                        Diagnostics.Logger.Debug($"[Translation] 模型列表回退请求失败 provider={config.Name} providerId={config.Id} format=openai error={ex.Message}");
                    }
                }
                if (errors.Count > 0) throw new InvalidOperationException(errors[0]);
                return Array.Empty<string>();
            }

            // Cloudflare Workers AI exposes model search outside its OpenAI-compatible /ai/v1 path.
            if (resolvedBase.IndexOf("api.cloudflare.com", StringComparison.OrdinalIgnoreCase) >= 0 &&
                resolvedBase.IndexOf("/ai/v1", StringComparison.OrdinalIgnoreCase) is var cfIdx && cfIdx > 0)
            {
                var searchUrl = resolvedBase.Substring(0, cfIdx) + "/ai/models/search?per_page=200";
                try
                {
                    var models = await FetchModelsAsync(searchUrl, config, format, cancellationToken).ConfigureAwait(false);
                    if (models.Count > 0) return models;
                }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                    Diagnostics.Logger.Debug($"[Translation] 模型列表 Cloudflare 请求失败 provider={config.Name} providerId={config.Id} error={ex.Message}");
                }
            }

            var candidates = new List<string> { BuildEndpoint(resolvedBase, "models") };
            if (resolvedBase.IndexOf("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // Native Gemini model listing is reliable even when /openai/models is unavailable.
                var version = resolvedBase.IndexOf("/v1beta", StringComparison.OrdinalIgnoreCase) >= 0 ? "v1beta" : "v1";
                var key = ResolveKey(config);
                var native = $"https://generativelanguage.googleapis.com/{version}/models";
                if (!string.IsNullOrWhiteSpace(key)) native += "?key=" + Uri.EscapeDataString(key);
                candidates.Insert(0, native);
            }
            else if (resolvedBase.IndexOf("/v1", StringComparison.OrdinalIgnoreCase) < 0)
            {
                // Custom servers often forget the /v1 suffix; try it as a fallback.
                candidates.Add(BuildEndpoint(resolvedBase + "/v1", "models"));
            }

            foreach (var url in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var models = await FetchModelsAsync(url, config, format, cancellationToken).ConfigureAwait(false);
                    if (models.Count > 0) return models;
                }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                    Diagnostics.Logger.Debug($"[Translation] 模型列表候选地址失败 provider={config.Name} providerId={config.Id} error={ex.Message}");
                }
            }

            if (errors.Count > 0)
            {
                Diagnostics.Logger.Warn($"[Translation] 模型列表请求全部失败 provider={config.Name} providerId={config.Id} attempts={errors.Count} error={errors[^1]}");
                throw new InvalidOperationException(errors[^1]);
            }
            return Array.Empty<string>();
        }

        private async Task<IReadOnlyList<string>> FetchModelsAsync(
            string url,
            TranslationProviderConfig config,
            AiApiFormat format,
            CancellationToken cancellationToken)
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Get, url);
            // Do not send OpenAI auth headers to native Gemini URLs that already carry ?key=.
            if (!url.Contains("?key=", StringComparison.OrdinalIgnoreCase))
                ApplyAuth(httpRequest, config, format);
            TranslationHttpHelper.AddExtraHeaders(httpRequest, config);

            using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var body = await TranslationHttpHelper.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var failure = TranslationHttpHelper.ClassifyHttpFailure(
                    (int)response.StatusCode, body, config.Id, config.Name,
                    TranslationHttpHelper.ParseRetryAfter(response));
                Diagnostics.Logger.Debug($"[Translation] 模型列表响应失败 provider={config.Name} providerId={config.Id} status={(int)response.StatusCode} kind={failure.ErrorKind}");
                throw new InvalidOperationException(failure.ErrorMessage);
            }

            var models = ParseModelList(body);
            models.Sort(StringComparer.OrdinalIgnoreCase);
            Diagnostics.Logger.Debug($"[Translation] 模型列表响应成功 provider={config.Name} providerId={config.Id} count={models.Count}");
            return models;
        }

        /// <summary>Parses OpenAI, Gemini and Cloudflare model list payloads.</summary>
        public static List<string> ParseModelList(string body)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(body)) return result;
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    CollectModelArray(root, result);
                    return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }
                if (root.ValueKind != JsonValueKind.Object) return result;

                if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                    CollectModelArray(data, result);
                if (root.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
                    CollectModelArray(models, result);
                if (result.Count == 0 && root.TryGetProperty("result", out var cf) && cf.ValueKind == JsonValueKind.Array)
                    CollectModelArray(cf, result);
            }
            catch (JsonException)
            {
                // Caller surfaces an empty list/error.
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void CollectModelArray(JsonElement array, List<string> output)
        {
            foreach (var item in array.EnumerateArray())
            {
                string? id = null;
                if (item.ValueKind == JsonValueKind.String)
                {
                    id = item.GetString();
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                        id = idEl.GetString();
                    else if (item.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                        id = nameEl.GetString();
                    else if (item.TryGetProperty("model", out var modelEl) && modelEl.ValueKind == JsonValueKind.String)
                        id = modelEl.GetString();
                }
                if (string.IsNullOrWhiteSpace(id)) continue;
                id = id!.Trim();
                if (id.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                    id = id.Substring("models/".Length);
                if (id.Length == 0) continue;
                if (item.ValueKind == JsonValueKind.Object && !IsChatCandidate(item))
                    continue;
                if (!output.Contains(id, StringComparer.OrdinalIgnoreCase))
                    output.Add(id);
            }
        }

        /// <summary>
        /// Skips catalogue entries that explicitly advertise a non-chat modality. Catalogues such as
        /// OpenCode Zen mix image/video/decision models and Anthropic-only APIs into one list, which
        /// must not be offered for the OpenAI /chat/completions translation adapter.
        /// </summary>
        private static bool IsChatCandidate(JsonElement item)
        {
            if (item.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
            {
                var type = (typeEl.GetString() ?? "").Trim().ToLowerInvariant();
                if (type is "image" or "video" or "audio" or "speech" or "tts" or "transcription"
                    or "embedding" or "embeddings" or "rerank" or "moderation" or "decision"
                    or "realtime" or "voice")
                    return false;
            }
            if (item.TryGetProperty("api", out var apiEl) && apiEl.ValueKind == JsonValueKind.Object)
            {
                var hasChat = apiEl.TryGetProperty("chat-completions", out _)
                    || apiEl.TryGetProperty("chat_completions", out _);
                if (!hasChat) return false;
            }
            if (item.TryGetProperty("supportedGenerationMethods", out var methods) && methods.ValueKind == JsonValueKind.Array)
            {
                var canGenerate = false;
                foreach (var method in methods.EnumerateArray())
                {
                    if (method.ValueKind == JsonValueKind.String &&
                        string.Equals(method.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                    {
                        canGenerate = true;
                        break;
                    }
                }
                if (!canGenerate) return false;
            }
            return true;
        }

        private static string? ResolveBaseUrl(TranslationProviderConfig config, AiApiFormat format)
        {
            var baseUrl = (config.ResolveBaseUrlForFormat(format) ?? "").Trim();
            if (baseUrl.Length == 0) return null;
            // Legacy OpenCode Zen base URL saved by old configs/presets.
            const string legacyZen = "opencode.ai/zen/v1";
            var zenIndex = baseUrl.IndexOf(legacyZen, StringComparison.OrdinalIgnoreCase);
            if (zenIndex >= 0)
            {
                baseUrl = baseUrl.Substring(0, zenIndex) + "opencode.ai/inference/openai/v1"
                    + baseUrl.Substring(zenIndex + legacyZen.Length);
            }
            if (baseUrl.Contains("{account_id}", StringComparison.OrdinalIgnoreCase))
            {
                var account = (config.AccountId ?? "").Trim();
                if (account.Length == 0) return null;
                baseUrl = baseUrl.Replace("{account_id}", Uri.EscapeDataString(account), StringComparison.OrdinalIgnoreCase);
            }
            return baseUrl;
        }

        private static void ApplyAuth(HttpRequestMessage request, TranslationProviderConfig config, AiApiFormat format = AiApiFormat.OpenAiChat)
        {
            AiApiFormatAdapter.ApplyAuthHeaders(request, format, ResolveKey(config));
        }

        private static string BuildEndpoint(string baseUrl, string suffix)
        {
            var trimmed = baseUrl.Trim().TrimEnd('/');
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed.Substring(0, trimmed.Length - "/chat/completions".Length);
            if (trimmed.EndsWith("/models", StringComparison.OrdinalIgnoreCase) && suffix == "models")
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

        /// <summary>Strips wrapping quotes/code fences and echoed prompt metadata from model output.</summary>
        public static string CleanTranslationOutput(string? raw)
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0) return "";
            // Remove markdown code fences some models wrap translations in.
            if (text.StartsWith("```", StringComparison.Ordinal))
            {
                var firstNewline = text.IndexOf('\n');
                if (firstNewline >= 0) text = text.Substring(firstNewline + 1);
                if (text.EndsWith("```", StringComparison.Ordinal))
                    text = text.Substring(0, text.Length - 3);
                text = text.Trim();
            }
            // Drop a leaked language header line if a model echoed the old prompt format.
            if (text.StartsWith("[source language:", StringComparison.OrdinalIgnoreCase))
            {
                var nl = text.IndexOf('\n');
                if (nl >= 0) text = text.Substring(nl + 1).Trim();
            }
            // Remove labels some chat models prepend to the answer.
            foreach (var label in new[] { "Translation:", "Translated:", "译文：", "译文:", "翻译：", "翻译:" })
            {
                if (text.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                {
                    text = text.Substring(label.Length).Trim();
                    break;
                }
            }
            text = StripMatchingPair(text, '"', '"');
            text = StripMatchingPair(text, '\'', '\'');
            text = StripMatchingPair(text, '“', '”');
            text = StripMatchingPair(text, '「', '」');
            text = StripMatchingPair(text, '『', '』');
            return text.Trim();
        }

        private static string StripMatchingPair(string text, char open, char close)
        {
            if (text.Length >= 2 && text[0] == open && text[text.Length - 1] == close)
                return text.Substring(1, text.Length - 2).Trim();
            return text;
        }

        public static string ExtractContent(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return "";
            var first = choices[0];
            if (first.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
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
            }
            // Legacy completions shape.
            if (first.TryGetProperty("text", out var legacy) && legacy.ValueKind == JsonValueKind.String)
                return legacy.GetString() ?? "";
            return "";
        }
    }
}
