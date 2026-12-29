using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>MyMemory free translation API. Requires an explicit source language and is limited per query length.</summary>
    public sealed class MyMemoryTranslationService : ITranslationService
    {
        private const int MaxChunkRunes = 450;
        private readonly HttpClient _http;

        public MyMemoryTranslationService(HttpClient? http = null)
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
            var source = TranslationLanguageMap.ToMyMemory(request.SourceLanguage);
            if (string.IsNullOrWhiteSpace(source))
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "MyMemory requires a source language.", providerId, providerName);
            var target = TranslationLanguageMap.ToMyMemory(request.TargetLanguage);
            if (string.IsNullOrWhiteSpace(target))
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Target language is not supported.", providerId, providerName);

            var endpoint = string.IsNullOrWhiteSpace(config.BaseUrl)
                ? "https://api.mymemory.translated.net/get"
                : config.BaseUrl.Trim();
            var chunks = SplitChunks(request.Text ?? "", MaxChunkRunes);
            if (chunks.Count == 0) return TranslationResult.Ok("", providerId, providerName, 0, source);

            var sw = Stopwatch.StartNew();
            var translated = new StringBuilder();
            try
            {
                for (var i = 0; i < chunks.Count; i++)
                {
                    var url = $"{endpoint}?q={Uri.EscapeDataString(chunks[i])}&langpair={Uri.EscapeDataString(source + "|" + target)}";
                    if (!string.IsNullOrWhiteSpace(config.Email))
                        url += "&de=" + Uri.EscapeDataString(config.Email.Trim());

                    using var httpRequest = new HttpRequestMessage(HttpMethod.Get, url);
                    TranslationHttpHelper.AddExtraHeaders(httpRequest, config);
                    using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                    var body = await TranslationHttpHelper.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        sw.Stop();
                        var failed = TranslationHttpHelper.ClassifyHttpFailure(
                            (int)response.StatusCode, body, providerId, providerName,
                            TranslationHttpHelper.ParseRetryAfter(response));
                        failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                        return failed;
                    }

                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    var status = 200;
                    if (root.TryGetProperty("responseStatus", out var statusElement))
                    {
                        if (statusElement.ValueKind == JsonValueKind.Number) status = statusElement.GetInt32();
                        else if (statusElement.ValueKind == JsonValueKind.String && int.TryParse(statusElement.GetString(), out var parsed)) status = parsed;
                    }
                    var quotaFinished = root.TryGetProperty("quotaFinished", out var quotaEl) && quotaEl.ValueKind == JsonValueKind.True;
                    if (quotaFinished)
                    {
                        sw.Stop();
                        return TranslationResult.Fail(TranslationErrorKind.Quota, "MyMemory daily quota exceeded.", providerId, providerName);
                    }
                    if (status != 200)
                    {
                        sw.Stop();
                        var message = TranslationHttpHelper.TryReadJsonError(body) ?? $"MyMemory status {status}";
                        var kind = status == 429 ? TranslationErrorKind.RateLimited
                            : status == 403 && (message.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase)
                                || message.Contains("FREE TRANSLATIONS", StringComparison.OrdinalIgnoreCase)) ? TranslationErrorKind.Quota
                            : status is 401 or 403 ? TranslationErrorKind.Auth
                            : status is 400 or 413 ? TranslationErrorKind.InvalidResponse
                            : TranslationErrorKind.Server;
                        return new TranslationResult
                        {
                            Success = false,
                            ErrorKind = kind,
                            ErrorMessage = TranslationHttpHelper.Truncate(message, 240),
                            ProviderId = providerId,
                            ProviderName = providerName,
                            LatencyMs = (int)sw.ElapsedMilliseconds,
                            RetryAfterSeconds = kind == TranslationErrorKind.RateLimited ? 60 : 0
                        };
                    }

                    if (!root.TryGetProperty("responseData", out var data) ||
                        !data.TryGetProperty("translatedText", out var translatedEl) ||
                        translatedEl.ValueKind != JsonValueKind.String)
                    {
                        sw.Stop();
                        return TranslationResult.Fail(TranslationErrorKind.InvalidResponse, "Unexpected MyMemory response.", providerId, providerName);
                    }

                    var piece = WebUtility.HtmlDecode(translatedEl.GetString() ?? "");
                    if (piece.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) ||
                        piece.Contains("USED ALL AVAILABLE FREE TRANSLATIONS", StringComparison.OrdinalIgnoreCase))
                    {
                        sw.Stop();
                        return TranslationResult.Fail(TranslationErrorKind.Quota, "MyMemory daily quota exceeded.", providerId, providerName);
                    }
                    if (i > 0 && translated.Length > 0 && piece.Length > 0)
                        translated.Append(' ');
                    translated.Append(piece);
                }

                sw.Stop();
                return TranslationResult.Ok(translated.ToString(), providerId, providerName, (int)sw.ElapsedMilliseconds, source);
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

        /// <summary>Splits text into chunks no longer than maxRunes, preferring sentence boundaries.</summary>
        public static List<string> SplitChunks(string text, int maxRunes)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            var current = new StringBuilder();
            var currentCount = 0;
            var enumerator = text.EnumerateRunes();
            var lastBreakIndex = -1;

            while (enumerator.MoveNext())
            {
                var rune = enumerator.Current;
                var ch = rune.ToString();
                current.Append(ch);
                currentCount++;

                if (ch is "。" or "！" or "？" or "!" or "?" or ";" or "；" or "." or "\n")
                    lastBreakIndex = currentCount;

                if (currentCount >= maxRunes)
                {
                    if (lastBreakIndex > maxRunes / 3)
                    {
                        var s = current.ToString();
                        var runeList = new List<string>();
                        foreach (var r in s.EnumerateRunes()) runeList.Add(r.ToString());
                        result.Add(string.Concat(runeList.Take(lastBreakIndex)).Trim());
                        var remain = string.Concat(runeList.Skip(lastBreakIndex)).Trim();
                        current.Clear();
                        current.Append(remain);
                        currentCount = runeList.Count - lastBreakIndex;
                    }
                    else
                    {
                        result.Add(current.ToString().Trim());
                        current.Clear();
                        currentCount = 0;
                    }
                    lastBreakIndex = -1;
                }
            }

            if (currentCount > 0)
            {
                var tail = current.ToString().Trim();
                if (tail.Length > 0) result.Add(tail);
            }
            result.RemoveAll(string.IsNullOrWhiteSpace);
            return result;
        }
    }
}
