using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Translation;

namespace LibmpvIptvClient.Services.RealtimeSubtitle
{
    public sealed class SubtitleDisplay
    {
        public string OriginalText { get; init; } = "";
        public string TranslatedText { get; init; } = "";
        public bool IsFallback { get; init; }
        /// <summary>True for the immediate original-text card shown before translation completes.</summary>
        public bool IsPreview { get; init; }
        public string StatusText { get; init; } = "";
        public string DetectedLanguage { get; init; } = "";
        public string ProviderName { get; init; } = "";
        public long Sequence { get; init; }
        /// <summary>Stable utterance identity shared by partial previews and final cards (0 if unknown).</summary>
        public long SegmentId { get; init; }
        public DateTime AudioStartUtc { get; init; }
        public DateTime AudioEndUtc { get; init; }
        /// <summary>Time spent translating this card (0 for previews, same-language and uncounted paths).</summary>
        public double TranslationLatencyMs { get; init; }
    }

    /// <summary>
    /// Turns recognized speech segments into display-ready subtitle cards: resolves the source
    /// language, applies optional batching, calls the translation router and falls back to the
    /// original text when all providers fail.
    /// </summary>
    public sealed class RealtimeSubtitleCoordinator : IDisposable
    {
        private readonly TranslationRouter _router;
        private readonly object _gate = new();
        private RealtimeTranslationConfig _config = new();
        private CancellationTokenSource? _sessionCts;
        private CancellationTokenSource? _batchCts;
        private readonly List<string> _batchTexts = new();
        private string _batchLanguage = "";
        private DateTime _batchStartUtc;
        private DateTime _batchEndUtc;
        private readonly object _publishGate = new();
        private Task _publishTail = Task.CompletedTask;
        private long _sequence;
        private long _lastFinalSegmentId;
        private readonly object _contextGate = new();
        private readonly List<string> _contextHistory = new();
        private const int MaxContextEntries = 3;
        private readonly Func<DateTime> _utcNow;
        private readonly RealtimeSubtitleLatencyTracker _latency = new();

        public event Action<SubtitleDisplay>? SubtitleReady;
        public event Action<SubtitleDisplay>? SubtitlePreviewReady;
        /// <summary>Fires with in-progress snapshots of the original text while speech continues.</summary>
        public event Action<SubtitleDisplay>? SubtitlePartialReady;

        private sealed class SentenceWork
        {
            public string Text { get; init; } = "";
            public long Sequence { get; init; }
            public long SegmentId { get; init; }
            public DateTime AudioStartUtc { get; init; }
            public DateTime AudioEndUtc { get; init; }
        }

        public RealtimeSubtitleCoordinator(TranslationRouter? router = null, Func<DateTime>? utcNow = null)
        {
            _router = router ?? TranslationRouter.Shared;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _config.Normalize();
            LibmpvIptvClient.Diagnostics.Logger.Debug("[RealtimeSubtitle] 实时字幕协调器已创建");
        }

        public TranslationRouter Router => _router;

        /// <summary>Rolling latency statistics from the end of speech audio to preview/final display.</summary>
        public RealtimeSubtitleLatencySnapshot LatencySnapshot() => _latency.Snapshot();

        public void UpdateConfig(RealtimeTranslationConfig config)
        {
            var copy = (config ?? new RealtimeTranslationConfig()).Clone();
            copy.Normalize();
            lock (_gate) { _config = copy; }
            LibmpvIptvClient.Diagnostics.Logger.Info($"[RealtimeSubtitle] 翻译配置已更新 enabled={copy.Enabled} source={copy.SourceLanguage} target={copy.TargetLanguage} batchWindow={copy.BatchWindowMs}ms fallback={copy.FallbackToOriginal} providers={copy.Providers.Count} enabledProviders={copy.Providers.Count(p => p != null && p.Enabled)}");
        }

        public void StartSession()
        {
            _latency.Reset();
            CancellationTokenSource? old;
            lock (_gate)
            {
                old = _sessionCts;
                _sessionCts = new CancellationTokenSource();
                _batchTexts.Clear();
                _batchLanguage = "";
                _batchStartUtc = default;
                _batchEndUtc = default;
                _batchCts?.Cancel();
                _batchCts = null;
                _lastFinalSegmentId = 0;
            }
            lock (_contextGate) { _contextHistory.Clear(); }
            try { old?.Cancel(); } catch { }
            try { old?.Dispose(); } catch { }
            LibmpvIptvClient.Diagnostics.Logger.Info("[RealtimeSubtitle] 实时字幕会话已开始");
        }

        public void StopSession()
        {
            CancellationTokenSource? old;
            CancellationTokenSource? batch;
            lock (_gate)
            {
                old = _sessionCts;
                _sessionCts = null;
                batch = _batchCts;
                _batchCts = null;
                _batchTexts.Clear();
                _batchLanguage = "";
                _batchStartUtc = default;
                _batchEndUtc = default;
            }
            lock (_contextGate) { _contextHistory.Clear(); }
            try { batch?.Cancel(); } catch { }
            try { old?.Cancel(); } catch { }
            try { old?.Dispose(); } catch { }
            try { batch?.Dispose(); } catch { }
            LibmpvIptvClient.Diagnostics.Logger.Info("[RealtimeSubtitle] 实时字幕会话已结束");
        }

        public void ClearBatch()
        {
            lock (_gate)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 清空字幕批处理队列 count={_batchTexts.Count}");
                _batchTexts.Clear();
                _batchLanguage = "";
                _batchStartUtc = default;
                _batchEndUtc = default;
                try { _batchCts?.Cancel(); } catch { }
                _batchCts = null;
            }
        }

        /// <summary>Entry point for live speech segments; respects the configured batching window.</summary>
        public void Submit(SpeechSegmentResult segment)
        {
            if (segment == null || string.IsNullOrWhiteSpace(segment.Text)) return;
            RealtimeTranslationConfig config;
            CancellationToken sessionToken;
            lock (_gate)
            {
                // No active session means the subtitle switch is off (or the service is
                // stopping): never translate a late segment with CancellationToken.None,
                // otherwise the translation API would keep running while subtitles are off.
                if (_sessionCts == null || _sessionCts.IsCancellationRequested) return;
                config = _config.Clone();
                sessionToken = _sessionCts.Token;
                if (segment.SegmentId > 0) _lastFinalSegmentId = Math.Max(_lastFinalSegmentId, segment.SegmentId);
            }
            if (sessionToken.IsCancellationRequested) return;
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 提交字幕 segmentId={segment.SegmentId} chars={segment.Text.Length} lang={segment.DetectedLanguage} partial={segment.IsPartial}");

            if (config.BatchWindowMs <= 0)
            {
                _ = ProcessAndPublishAsync(
                    segment.Text, segment.DetectedLanguage,
                    segment.AudioStartUtc, segment.AudioEndUtc, config, sessionToken, segment.SegmentId);
                return;
            }

            CancellationTokenSource myBatch;
            lock (_gate)
            {
                _batchTexts.Add(segment.Text.Trim());
                if (string.IsNullOrWhiteSpace(_batchLanguage) && !string.IsNullOrWhiteSpace(segment.DetectedLanguage))
                    _batchLanguage = segment.DetectedLanguage;
                if (segment.AudioStartUtc != default
                    && (_batchStartUtc == default || segment.AudioStartUtc < _batchStartUtc))
                    _batchStartUtc = segment.AudioStartUtc;
                if (segment.AudioEndUtc != default
                    && (_batchEndUtc == default || segment.AudioEndUtc > _batchEndUtc))
                    _batchEndUtc = segment.AudioEndUtc;
                try { _batchCts?.Cancel(); } catch { }
                myBatch = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                _batchCts = myBatch;
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 字幕已加入批处理 queue={_batchTexts.Count} window={config.BatchWindowMs}ms");
            }
            _ = DelayedBatchAsync(config, myBatch);
        }

        /// <summary>
        /// Shows an in-progress snapshot of the original text. Snapshots for an utterance whose
        /// final result already arrived are dropped so they can never overwrite the final card.
        /// </summary>
        public void SubmitPartial(SpeechSegmentResult segment)
        {
            if (segment == null || string.IsNullOrWhiteSpace(segment.Text)) return;
            CancellationToken sessionToken;
            lock (_gate)
            {
                if (_sessionCts == null || _sessionCts.IsCancellationRequested) return;
                sessionToken = _sessionCts.Token;
                if (segment.SegmentId > 0 && _lastFinalSegmentId > 0 && segment.SegmentId <= _lastFinalSegmentId)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 丢弃过期字幕片段 segmentId={segment.SegmentId} lastFinal={_lastFinalSegmentId}");
                    return;
                }
            }
            if (sessionToken.IsCancellationRequested) return;
            var clean = SubtitleTextSegmenter.NormalizeTranscript(segment.Text);
            if (clean.Length == 0) return;
            var display = new SubtitleDisplay
            {
                OriginalText = clean,
                TranslatedText = clean,
                IsPreview = true,
                IsFallback = false,
                StatusText = "",
                DetectedLanguage = segment.DetectedLanguage,
                ProviderName = "",
                Sequence = 0,
                SegmentId = segment.SegmentId,
                AudioStartUtc = segment.AudioStartUtc,
                AudioEndUtc = segment.AudioEndUtc
            };
            try { SubtitlePartialReady?.Invoke(display); }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕片段回调异常 segmentId={segment.SegmentId} error={ex.GetType().Name}: {ex.Message}");
            }
        }

        private async Task DelayedBatchAsync(RealtimeTranslationConfig config, CancellationTokenSource myBatch)
        {
            try
            {
                await Task.Delay(Math.Clamp(config.BatchWindowMs, 50, 3000), myBatch.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            string text;
            string language;
            DateTime audioStartUtc;
            DateTime audioEndUtc;
            lock (_gate)
            {
                if (!ReferenceEquals(_batchCts, myBatch)) return;
                _batchCts = null;
                text = SubtitleTextSegmenter.JoinSegments(_batchTexts);
                language = _batchLanguage;
                audioStartUtc = _batchStartUtc;
                audioEndUtc = _batchEndUtc;
                _batchTexts.Clear();
                _batchLanguage = "";
                _batchStartUtc = default;
                _batchEndUtc = default;
            }
            await ProcessAndPublishAsync(text, language, audioStartUtc, audioEndUtc, config, myBatch.Token, 0).ConfigureAwait(false);
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 批处理字幕已提交 chars={text.Length} lang={language}");
        }

        private async Task ProcessAndPublishAsync(
            string text,
            string detectedLanguage,
            DateTime audioStartUtc,
            DateTime audioEndUtc,
            RealtimeTranslationConfig config,
            CancellationToken ct,
            long segmentId = 0)
        {
            try
            {
                var clean = SubtitleTextSegmenter.NormalizeTranscript(text);
                if (clean.Length == 0) return;
                var activeConfig = (config ?? CurrentConfig()).Clone();
                activeConfig.Normalize();
                var context = CurrentContextSnapshot();
                var sentences = SubtitleTextSegmenter.SplitSentences(clean);
                if (sentences.Count == 0) sentences.Add(clean);
                var work = CreateSentenceWork(sentences, audioStartUtc, audioEndUtc, segmentId);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 字幕处理开始 segmentId={segmentId} chars={clean.Length} sentences={work.Count} lang={detectedLanguage}");

                // Original text appears as soon as ASR finishes; translation cards replace it
                // in place using the same sequence number.
                if (work.Count > 0 && !ct.IsCancellationRequested)
                    EmitPreview(clean, detectedLanguage, work[0].Sequence, audioStartUtc, audioEndUtc, segmentId);

                // Start every sentence together so one slow request no longer delays the rest;
                // PublishBatchAsync emits cards in global submission order across batches.
                var tasks = StartSentenceTranslations(work, detectedLanguage, activeConfig, ct, context);
                await PublishBatchAsync(tasks, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕翻译管线异常 segmentId={segmentId} error={ex.GetType().Name}: {ex.Message}");
                if (ct.IsCancellationRequested) return;
                var fallback = MakeFallback(
                    SubtitleTextSegmenter.NormalizeTranscript(text), detectedLanguage, config ?? CurrentConfig(), "",
                    audioStartUtc: audioStartUtc, audioEndUtc: audioEndUtc, segmentId: segmentId);
                var fallbackTasks = new List<Task<SubtitleDisplay?>> { Task.FromResult<SubtitleDisplay?>(fallback) };
                await PublishBatchAsync(fallbackTasks, ct).ConfigureAwait(false);
            }
        }

        private List<SentenceWork> CreateSentenceWork(
            List<string> sentences,
            DateTime audioStartUtc,
            DateTime audioEndUtc,
            long segmentId = 0)
        {
            var work = new List<SentenceWork>(sentences.Count);
            if (sentences.Count == 0) return work;

            var times = RealtimeSubtitleTiming.AllocateSentenceTimes(sentences, audioStartUtc, audioEndUtc);
            var firstSequence = Interlocked.Add(ref _sequence, sentences.Count) - sentences.Count + 1;
            for (var i = 0; i < sentences.Count; i++)
            {
                work.Add(new SentenceWork
                {
                    Text = sentences[i],
                    Sequence = firstSequence + i,
                    SegmentId = segmentId,
                    AudioStartUtc = times[i].Start,
                    AudioEndUtc = times[i].End
                });
            }
            return work;
        }

        private void EmitTranslationPreview(string original, string partialTranslation, string detectedLanguage, long sequence, long segmentId, DateTime audioStartUtc, DateTime audioEndUtc)
        {
            var text = (partialTranslation ?? "").Trim();
            if (text.Length == 0) return;
            var display = new SubtitleDisplay
            {
                OriginalText = original,
                TranslatedText = text,
                IsPreview = true,
                IsFallback = false,
                StatusText = "",
                DetectedLanguage = detectedLanguage,
                ProviderName = "",
                Sequence = sequence,
                SegmentId = segmentId,
                AudioStartUtc = audioStartUtc,
                AudioEndUtc = audioEndUtc
            };
            try { SubtitlePreviewReady?.Invoke(display); }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[RealtimeSubtitle] 流式翻译预览回调异常 sequence={sequence} error={ex.GetType().Name}: {ex.Message}");
            }
        }

        private void EmitPreview(string text, string detectedLanguage, long sequence, DateTime audioStartUtc, DateTime audioEndUtc, long segmentId = 0)
        {
            if (audioEndUtc != default)
            {
                var latencyMs = (_utcNow().ToUniversalTime() - audioEndUtc.ToUniversalTime()).TotalMilliseconds;
                _latency.RecordPreview(latencyMs);
            }
            var preview = new SubtitleDisplay
            {
                OriginalText = text,
                TranslatedText = text,
                IsPreview = true,
                IsFallback = false,
                StatusText = "",
                DetectedLanguage = detectedLanguage,
                ProviderName = "",
                Sequence = sequence,
                SegmentId = segmentId,
                AudioStartUtc = audioStartUtc,
                AudioEndUtc = audioEndUtc
            };
            try { SubtitlePreviewReady?.Invoke(preview); }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕原文预览回调异常 sequence={sequence} segmentId={segmentId} error={ex.GetType().Name}: {ex.Message}");
            }
        }

        private List<Task<SubtitleDisplay?>> StartSentenceTranslations(
            List<SentenceWork> work,
            string detectedLanguage,
            RealtimeTranslationConfig config,
            CancellationToken cancellationToken,
            string context = "")
        {
            var tasks = new List<Task<SubtitleDisplay?>>(work.Count);
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 开始翻译字幕句 sentences={work.Count} lang={detectedLanguage}");
            foreach (var item in work)
            {
                if (cancellationToken.IsCancellationRequested) break;
                tasks.Add(ProcessSentenceSafelyAsync(item, detectedLanguage, config, cancellationToken, context));
            }
            return tasks;
        }

        /// <summary>
        /// Guarantees every sentence produces a card: an unexpected failure becomes a fallback card
        /// instead of silently dropping that sentence from the sequence.
        /// </summary>
        private async Task<SubtitleDisplay?> ProcessSentenceSafelyAsync(
            SentenceWork work,
            string detectedLanguage,
            RealtimeTranslationConfig config,
            CancellationToken cancellationToken,
            string context = "")
        {
            try
            {
                return await ProcessSentenceAsync(work, detectedLanguage, config, cancellationToken, context).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕句子处理异常 sequence={work.Sequence} error={ex.GetType().Name}: {ex.Message}");
                if (cancellationToken.IsCancellationRequested) return null;
                return MakeFallback(
                    work.Text, detectedLanguage, config, ex.Message, work.Sequence,
                    work.AudioStartUtc, work.AudioEndUtc);
            }
        }

        private static async Task<SubtitleDisplay?> AwaitCardAsync(Task<SubtitleDisplay?> task, CancellationToken cancellationToken)
        {
            try
            {
                return await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕句子翻译等待异常 error={ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Publishes one batch's cards in sentence order after all earlier batches have been
        /// published. Translations for later batches still run concurrently; only the display
        /// order is serialized so a fast later segment cannot overtake a slow earlier one.
        /// </summary>
        private async Task PublishBatchAsync(List<Task<SubtitleDisplay?>> tasks, CancellationToken ct)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task previous;
            lock (_publishGate)
            {
                previous = _publishTail;
                _publishTail = done.Task;
            }
            try
            {
                try
                {
                    // Wait for the earlier batch without a timeout: publishing a later sentence
                    // first would make the display jump and drop the earlier translation.
                    await previous.ConfigureAwait(false);
                }
                catch { }
                foreach (var task in tasks)
                {
                    if (ct.IsCancellationRequested) break;
                    var card = await AwaitCardAsync(task, ct).ConfigureAwait(false);
                    if (card == null || ct.IsCancellationRequested) continue;
                    if (card.AudioEndUtc != default)
                    {
                        var latencyMs = (_utcNow().ToUniversalTime() - card.AudioEndUtc.ToUniversalTime()).TotalMilliseconds;
                        _latency.RecordFinal(latencyMs, card.TranslationLatencyMs);
                    }
                    try { SubtitleReady?.Invoke(card); }
                    catch (Exception ex)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕显示回调异常 sequence={card.Sequence} error={ex.GetType().Name}: {ex.Message}");
                    }
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 字幕已显示 sequence={card.Sequence} segmentId={card.SegmentId} fallback={card.IsFallback} chars={card.TranslatedText.Length} lang={card.DetectedLanguage} provider={card.ProviderName} translationMs={card.TranslationLatencyMs:0}");
                }
            }
            finally
            {
                done.TrySetResult(true);
            }
        }

        /// <summary>Translates one segment (or batch) and returns the last display card; never throws for provider errors.</summary>
        public async Task<SubtitleDisplay?> ProcessSegmentAsync(
            string text,
            string detectedLanguage,
            RealtimeTranslationConfig? configOverride = null,
            CancellationToken cancellationToken = default)
        {
            var cards = await ProcessSegmentCardsAsync(text, detectedLanguage, configOverride, cancellationToken).ConfigureAwait(false);
            return cards.Count == 0 ? null : cards[^1];
        }

        /// <summary>
        /// Splits the recognized segment into sentence cards first so every subtitle line follows
        /// spoken punctuation boundaries instead of arbitrary cut points.
        /// </summary>
        public async Task<List<SubtitleDisplay>> ProcessSegmentCardsAsync(
            string text,
            string detectedLanguage,
            RealtimeTranslationConfig? configOverride = null,
            CancellationToken cancellationToken = default)
        {
            var clean = SubtitleTextSegmenter.NormalizeTranscript(text);
            var cards = new List<SubtitleDisplay>();
            if (clean.Length == 0) return cards;

            var config = (configOverride ?? CurrentConfig()).Clone();
            config.Normalize();
            var sentences = SubtitleTextSegmenter.SplitSentences(clean);
            if (sentences.Count == 0) sentences.Add(clean);
            var work = CreateSentenceWork(sentences, default, default);
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 字幕卡片生成开始 chars={clean.Length} sentences={work.Count} lang={detectedLanguage}");
            var context = CurrentContextSnapshot();

            var tasks = StartSentenceTranslations(work, detectedLanguage, config, cancellationToken, context);
            foreach (var task in tasks)
            {
                var card = await AwaitCardAsync(task, cancellationToken).ConfigureAwait(false);
                if (card != null && !cancellationToken.IsCancellationRequested) cards.Add(card);
            }
            return cards;
        }

        private async Task<SubtitleDisplay?> ProcessSentenceAsync(
            SentenceWork work,
            string detectedLanguage,
            RealtimeTranslationConfig config,
            CancellationToken cancellationToken,
            string context = "")
        {
            var clean = work.Text;
            var source = config.SourceLanguage;
            if (string.IsNullOrWhiteSpace(source) || source == "auto")
                source = ResolveSourceLanguage(detectedLanguage, clean);

            var target = config.TargetLanguage;
            var seq = work.Sequence;
            if (IsSameLanguage(source, target))
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 翻译跳过 reason=same_language source={source} target={target} sequence={seq}");
                return new SubtitleDisplay
                {
                    OriginalText = clean,
                    TranslatedText = clean,
                    IsFallback = false,
                    StatusText = "",
                    DetectedLanguage = source,
                    ProviderName = "",
                    Sequence = seq,
                    SegmentId = work.SegmentId,
                    AudioStartUtc = work.AudioStartUtc,
                    AudioEndUtc = work.AudioEndUtc,
                    TranslationLatencyMs = 0
                };
            }

            var lastEmitTicks = 0L;
            var request = new TranslationRequest
            {
                Text = clean,
                SourceLanguage = source,
                TargetLanguage = target,
                SystemPrompt = config.CustomSystemPrompt,
                Glossary = config.Glossary ?? "",
                Context = context ?? ""
            };
            Func<string, Task> onChunk = partial =>
            {
                if (cancellationToken.IsCancellationRequested) return Task.CompletedTask;
                var text = (partial ?? "").Trim();
                if (text.Length == 0) return Task.CompletedTask;
                // Coalesce token deltas so the UI refreshes smoothly instead of per token.
                var now = Environment.TickCount64;
                var last = Interlocked.Read(ref lastEmitTicks);
                if (now - last < 80) return Task.CompletedTask;
                if (Interlocked.CompareExchange(ref lastEmitTicks, now, last) != last) return Task.CompletedTask;
                EmitTranslationPreview(clean, text, source, seq, work.SegmentId, work.AudioStartUtc, work.AudioEndUtc);
                return Task.CompletedTask;
            };

            var startedUtc = _utcNow();
            TranslationResult result;
            try
            {
                result = await _router.TranslateStreamAsync(config, request, onChunk, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = TranslationResult.Fail(TranslationErrorKind.Network, ex.Message);
            }
            var translationMs = Math.Max(0, (_utcNow() - startedUtc).TotalMilliseconds);

            if (result.Success && !string.IsNullOrWhiteSpace(result.Text))
            {
                AppendContext(clean, result.Text);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[RealtimeSubtitle] 翻译成功 sequence={seq} provider={result.ProviderName} source={source} target={target} chars={result.Text.Length} elapsed={translationMs:0}ms");
                return new SubtitleDisplay
                {
                    OriginalText = clean,
                    TranslatedText = result.Text,
                    IsFallback = false,
                    StatusText = "",
                    DetectedLanguage = string.IsNullOrWhiteSpace(result.DetectedLanguage) ? source : result.DetectedLanguage,
                    ProviderName = result.ProviderName,
                    Sequence = seq,
                    SegmentId = work.SegmentId,
                    AudioStartUtc = work.AudioStartUtc,
                    AudioEndUtc = work.AudioEndUtc,
                    TranslationLatencyMs = translationMs
                };
            }

            LibmpvIptvClient.Diagnostics.Logger.Warn(
                $"[RealtimeSubtitle] 翻译失败 sequence={seq} kind={result.ErrorKind} provider={result.ProviderName} " +
                $"source={source} target={target} elapsed={translationMs:0}ms error={result.ErrorMessage}");
            return MakeFallback(clean, source, config, result.ErrorMessage, seq, work.AudioStartUtc, work.AudioEndUtc, translationMs, work.SegmentId);
        }

        private string CurrentContextSnapshot()
        {
            lock (_contextGate)
            {
                return _contextHistory.Count == 0 ? "" : string.Join("\n", _contextHistory);
            }
        }

        /// <summary>Keeps the last few finalized sentence pairs so translations stay coherent.</summary>
        private void AppendContext(string source, string translation)
        {
            var src = (source ?? "").Trim();
            var dst = (translation ?? "").Trim();
            if (src.Length == 0 || dst.Length == 0) return;
            if (src.Length > 160) src = src.Substring(0, 160);
            if (dst.Length > 160) dst = dst.Substring(0, 160);
            lock (_contextGate)
            {
                _contextHistory.Add(src + " => " + dst);
                while (_contextHistory.Count > MaxContextEntries) _contextHistory.RemoveAt(0);
            }
        }

        private RealtimeTranslationConfig CurrentConfig()
        {
            lock (_gate) { return _config.Clone(); }
        }

        private SubtitleDisplay MakeFallback(
            string text,
            string language,
            RealtimeTranslationConfig config,
            string error,
            long? sequence = null,
            DateTime audioStartUtc = default,
            DateTime audioEndUtc = default,
            double translationLatencyMs = 0,
            long segmentId = 0)
        {
            return new SubtitleDisplay
            {
                OriginalText = text,
                TranslatedText = text,
                IsFallback = true,
                StatusText = config.FallbackToOriginal
                    ? Localizer.S("RealtimeTranslation_FallbackBadge", "原文")
                    : Localizer.S("RealtimeTranslation_TranslateFailedBadge", "未翻译"),
                DetectedLanguage = language,
                ProviderName = "",
                Sequence = sequence ?? Interlocked.Increment(ref _sequence),
                SegmentId = segmentId,
                AudioStartUtc = audioStartUtc,
                AudioEndUtc = audioEndUtc,
                TranslationLatencyMs = translationLatencyMs
            };
        }

        public static bool IsSameLanguage(string source, string target)
        {
            static string Normalize(string? code)
            {
                code = (code ?? "").Trim().ToLowerInvariant();
                return code switch
                {
                    "zh" or "zh-cn" or "zh-hans" or "zh-hans-cn" => "zh-hans",
                    "zh-tw" or "zh-hk" or "zh-hant" => "zh-hant",
                    _ => code
                };
            }
            var s = Normalize(source);
            var t = Normalize(target);
            if (s == "auto" || s.Length == 0) return false;
            return s == t;
        }

        private static readonly (string Code, HashSet<string> Words)[] LatinStopwords =
        {
            ("en", Words("the is are and to of in that it you this for on with have be not what do we they he she was will can how hello hi thanks thank please yes no my your at from but or so if just like about when where who there here good morning evening welcome sorry")),
            ("fr", Words("le la les des un une et est de du que qui dans pour pas sur avec ce cette il elle je tu nous vous ils sont mais ou au aux en ne se plus comme tout bien merci bonjour comment allez monde oui non salut")),
            ("de", Words("der die das und ist nicht ein eine einen dem den des mit von zu im in auf für sich auch es ich du er sie wir ihr sind war wie aber oder wenn noch nur sehr danke hallo guten morgen geht dir bitte ja nein")),
            ("es", Words("el la los las de que y en un una es por con para no se del al lo como más pero sus le ya o este esta entre cuando muy sin sobre también hola gracias buenos días buenas tardes noches cómo estás bien adiós por favor")),
            ("pt", Words("o a os as de que e do da em um uma para com não por se na no como mais mas dos das ao ele ela seu sua ou quando muito obrigado obrigada olá bom dia boa tarde noite tudo bem você voce sim não")),
            ("it", Words("il lo la i gli le di che e in un una per con non da del della sono come più ma anche questo questa mio molto grazie ciao buongiorno buonasera come stai bene")),
            ("vi", Words("xin chào chao cảm ơn cam on bạn ban tôi toi là không khong có co được duoc và va của cua này nay đó do gì gi tốt tot khỏe khoe rất rat nhé nhe vâng vang dạ da"))
        };

        private static HashSet<string> Words(string words)
            => new(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

        private static (string Language, int Score, int EnglishScore) GuessLatinLanguage(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return ("", 0, 0);

            var tokens = new List<string>();
            var current = new StringBuilder();
            var hasVietnameseMarks = false;
            foreach (var ch in text)
            {
                if (ch >= 0x1EA0 && ch <= 0x1EF9) hasVietnameseMarks = true;
                if (char.IsLetter(ch) && (ch <= 0x024F || (ch >= 0x1E00 && ch <= 0x1EFF)))
                {
                    current.Append(char.ToLowerInvariant(ch));
                }
                else if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            if (current.Length > 0) tokens.Add(current.ToString());
            if (tokens.Count == 0) return (hasVietnameseMarks ? "vi" : "", hasVietnameseMarks ? 1 : 0, 0);

            var scores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (code, words) in LatinStopwords)
            {
                var score = 0;
                foreach (var token in tokens)
                {
                    if (words.Contains(token)) score++;
                }
                scores[code] = score;
            }

            var englishScore = scores.TryGetValue("en", out var en) ? en : 0;
            if (hasVietnameseMarks && scores["vi"] >= 1)
                return ("vi", scores["vi"], englishScore);

            var bestLanguage = "";
            var bestScore = 0;
            var tied = false;
            foreach (var (code, _) in LatinStopwords)
            {
                var score = scores[code];
                if (score > bestScore)
                {
                    bestScore = score;
                    bestLanguage = code;
                    tied = false;
                }
                else if (score == bestScore && score > 0)
                {
                    tied = true;
                }
            }
            if (bestScore == 0) return ("", 0, englishScore);
            if (tied) return ("", bestScore, englishScore);
            return (bestLanguage, bestScore, englishScore);
        }

        /// <summary>
        /// Uses the ASR language when available, but trusts the transcript's script when the local
        /// model tag is missing or clearly contradicts the text (for example English tagged as
        /// Chinese/Cantonese, which would otherwise be treated as the target language and never
        /// translated). For missing tags it applies script detection plus a small Latin stopword
        /// heuristic; unknown Latin text stays "auto" so providers can auto-detect it.
        /// </summary>
        public static string ResolveSourceLanguage(string? detectedLanguage, string text)
        {
            var detected = TranslationLanguageMap.NormalizeSourceFromAsr(detectedLanguage);
            var latinGuess = GuessLatinLanguage(text);
            if (string.IsNullOrWhiteSpace(text))
                return detected;

            int cjk = 0, kana = 0, hangul = 0, cyrillic = 0, arabic = 0, thai = 0, latin = 0;
            foreach (var ch in text)
            {
                if (ch >= 0x3040 && ch <= 0x30FF) kana++;
                else if (ch >= 0xAC00 && ch <= 0xD7AF) hangul++;
                else if (ch >= 0x4E00 && ch <= 0x9FFF) cjk++;
                else if (ch >= 0x0400 && ch <= 0x04FF) cyrillic++;
                else if ((ch >= 0x0600 && ch <= 0x06FF) || (ch >= 0x0750 && ch <= 0x077F)) arabic++;
                else if (ch >= 0x0E00 && ch <= 0x0E7F) thai++;
                else if (char.IsLetter(ch) && (ch <= 0x024F || (ch >= 0x1E00 && ch <= 0x1EFF))) latin++;
            }

            var script = DominantScript(cjk, kana, hangul, cyrillic, arabic, thai, latin);
            if (detected != "auto" && IsScriptMismatch(detected, script))
                detected = "auto";

            if (detected != "auto")
            {
                if (detected == "en" && latinGuess.Language.Length > 0
                    && latinGuess.Language != "en"
                    && latinGuess.Score >= 2
                    && latinGuess.Score > latinGuess.EnglishScore)
                {
                    return latinGuess.Language;
                }
                return detected;
            }

            if (script == "ja") return "ja";
            if (script == "ko") return "ko";
            if (script == "ar") return "ar";
            if (script == "th") return "th";
            if (script == "ru") return "ru";
            if (script == "zh") return "zh";
            if (latin > 0)
                return latinGuess.Language.Length > 0 ? latinGuess.Language : "auto";
            return "auto";
        }

        private static string DominantScript(int cjk, int kana, int hangul, int cyrillic, int arabic, int thai, int latin)
        {
            if (kana > 0 && kana >= latin) return "ja";
            if (hangul > 0 && hangul >= latin) return "ko";
            if (arabic > 0 && arabic >= latin) return "ar";
            if (thai > 0 && thai >= latin) return "th";
            if (cyrillic > 0 && cyrillic >= latin) return "ru";
            if (cjk > 0 && cjk >= latin) return "zh";
            if (latin > 0) return "latin";
            return "";
        }

        private static bool IsScriptMismatch(string detected, string script)
        {
            if (script.Length == 0) return false;
            if (script == "latin")
                return detected is not ("en" or "fr" or "de" or "es" or "pt" or "it" or "vi");
            if (script == "zh")
                return detected is not ("zh" or "zh-Hant" or "yue");
            return !string.Equals(detected, script, StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            LibmpvIptvClient.Diagnostics.Logger.Debug("[RealtimeSubtitle] 实时字幕协调器已释放");
            StopSession();
        }
    }
}
