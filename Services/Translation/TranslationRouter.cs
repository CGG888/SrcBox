using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>
    /// Tries enabled providers in list order, applies per-provider cooldowns after failures and
    /// caches recent translations. All providers failing returns a failed result; callers decide
    /// whether to fall back to the recognized source text.
    /// </summary>
    public sealed class TranslationRouter
    {
        private sealed class CacheEntry
        {
            public string Key = "";
            public TranslationResult Result = new();
        }

        private readonly Func<TranslationProviderKind, ITranslationService?> _factory;
        private readonly TranslationUsageStore _usage;
        private readonly TranslationRateLimiter _limiter;
        private readonly object _cacheGate = new();
        private readonly Dictionary<string, CacheEntry> _cache = new();
        private readonly Dictionary<string, DateTime> _cooldowns = new();
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _providerSlots = new();
        private const int MaxCacheEntries = 512;
        // Live speech can produce many short sentences faster than a slow provider answers.
        // Bounding per-provider requests keeps the provider from queueing or timing out; the
        // subtitle coordinator already displays results in sequence order.
        private const int MaxConcurrentRequestsPerProvider = 3;

        /// <summary>Process-wide router sharing usage accounting, cooldowns and the LRU cache.</summary>
        public static TranslationRouter Shared { get; } = new TranslationRouter();

        public TranslationUsageStore Usage => _usage;

        public TranslationRouter(
            HttpClient? http = null,
            TranslationUsageStore? usage = null,
            Func<TranslationProviderKind, ITranslationService?>? factory = null)
        {
            _usage = usage ?? new TranslationUsageStore();
            _limiter = new TranslationRateLimiter(_usage);
            if (factory != null)
            {
                _factory = factory;
            }
            else
            {
                var providerFactory = new TranslationProviderFactory(http);
                _factory = kind => providerFactory.Create(kind);
            }
            Diagnostics.Logger.Debug("[Translation] 翻译路由器已初始化");
        }

        public Task<TranslationResult> TranslateAsync(
            RealtimeTranslationConfig config,
            TranslationRequest request,
            CancellationToken cancellationToken = default)
            => TranslateCoreAsync(config, request, null, cancellationToken);

        /// <summary>
        /// Streaming variant of <see cref="TranslateAsync"/>: pushes cumulative translated text
        /// through <paramref name="onChunk"/> while keeping routing, caching, rate limits, cooldowns
        /// and error classification identical.
        /// </summary>
        public Task<TranslationResult> TranslateStreamAsync(
            RealtimeTranslationConfig config,
            TranslationRequest request,
            Func<string, Task> onChunk,
            CancellationToken cancellationToken = default)
            => TranslateCoreAsync(config, request, onChunk, cancellationToken);

        private async Task<TranslationResult> TranslateCoreAsync(
            RealtimeTranslationConfig config,
            TranslationRequest request,
            Func<string, Task>? onChunk,
            CancellationToken cancellationToken)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Text))
            {
                Diagnostics.Logger.Debug("[Translation] 翻译请求跳过 reason=empty_text");
                return TranslationResult.Ok("", "", "", 0);
            }

            // Normalize a private copy: concurrent sentence requests share one caller config.
            config = (config ?? new RealtimeTranslationConfig()).Clone();
            config.Normalize();
            var enabled = (config.Providers ?? new List<TranslationProviderConfig>())
                .Where(p => p != null && p.Enabled)
                .ToList();
            if (enabled.Count == 0)
            {
                Diagnostics.Logger.Warn($"[Translation] 翻译失败 reason=no_enabled_provider source={request.SourceLanguage} target={request.TargetLanguage} chars={request.Text.Length}");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "No enabled translation provider.");
            }
            Diagnostics.Logger.Debug($"[Translation] 翻译请求开始 providerCount={enabled.Count} providers={string.Join(",", enabled.Select(p => p.Id))} source={request.SourceLanguage} target={request.TargetLanguage} chars={request.Text.Length} streaming={onChunk != null}");

            TranslationResult? lastFailure = null;
            var now = DateTime.UtcNow;
            foreach (var provider in enabled)
            {
                if (!TranslationProviderPresets.IsKindSupported(provider.Kind))
                {
                    Diagnostics.Logger.Warn($"[Translation] 翻译提供方不支持 provider={DisplayName(provider)} providerId={provider.Id} kind={provider.Kind}");
                    lastFailure = TranslationResult.Fail(
                        TranslationErrorKind.Unsupported,
                        "Provider protocol not supported yet: " + provider.Kind,
                        provider.Id, provider.Name);
                    continue;
                }

                // Cache hits must not consume quota or be blocked by a recent provider failure.
                var cacheKey = BuildCacheKey(provider.Id, request);
                if (TryGetCache(cacheKey, out var cached))
                {
                    Diagnostics.Logger.Debug($"[Translation] 翻译命中缓存 provider={DisplayName(provider)} providerId={provider.Id} chars={cached.Text?.Length ?? 0} source={request.SourceLanguage} target={request.TargetLanguage}");
                    if (onChunk != null && !string.IsNullOrWhiteSpace(cached.Text))
                        await SafeChunkAsync(onChunk, cached.Text).ConfigureAwait(false);
                    return cached;
                }

                if (IsCoolingDown(provider.Id, now, out var remaining))
                {
                    Diagnostics.Logger.Warn($"[Translation] 翻译提供方冷却中 provider={DisplayName(provider)} providerId={provider.Id} remaining={(int)Math.Max(1, remaining.TotalSeconds)}s");
                    lastFailure = TranslationResult.Fail(
                        TranslationErrorKind.RateLimited,
                        $"{DisplayName(provider)} is cooling down ({Math.Max(1, (int)remaining.TotalSeconds)}s).",
                        provider.Id, provider.Name);
                    continue;
                }

                if (!_limiter.TryAcquire(provider))
                {
                    Diagnostics.Logger.Warn($"[Translation] 翻译提供方触发本地限流 provider={DisplayName(provider)} providerId={provider.Id} rpm={provider.Rpm} rpd={provider.Rpd}");
                    lastFailure = TranslationResult.Fail(
                        TranslationErrorKind.RateLimited,
                        $"{DisplayName(provider)} reached the local RPM/RPD limit.",
                        provider.Id, provider.Name);
                    continue;
                }

                var slot = GetProviderSlot(provider.Id);
                try
                {
                    await slot.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Diagnostics.Logger.Debug($"[Translation] 翻译请求已取消 provider={DisplayName(provider)} providerId={provider.Id}");
                    return TranslationResult.Fail(TranslationErrorKind.Cancelled, "Cancelled", provider.Id, provider.Name);
                }

                TranslationResult attempt;
                try
                {
                    attempt = await ExecuteAsync(provider, request, config.TimeoutMs, cancellationToken, recordUsage: true, onChunk)
                        .ConfigureAwait(false);
                }
                finally
                {
                    slot.Release();
                }
                if (attempt.Success)
                {
                    ClearCooldown(provider.Id);
                    StoreCache(cacheKey, attempt);
                    Diagnostics.Logger.Debug($"[Translation] 翻译成功 provider={DisplayName(provider)} providerId={provider.Id} elapsed={attempt.LatencyMs}ms chars={attempt.Text?.Length ?? 0} detected={attempt.DetectedLanguage}");
                    return attempt;
                }

                if (attempt.ErrorKind == TranslationErrorKind.Cancelled)
                {
                    Diagnostics.Logger.Debug($"[Translation] 翻译请求已取消 provider={DisplayName(provider)} providerId={provider.Id}");
                    return attempt;
                }

                ApplyCooldown(provider, attempt);
                lastFailure = attempt;
                Diagnostics.Logger.Warn($"[Translation] 翻译提供方失败 provider={DisplayName(provider)} providerId={provider.Id} kind={attempt.ErrorKind} elapsed={attempt.LatencyMs}ms retryAfter={attempt.RetryAfterSeconds}s error={attempt.ErrorMessage}");
                Diagnostics.Logger.Debug($"[Translation] 翻译回退下一个提供方 failedProvider={DisplayName(provider)} remainingProviders={enabled.Count}");
            }

            if (lastFailure != null)
                Diagnostics.Logger.Warn($"[Translation] 翻译失败 reason=all_providers_failed providers={enabled.Count} lastKind={lastFailure.ErrorKind} lastProvider={lastFailure.ProviderName} error={lastFailure.ErrorMessage}");
            return lastFailure ?? TranslationResult.Fail(TranslationErrorKind.Configuration, "No usable translation provider.");
        }

        private static async Task SafeChunkAsync(Func<string, Task> onChunk, string text)
        {
            try { await onChunk(text).ConfigureAwait(false); } catch { }
        }

        /// <summary>
        /// Tests a single provider with the values currently typed in the settings form. Does not
        /// touch provider cooldowns or the usage ledger.
        /// </summary>
        public async Task<TranslationResult> TestProviderAsync(
            TranslationProviderConfig provider,
            string text,
            string sourceLanguage,
            string targetLanguage,
            string customSystemPrompt,
            int timeoutMs = 8000,
            CancellationToken cancellationToken = default)
        {
            if (provider == null)
            {
                Diagnostics.Logger.Warn("[Translation] 翻译测试失败 reason=provider_missing");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, "Provider is missing.");
            }
            var validation = TranslationProviderFactory.Validate(provider);
            if (validation != null)
            {
                Diagnostics.Logger.Warn($"[Translation] 翻译测试配置无效 provider={provider.Name} providerId={provider.Id} kind={provider.Kind} reason={validation}");
                return TranslationResult.Fail(TranslationErrorKind.Configuration, validation, provider.Id, provider.Name);
            }

            var request = new TranslationRequest
            {
                Text = string.IsNullOrWhiteSpace(text) ? "Hello" : text,
                SourceLanguage = string.IsNullOrWhiteSpace(sourceLanguage) ? "auto" : sourceLanguage,
                TargetLanguage = string.IsNullOrWhiteSpace(targetLanguage) ? "zh-Hans" : targetLanguage,
                SystemPrompt = customSystemPrompt ?? ""
            };
            Diagnostics.Logger.Debug($"[Translation] 翻译测试开始 provider={provider.Name} providerId={provider.Id} kind={provider.Kind} source={request.SourceLanguage} target={request.TargetLanguage} timeout={timeoutMs}ms");
            var result = await ExecuteAsync(provider, request, timeoutMs, cancellationToken, recordUsage: false).ConfigureAwait(false);
            Diagnostics.Logger.Debug($"[Translation] 翻译测试结果 provider={provider.Name} providerId={provider.Id} ok={result.Success} kind={result.ErrorKind} elapsed={result.LatencyMs}ms");
            return result;
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig provider, CancellationToken cancellationToken = default)
        {
            if (provider == null || !TranslationProviderPresets.IsKindSupported(provider.Kind))
            {
                Diagnostics.Logger.Debug($"[Translation] 模型列表请求跳过 provider={provider?.Name ?? ""} providerId={provider?.Id ?? ""} reason=unsupported_provider");
                return Array.Empty<string>();
            }
            var service = _factory(provider.Kind);
            if (service == null)
            {
                Diagnostics.Logger.Debug($"[Translation] 模型列表请求跳过 provider={provider.Name} providerId={provider.Id} reason=no_adapter kind={provider.Kind}");
                return Array.Empty<string>();
            }
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(12000);
            try
            {
                Diagnostics.Logger.Debug($"[Translation] 模型列表请求开始 provider={provider.Name} providerId={provider.Id} kind={provider.Kind} timeout=12000ms");
                var models = await service.ListModelsAsync(provider, timeoutCts.Token).ConfigureAwait(false);
                Diagnostics.Logger.Debug($"[Translation] 模型列表请求成功 provider={provider.Name} providerId={provider.Id} count={models.Count}");
                return models;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Diagnostics.Logger.Warn($"[Translation] 模型列表请求超时 provider={provider.Name} providerId={provider.Id} timeout=12000ms");
                throw new InvalidOperationException("Timed out while fetching the model list.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                Diagnostics.Logger.Warn($"[Translation] 模型列表请求异常 provider={provider.Name} providerId={provider.Id} error={ex.GetType().Name}: {ex.Message}");
                throw new InvalidOperationException(ex.Message);
            }
        }

        private async Task<TranslationResult> ExecuteAsync(
            TranslationProviderConfig provider,
            TranslationRequest request,
            int configTimeoutMs,
            CancellationToken cancellationToken,
            bool recordUsage,
            Func<string, Task>? onChunk = null)
        {
            var service = _factory(provider.Kind);
            if (service == null)
                return TranslationResult.Fail(TranslationErrorKind.Unsupported, "Provider protocol not supported yet.", provider.Id, provider.Name);

            var timeout = provider.TimeoutMs > 0 ? provider.TimeoutMs : (configTimeoutMs > 0 ? configTimeoutMs : 8000);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(Math.Clamp(timeout, 1000, 30000));
            var sw = Stopwatch.StartNew();
            Diagnostics.Logger.Debug($"[Translation] 翻译提供方请求 provider={DisplayName(provider)} providerId={provider.Id} kind={provider.Kind} model={provider.Model} streaming={onChunk != null} timeout={Math.Clamp(timeout, 1000, 30000)}ms chars={request.Text?.Length ?? 0}");
            try
            {
                if (recordUsage) _limiter.Record(provider.Id);
                TranslationResult result;
                if (onChunk == null)
                {
                    result = await service.TranslateAsync(request, provider, timeoutCts.Token).ConfigureAwait(false);
                }
                else
                {
                    var emitted = false;
                    Func<string, Task> chunk = async text =>
                    {
                        emitted = true;
                        await SafeChunkAsync(onChunk, text).ConfigureAwait(false);
                    };
                    result = await service.TranslateStreamAsync(request, provider, chunk, timeoutCts.Token).ConfigureAwait(false);
                    // Non-streaming adapters (or a provider that ignored stream=true) still produce
                    // one final chunk so callers can use a single incremental path everywhere.
                    if (result.Success && !emitted && !string.IsNullOrWhiteSpace(result.Text))
                        await SafeChunkAsync(onChunk, result.Text).ConfigureAwait(false);
                }
                sw.Stop();
                // The provider adapter only sees the linked timeout token, so a timeout looks like
                // a cancellation. Convert it back unless the caller itself cancelled the session.
                if (result.ErrorKind == TranslationErrorKind.Cancelled
                    && !cancellationToken.IsCancellationRequested
                    && timeoutCts.IsCancellationRequested)
                {
                    Diagnostics.Logger.Debug($"[Translation] 翻译提供方超时 provider={DisplayName(provider)} providerId={provider.Id} timeout={Math.Clamp(timeout, 1000, 30000)}ms elapsed={sw.ElapsedMilliseconds}ms");
                    result = TranslationResult.Fail(TranslationErrorKind.Timeout, "Request timed out.", provider.Id, provider.Name);
                }
                if (result.LatencyMs <= 0) result.LatencyMs = (int)sw.ElapsedMilliseconds;
                if (result.Success && TranslationOutputValidator.IsUntranslated(request, result.Text))
                {
                    Diagnostics.Logger.Warn($"[Translation] 翻译结果未翻译 provider={DisplayName(provider)} providerId={provider.Id} source={request.SourceLanguage} target={request.TargetLanguage} chars={request.Text?.Length ?? 0}");
                    result = TranslationResult.Fail(
                        TranslationErrorKind.Untranslated,
                        "Provider returned the source text unchanged.",
                        provider.Id,
                        provider.Name);
                    result.LatencyMs = (int)sw.ElapsedMilliseconds;
                }
                if (recordUsage)
                {
                    _usage.RecordRequest(provider.Id, request.Text?.Length ?? 0, result.Success);
                    Diagnostics.Logger.Debug($"[Translation] 翻译用量已记录 provider={DisplayName(provider)} providerId={provider.Id} chars={request.Text?.Length ?? 0} success={result.Success}");
                }
                Diagnostics.Logger.Debug($"[Translation] 翻译提供方完成 provider={DisplayName(provider)} providerId={provider.Id} ok={result.Success} kind={result.ErrorKind} elapsed={result.LatencyMs}ms");
                return result;
            }
            catch (Exception ex)
            {
                sw.Stop();
                var failed = TranslationHttpHelper.ClassifyException(ex, cancellationToken, provider.Id, provider.Name);
                failed.LatencyMs = (int)sw.ElapsedMilliseconds;
                if (recordUsage)
                    _usage.RecordRequest(provider.Id, request.Text?.Length ?? 0, false);
                Diagnostics.Logger.Error($"[Translation] 翻译提供方异常 provider={DisplayName(provider)} providerId={provider.Id} kind={failed.ErrorKind} elapsed={failed.LatencyMs}ms error={ex.GetType().Name}: {ex.Message}");
                return failed;
            }
        }

        private SemaphoreSlim GetProviderSlot(string? providerId)
            => _providerSlots.GetOrAdd(providerId ?? "", _ =>
                new SemaphoreSlim(MaxConcurrentRequestsPerProvider, MaxConcurrentRequestsPerProvider));

        private static string BuildCacheKey(string providerId, TranslationRequest request)
            => providerId + "\u001f" + request.SourceLanguage + "\u001f" + request.TargetLanguage + "\u001f" + request.Text.Trim()
                + "\u001f" + (request.Glossary ?? "").Trim() + "\u001f" + (request.Context ?? "").Trim();

        private bool TryGetCache(string key, out TranslationResult result)
        {
            lock (_cacheGate)
            {
                if (_cache.TryGetValue(key, out var entry))
                {
                    result = entry.Result;
                    return true;
                }
            }
            result = null!;
            return false;
        }

        private void StoreCache(string key, TranslationResult result)
        {
            lock (_cacheGate)
            {
                if (string.IsNullOrWhiteSpace(result.Text)) return;
                if (_cache.Count >= MaxCacheEntries)
                {
                    // Simple bounded cache: drop the first entry, insertion order is approximate LRU by key.
                    var oldest = _cache.Keys.FirstOrDefault();
                    if (oldest != null) _cache.Remove(oldest);
                }
                _cache[key] = new CacheEntry { Key = key, Result = result };
                Diagnostics.Logger.Debug($"[Translation] 翻译结果已写入缓存 cacheEntries={_cache.Count} providerId={result.ProviderId} chars={result.Text?.Length ?? 0}");
            }
        }

        private bool IsCoolingDown(string providerId, DateTime now, out TimeSpan remaining)
        {
            lock (_cacheGate)
            {
                if (_cooldowns.TryGetValue(providerId, out var until) && until > now)
                {
                    remaining = until - now;
                    return true;
                }
                remaining = TimeSpan.Zero;
                return false;
            }
        }

        private void ApplyCooldown(TranslationProviderConfig provider, TranslationResult failure)
        {
            // An echoed source text is a per-request quality miss, not a reason to lock out the provider.
            if (failure.ErrorKind == TranslationErrorKind.Untranslated) return;
            var seconds = failure.ErrorKind switch
            {
                TranslationErrorKind.Auth => 600,
                TranslationErrorKind.ModelNotFound => 600,
                TranslationErrorKind.Configuration => 600,
                TranslationErrorKind.Unsupported => 600,
                TranslationErrorKind.Quota => failure.RetryAfterSeconds > 0
                    ? Math.Clamp(failure.RetryAfterSeconds, 5, 3600)
                    : 600,
                TranslationErrorKind.RateLimited => failure.RetryAfterSeconds > 0 ? Math.Clamp(failure.RetryAfterSeconds, 5, 3600) : 60,
                TranslationErrorKind.Timeout => 5,
                TranslationErrorKind.Network => 10,
                TranslationErrorKind.Server => 10,
                _ => 15
            };
            lock (_cacheGate)
            {
                _cooldowns[provider.Id] = DateTime.UtcNow.AddSeconds(seconds);
                Diagnostics.Logger.Debug($"[Translation] 翻译提供方进入冷却 provider={DisplayName(provider)} providerId={provider.Id} cooldown={seconds}s kind={failure.ErrorKind}");
            }
        }

        private void ClearCooldown(string providerId)
        {
            lock (_cacheGate)
            {
                if (_cooldowns.Remove(providerId))
                    Diagnostics.Logger.Debug($"[Translation] 翻译提供方冷却已解除 providerId={providerId}");
            }
        }

        public void ClearCooldowns()
        {
            lock (_cacheGate)
            {
                _cooldowns.Clear();
                _cache.Clear();
                Diagnostics.Logger.Debug("[Translation] 翻译路由冷却与缓存已清空");
            }
        }

        public void ResetProviderState(string providerId)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            lock (_cacheGate) { _cooldowns.Remove(providerId); }
            _limiter.Reset(providerId);
            Diagnostics.Logger.Debug($"[Translation] 翻译提供方状态已重置 providerId={providerId}");
        }

        public void ResetLimits()
        {
            _limiter.Reset();
            Diagnostics.Logger.Debug("[Translation] 翻译限流计数已重置");
        }

        private static string DisplayName(TranslationProviderConfig provider)
            => string.IsNullOrWhiteSpace(provider.Name) ? provider.Id : provider.Name;
    }
}
