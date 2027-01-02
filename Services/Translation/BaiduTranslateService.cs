using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>
    /// Baidu Translate general text API adapter (https://fanyi-api.baidu.com/api/trans/vip/translate).
    /// POST application/x-www-form-urlencoded with appid + MD5(appid + q + salt + key) signature.
    /// </summary>
    public sealed class BaiduTranslateService : ITranslationService
    {
        public const string DefaultEndpoint = "https://fanyi-api.baidu.com/api/trans/vip/translate";
        private const int MaxChunkBytes = 5000;
        private readonly HttpClient _http;

        public BaiduTranslateService(HttpClient? http = null)
        {
            _http = http ?? TranslationHttpHelper.CreateClient();
        }

        /// <summary>MD5(appid + q + salt + key) as 32-char lowercase hex; q must NOT be URL-encoded first.</summary>
        public static string BuildSign(string appId, string query, string salt, string secretKey)
        {
            var raw = (appId ?? "") + (query ?? "") + (salt ?? "") + (secretKey ?? "");
            var hash = MD5.HashData(Encoding.UTF8.GetBytes(raw));
            var sb = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Maps internal language codes to Baidu language codes (auto, zh, cht, en, jp, kor, fra, spa, ...).</summary>
        public static string ToBaiduLanguage(string? code, bool allowAuto)
        {
            var normalized = (code ?? "").Trim().ToLowerInvariant();
            if (normalized.Length == 0 || normalized == "auto")
                return allowAuto ? "auto" : "";
            return normalized switch
            {
                "zh" or "zh-cn" or "zh-hans" or "zh-hans-cn" => "zh",
                "zh-tw" or "zh-hk" or "zh-hant" => "cht",
                "en" or "en-us" or "en-gb" => "en",
                "ja" or "jp" => "jp",
                "ko" or "kor" => "kor",
                "yue" => "yue",
                "fr" or "fra" => "fra",
                "es" or "spa" => "spa",
                "th" => "th",
                "ar" or "ara" => "ara",
                "ru" => "ru",
                "pt" => "pt",
                "de" => "de",
                "it" => "it",
                "vi" or "vie" => "vie",
                "el" => "el",
                "nl" => "nl",
                "pl" => "pl",
                "bg" or "bul" => "bul",
                "et" or "est" => "est",
                "da" or "dan" => "dan",
                "fi" or "fin" => "fin",
                "cs" => "cs",
                "ro" or "rom" => "rom",
                "sl" or "slo" => "slo",
                "sv" or "swe" => "swe",
                "hu" => "hu",
                _ => normalized
            };
        }

        private static string FromBaiduLanguage(string? code)
        {
            var normalized = (code ?? "").Trim().ToLowerInvariant();
            return normalized switch
            {
                "zh" => "zh-Hans",
                "cht" => "zh-Hant",
                "jp" => "ja",
                "kor" => "ko",
                "fra" => "fr",
                "spa" => "es",
                "vie" => "vi",
                "ara" => "ar",
                _ => normalized
            };
        }

        public async Task<TranslationResult> TranslateAsync(
            TranslationRequest request,
            TranslationProviderConfig config,
            CancellationToken cancellationToken)
        {
            var providerId = config?.Id ?? "";
            var providerName = config?.Name ?? "Baidu Translate";
            if (config == null)
            {
                Diagnostics.Logger.Warn("[Translation] 百度翻译配置无效 providerId= reason=provider_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Provider is missing.", providerId, providerName);
            }
            var appId = (config.AppId ?? "").Trim();
            var secretKey = (config.ResolveApiKey() ?? "").Trim();
            if (appId.Length == 0)
            {
                Diagnostics.Logger.Warn($"[Translation] 百度翻译配置无效 provider={providerName} providerId={providerId} reason=app_id_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Baidu APPID (AppId) is required.", providerId, providerName);
            }
            if (secretKey.Length == 0)
            {
                Diagnostics.Logger.Warn($"[Translation] 百度翻译配置无效 provider={providerName} providerId={providerId} reason=api_key_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Baidu secret key (API Key) is required.", providerId, providerName);
            }

            var from = ToBaiduLanguage(request?.SourceLanguage, allowAuto: true);
            var to = ToBaiduLanguage(request?.TargetLanguage, allowAuto: false);
            if (from.Length == 0) from = "auto";
            if (to.Length == 0)
            {
                Diagnostics.Logger.Warn($"[Translation] 百度翻译配置无效 provider={providerName} providerId={providerId} reason=target_language_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Baidu Translate requires a concrete target language.", providerId, providerName);
            }
            var text = (request?.Text ?? "").Trim();
            if (text.Length == 0)
            {
                Diagnostics.Logger.Debug($"[Translation] 百度翻译跳过原因=空文本 provider={providerName} providerId={providerId}");
                return TranslationResult.Ok("", providerId, providerName, 0);
            }

            var endpoint = ResolveEndpoint(config.BaseUrl);
            var sw = Stopwatch.StartNew();
            try
            {
                var chunks = SplitByByteLimit(text, MaxChunkBytes);
                Diagnostics.Logger.Debug($"[Translation] 百度翻译请求开始 provider={providerName} providerId={providerId} endpoint={endpoint} from={from} to={to} chars={text.Length} chunks={chunks.Count}");
                var translated = new List<string>(chunks.Count);
                var detected = "";
                foreach (var chunk in chunks)
                {
                    var result = await TranslateChunkAsync(chunk, from, to, appId, secretKey, endpoint, config, providerId, providerName, cancellationToken).ConfigureAwait(false);
                    if (!result.Success)
                    {
                        result.LatencyMs = (int)sw.ElapsedMilliseconds;
                        Diagnostics.Logger.Warn($"[Translation] 百度翻译失败 provider={providerName} providerId={providerId} chunk={translated.Count + 1}/{chunks.Count} kind={result.ErrorKind} elapsed={sw.ElapsedMilliseconds}ms error={result.ErrorMessage}");
                        return result;
                    }
                    if (detected.Length == 0) detected = result.DetectedLanguage;
                    translated.Add(result.Text);
                }
                sw.Stop();
                var joined = translated.Count == 1 ? translated[0] : string.Join("\n", translated);
                Diagnostics.Logger.Debug($"[Translation] 百度翻译成功 provider={providerName} providerId={providerId} chunks={chunks.Count} chars={joined.Length} detected={detected} elapsed={sw.ElapsedMilliseconds}ms");
                return TranslationResult.Ok(joined, providerId, providerName, (int)sw.ElapsedMilliseconds, detected);
            }
            catch (Exception ex)
            {
                sw.Stop();
                var failed = TranslationHttpHelper.ClassifyException(ex, cancellationToken, providerId, providerName);
                failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                Diagnostics.Logger.Warn($"[Translation] 百度翻译异常 provider={providerName} providerId={providerId} kind={failed.ErrorKind} elapsed={sw.ElapsedMilliseconds}ms error={ex.GetType().Name}: {ex.Message}");
                return failed;
            }
        }

        /// <summary>Normalizes the configured address to the official translate endpoint path.</summary>
        public static string ResolveEndpoint(string? baseUrl)
        {
            var raw = (baseUrl ?? "").Trim();
            if (raw.Length == 0) return DefaultEndpoint;
            if (raw.IndexOf("/api/trans/vip/translate", StringComparison.OrdinalIgnoreCase) >= 0)
                return raw;
            // Bare hosts or base paths point at the official endpoint path.
            if (Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                && (uri.Host.Equals("fanyi-api.baidu.com", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.Equals("api.fanyi.baidu.com", StringComparison.OrdinalIgnoreCase)))
            {
                var builder = new UriBuilder(uri)
                {
                    Scheme = "https",
                    Host = "fanyi-api.baidu.com",
                    Path = "/api/trans/vip/translate",
                    Query = ""
                };
                return builder.Uri.ToString();
            }
            return raw;
        }

        private async Task<TranslationResult> TranslateChunkAsync(
            string text,
            string from,
            string to,
            string appId,
            string secretKey,
            string endpoint,
            TranslationProviderConfig config,
            string providerId,
            string providerName,
            CancellationToken cancellationToken)
        {
            var salt = Guid.NewGuid().ToString("N").Substring(0, 12);
            var sign = BuildSign(appId, text, salt, secretKey);
            var fields = new[]
            {
                new KeyValuePair<string, string>("q", text),
                new KeyValuePair<string, string>("from", from),
                new KeyValuePair<string, string>("to", to),
                new KeyValuePair<string, string>("appid", appId),
                new KeyValuePair<string, string>("salt", salt),
                new KeyValuePair<string, string>("sign", sign)
            };
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new FormUrlEncodedContent(fields)
            };
            TranslationHttpHelper.AddExtraHeaders(httpRequest, config);
            using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var body = await TranslationHttpHelper.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var failed = TranslationHttpHelper.ClassifyHttpFailure(
                    (int)response.StatusCode, body, providerId, providerName,
                    TranslationHttpHelper.ParseRetryAfter(response));
                Diagnostics.Logger.Debug($"[Translation] 百度翻译 HTTP 失败 provider={providerName} providerId={providerId} status={(int)response.StatusCode} kind={failed.ErrorKind}");
                return failed;
            }

            JsonDocument doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException)
            {
                Diagnostics.Logger.Debug($"[Translation] 百度翻译响应解析失败 provider={providerName} providerId={providerId} reason=invalid_json");
                return TranslationResult.Fail(
                    TranslationErrorKind.InvalidResponse,
                    "Unexpected Baidu Translate response: " + TranslationHttpHelper.Truncate(body, 120),
                    providerId, providerName);
            }
            using (doc)
            {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                Diagnostics.Logger.Debug($"[Translation] 百度翻译响应解析失败 provider={providerName} providerId={providerId} reason=unexpected_shape");
                return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Unexpected Baidu Translate response.", providerId, providerName);
            }

            if (root.TryGetProperty("error_code", out var codeEl))
            {
                var code = codeEl.ValueKind == JsonValueKind.String ? codeEl.GetString() ?? "" : codeEl.GetRawText();
                if (!string.IsNullOrWhiteSpace(code) && code != "0" && code != "52000")
                {
                    var message = root.TryGetProperty("error_msg", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                        ? msgEl.GetString() ?? ""
                        : "Baidu Translate error " + code;
                    var kind = MapErrorKind(code);
                    var failure = TranslationResult.Fail(kind, $"Baidu Translate error {code}: {message}", providerId, providerName);
                    if (kind == TranslationErrorKind.RateLimited || kind == TranslationErrorKind.Quota)
                        failure.RetryAfterSeconds = kind == TranslationErrorKind.Quota ? 3600 : 60;
                    Diagnostics.Logger.Debug($"[Translation] 百度翻译业务错误 provider={providerName} providerId={providerId} code={code} kind={kind} message={message}");
                    return failure;
                }
            }

            var textBuilder = new StringBuilder();
            if (root.TryGetProperty("trans_result", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in results.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (item.TryGetProperty("dst", out var dst) && dst.ValueKind == JsonValueKind.String)
                    {
                        if (textBuilder.Length > 0) textBuilder.Append('\n');
                        textBuilder.Append(dst.GetString());
                    }
                }
            }
            var translated = textBuilder.ToString();
            if (string.IsNullOrWhiteSpace(translated))
            {
                Diagnostics.Logger.Debug($"[Translation] 百度翻译响应为空 provider={providerName} providerId={providerId}");
                return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Empty translation response.", providerId, providerName);
            }
            var detected = root.TryGetProperty("from", out var fromEl) && fromEl.ValueKind == JsonValueKind.String
                ? FromBaiduLanguage(fromEl.GetString())
                : "";
            Diagnostics.Logger.Debug($"[Translation] 百度翻译分块成功 provider={providerName} providerId={providerId} chars={translated.Length} detected={detected}");
            return TranslationResult.Ok(translated, providerId, providerName, 0, detected);
            }
        }

        private static TranslationErrorKind MapErrorKind(string code) => code switch
        {
            "52001" => TranslationErrorKind.Timeout,
            "52002" => TranslationErrorKind.Server,
            "52003" or "54001" or "58000" or "58003" or "90107" => TranslationErrorKind.Auth,
            "54000" or "58002" => TranslationErrorKind.Configuration,
            "54003" or "54005" => TranslationErrorKind.RateLimited,
            "54004" => TranslationErrorKind.Quota,
            "58001" or "20003" => TranslationErrorKind.InvalidResponse,
            _ => TranslationErrorKind.Server
        };

        /// <summary>Splits text into UTF-8 chunks within Baidu's request limit, preferring line/space boundaries.</summary>
        public static List<string> SplitByByteLimit(string text, int maxBytes)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            maxBytes = Math.Max(64, maxBytes);
            var remaining = text;
            while (Encoding.UTF8.GetByteCount(remaining) > maxBytes)
            {
                var cut = 0;
                var bytes = 0;
                for (var i = 0; i < remaining.Length; i++)
                {
                    var size = Encoding.UTF8.GetByteCount(remaining.AsSpan(i, 1));
                    if (bytes + size > maxBytes) break;
                    bytes += size;
                    cut = i + 1;
                }
                if (cut <= 0) cut = 1;
                var boundary = remaining.LastIndexOfAny(new[] { '\n', ' ', '\t', '。', '！', '？', '.', '!', '?' }, cut - 1, cut);
                if (boundary > cut / 2) cut = boundary + 1;
                result.Add(remaining.Substring(0, cut).Trim());
                remaining = remaining.Substring(cut).TrimStart();
            }
            if (remaining.Length > 0) result.Add(remaining);
            return result.Where(p => p.Length > 0).ToList();
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }
}
