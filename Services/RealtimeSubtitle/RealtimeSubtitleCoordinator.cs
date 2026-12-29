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
        public string StatusText { get; init; } = "";
        public string DetectedLanguage { get; init; } = "";
        public string ProviderName { get; init; } = "";
        public long Sequence { get; init; }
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
        private readonly object _publishGate = new();
        private Task _publishTail = Task.CompletedTask;
        private long _sequence;

        public event Action<SubtitleDisplay>? SubtitleReady;

        public RealtimeSubtitleCoordinator(TranslationRouter? router = null)
        {
            _router = router ?? TranslationRouter.Shared;
            _config.Normalize();
        }

        public TranslationRouter Router => _router;

        public void UpdateConfig(RealtimeTranslationConfig config)
        {
            var copy = (config ?? new RealtimeTranslationConfig()).Clone();
            copy.Normalize();
            lock (_gate) { _config = copy; }
        }

        public void StartSession()
        {
            CancellationTokenSource? old;
            lock (_gate)
            {
                old = _sessionCts;
                _sessionCts = new CancellationTokenSource();
                _batchTexts.Clear();
                _batchLanguage = "";
                _batchCts?.Cancel();
                _batchCts = null;
            }
            try { old?.Cancel(); } catch { }
            try { old?.Dispose(); } catch { }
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
            }
            try { batch?.Cancel(); } catch { }
            try { old?.Cancel(); } catch { }
            try { old?.Dispose(); } catch { }
            try { batch?.Dispose(); } catch { }
        }

        public void ClearBatch()
        {
            lock (_gate)
            {
                _batchTexts.Clear();
                _batchLanguage = "";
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
                config = _config.Clone();
                sessionToken = _sessionCts?.Token ?? CancellationToken.None;
            }

            if (config.BatchWindowMs <= 0)
            {
                _ = ProcessAndPublishAsync(segment.Text, segment.DetectedLanguage, config, sessionToken);
                return;
            }

            CancellationTokenSource myBatch;
            lock (_gate)
            {
                _batchTexts.Add(segment.Text.Trim());
                if (string.IsNullOrWhiteSpace(_batchLanguage) && !string.IsNullOrWhiteSpace(segment.DetectedLanguage))
                    _batchLanguage = segment.DetectedLanguage;
                try { _batchCts?.Cancel(); } catch { }
                myBatch = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                _batchCts = myBatch;
            }
            _ = DelayedBatchAsync(config, myBatch);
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
            lock (_gate)
            {
                if (!ReferenceEquals(_batchCts, myBatch)) return;
                _batchCts = null;
                text = SubtitleTextSegmenter.JoinSegments(_batchTexts);
                language = _batchLanguage;
                _batchTexts.Clear();
                _batchLanguage = "";
            }
            await ProcessAndPublishAsync(text, language, config, myBatch.Token).ConfigureAwait(false);
        }

        private async Task ProcessAndPublishAsync(string text, string detectedLanguage, RealtimeTranslationConfig config, CancellationToken ct)
        {
            try
            {
                var clean = SubtitleTextSegmenter.NormalizeTranscript(text);
                if (clean.Length == 0) return;
                var activeConfig = (config ?? CurrentConfig()).Clone();
                activeConfig.Normalize();
                var sentences = SubtitleTextSegmenter.SplitSentences(clean);
                if (sentences.Count == 0) sentences.Add(clean);

                // Start every sentence together so one slow request no longer delays the rest;
                // PublishBatchAsync emits cards in global submission order across batches.
                var tasks = StartSentenceTranslations(sentences, detectedLanguage, activeConfig, ct);
                await PublishBatchAsync(tasks, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn("[RealtimeSubtitle] translate pipeline failed: " + ex.Message);
                if (ct.IsCancellationRequested) return;
                var fallback = MakeFallback(SubtitleTextSegmenter.NormalizeTranscript(text), detectedLanguage, config ?? CurrentConfig(), "");
                var fallbackTasks = new List<Task<SubtitleDisplay?>> { Task.FromResult<SubtitleDisplay?>(fallback) };
                await PublishBatchAsync(fallbackTasks, ct).ConfigureAwait(false);
            }
        }

        private List<Task<SubtitleDisplay?>> StartSentenceTranslations(
            List<string> sentences,
            string detectedLanguage,
            RealtimeTranslationConfig config,
            CancellationToken cancellationToken)
        {
            var tasks = new List<Task<SubtitleDisplay?>>(sentences.Count);
            foreach (var sentence in sentences)
            {
                if (cancellationToken.IsCancellationRequested) break;
                tasks.Add(ProcessSentenceAsync(sentence, detectedLanguage, config, cancellationToken));
            }
            return tasks;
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
                LibmpvIptvClient.Diagnostics.Logger.Warn("[RealtimeSubtitle] sentence translation failed: " + ex.Message);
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
                try { await previous.ConfigureAwait(false); } catch { }
                foreach (var task in tasks)
                {
                    if (ct.IsCancellationRequested) break;
                    var card = await AwaitCardAsync(task, ct).ConfigureAwait(false);
                    if (card == null || ct.IsCancellationRequested) continue;
                    try { SubtitleReady?.Invoke(card); }
                    catch (Exception ex)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Warn("[RealtimeSubtitle] subtitle handler failed: " + ex.Message);
                    }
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

            var tasks = StartSentenceTranslations(sentences, detectedLanguage, config, cancellationToken);
            foreach (var task in tasks)
            {
                var card = await AwaitCardAsync(task, cancellationToken).ConfigureAwait(false);
                if (card != null && !cancellationToken.IsCancellationRequested) cards.Add(card);
            }
            return cards;
        }

        private async Task<SubtitleDisplay?> ProcessSentenceAsync(
            string clean,
            string detectedLanguage,
            RealtimeTranslationConfig config,
            CancellationToken cancellationToken)
        {
            var source = config.SourceLanguage;
            if (string.IsNullOrWhiteSpace(source) || source == "auto")
                source = ResolveSourceLanguage(detectedLanguage, clean);

            var target = config.TargetLanguage;
            var seq = Interlocked.Increment(ref _sequence);
            if (IsSameLanguage(source, target))
            {
                return new SubtitleDisplay
                {
                    OriginalText = clean,
                    TranslatedText = clean,
                    IsFallback = false,
                    StatusText = "",
                    DetectedLanguage = source,
                    ProviderName = "",
                    Sequence = seq
                };
            }

            var request = new TranslationRequest
            {
                Text = clean,
                SourceLanguage = source,
                TargetLanguage = target,
                SystemPrompt = config.CustomSystemPrompt
            };

            TranslationResult result;
            try
            {
                result = await _router.TranslateAsync(config, request, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = TranslationResult.Fail(TranslationErrorKind.Network, ex.Message);
            }

            if (result.Success && !string.IsNullOrWhiteSpace(result.Text))
            {
                return new SubtitleDisplay
                {
                    OriginalText = clean,
                    TranslatedText = result.Text,
                    IsFallback = false,
                    StatusText = "",
                    DetectedLanguage = string.IsNullOrWhiteSpace(result.DetectedLanguage) ? source : result.DetectedLanguage,
                    ProviderName = result.ProviderName,
                    Sequence = seq
                };
            }

            return MakeFallback(clean, source, config, result.ErrorMessage, seq);
        }

        private RealtimeTranslationConfig CurrentConfig()
        {
            lock (_gate) { return _config.Clone(); }
        }

        private SubtitleDisplay MakeFallback(string text, string language, RealtimeTranslationConfig config, string error, long? sequence = null)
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
                Sequence = sequence ?? Interlocked.Increment(ref _sequence)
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
        /// Uses the ASR language when available (correcting obvious Latin-script mismatches), and for
        /// missing tags applies script detection plus a small Latin stopword heuristic. Unknown Latin
        /// text stays "auto" so providers can auto-detect it instead of assuming English.
        /// </summary>
        public static string ResolveSourceLanguage(string? detectedLanguage, string text)
        {
            var detected = TranslationLanguageMap.NormalizeSourceFromAsr(detectedLanguage);
            var latinGuess = GuessLatinLanguage(text);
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

            if (string.IsNullOrWhiteSpace(text)) return "auto";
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
            if (kana > 0) return "ja";
            if (hangul > 0) return "ko";
            if (arabic > 0 && arabic >= latin) return "ar";
            if (thai > 0 && thai >= latin) return "th";
            if (cyrillic > 0 && cyrillic >= latin) return "ru";
            if (cjk > 0 && cjk >= latin) return "zh";
            if (latin > 0)
                return latinGuess.Language.Length > 0 ? latinGuess.Language : "auto";
            if (cjk > 0) return "zh";
            if (cyrillic > 0) return "ru";
            if (arabic > 0) return "ar";
            if (thai > 0) return "th";
            return "auto";
        }

        public void Dispose()
        {
            StopSession();
        }
    }
}
