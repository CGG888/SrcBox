using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
using ManySpeech.AliParaformerAsr;
using ManySpeech.AliParaformerAsr.Model;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace LibmpvIptvClient.Services.WebRemote.Voice
{
    /// <summary>
    /// Runs the downloaded model in-process. Loading it costs seconds, so the engine is created on first
    /// use and kept warm; one short utterance then costs far less than the round trip that brought it here.
    /// </summary>
    /// <summary>Transcript plus the SenseVoice language control token extracted from the raw output.</summary>
    public sealed class SpeechRecognitionDetail
    {
        public string Text { get; init; } = "";
        public string Language { get; init; } = "";
        /// <summary>SenseVoice audio event token (Speech, BGM, Applause, Laughter, ...).</summary>
        public string Event { get; init; } = "";
        public string RawText { get; init; } = "";
        public bool IsEmpty => string.IsNullOrWhiteSpace(Text);
        /// <summary>False for music / applause / laughter segments that should not become subtitles.</summary>
        public bool IsSpeechEvent => string.IsNullOrEmpty(Event) || Event == "Speech";
    }

    public sealed class OfflineSpeechRecognizer : IDisposable
    {
        private const int FeatureWidth = 560;
        private const int BlankTokenId = 0;
        private const int EosTokenId = 2;
        private const int AutoLanguageId = 0;
        private const int WithItnTextNormId = 14;

        private static readonly System.Text.RegularExpressions.Regex LanguageTag =
            new System.Text.RegularExpressions.Regex(@"<\|(zh|en|ja|ko|yue)\|>", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly object SharedGate = new object();
        private static OfflineSpeechRecognizer? _shared;
        private static string _sharedDirectory = "";
        private static int _warmGeneration;
        private static readonly System.Text.RegularExpressions.Regex TranscriptTag =
            new System.Text.RegularExpressions.Regex(@"<\|[^|>]*\|>", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex EventTag =
            new System.Text.RegularExpressions.Regex(@"<\|(Speech|BGM|Applause|Laughter|Cry|Sneeze|Cough)\|>", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex TranscriptSpace =
            new System.Text.RegularExpressions.Regex(@"\s+", System.Text.RegularExpressions.RegexOptions.Compiled);

        private readonly object _gate = new object();
        private readonly string _directory;
        private InferenceSession? _session;
        private string[]? _tokens;
        private string? _mvnPath;
        private ConfEntity? _frontendConfig;

        public OfflineSpeechRecognizer(string directory)
        {
            _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        }

        /// <summary>Model directory this instance reads from.</summary>
        public string Directory => _directory;

        /// <summary>
        /// One recognizer per model directory: rebuilding the ONNX session per sentence would cost more
        /// than the sentence itself, and two sessions would double the memory for no gain.
        /// </summary>
        public static OfflineSpeechRecognizer For(string? directory)
        {
            var resolved = VoiceModelStore.Resolve(directory);
            lock (SharedGate)
            {
                if (_shared == null || !string.Equals(_sharedDirectory, resolved, StringComparison.OrdinalIgnoreCase))
                {
                    _shared?.Dispose();
                    _shared = new OfflineSpeechRecognizer(resolved);
                    _sharedDirectory = resolved;
                    Logger.Debug($"[Voice] 离线语音识别器已创建 directory={resolved}");
                }

                return _shared;
            }
        }

        /// <summary>
        /// Drops the warm engine so its memory goes back to the system: the switch turning off, or the model
        /// being deleted, both mean the session has nothing left to answer. The next sentence loads it again.
        /// </summary>
        public static void Forget()
        {
            lock (SharedGate)
            {
                Logger.Info("[Voice] 离线语音识别引擎已释放");
                _warmGeneration++;
                _shared?.Dispose();
                _shared = null;
                _sharedDirectory = "";
            }
        }

        /// <summary>
        /// Loads the engine and runs one silent clip through it. A throw means the files on disk cannot
        /// produce a transcript, which is what "ready" has to mean before anybody speaks into a phone.
        /// </summary>
        public static void VerifyRunnable(string? directory = null)
        {
            Logger.Debug($"[Voice] 离线语音引擎自检开始 directory={VoiceModelStore.Resolve(directory)}");
            var recognizer = For(directory);
            recognizer.EnsureLoaded();
            recognizer.Transcribe(new VoiceAudioClip { Samples = new short[4000] });
            Logger.Debug("[Voice] 离线语音引擎自检通过");
        }

        /// <summary>True when the engine can run: the model files are on disk.</summary>
        public static bool IsReady(string? directory = null) => VoiceModelStore.IsInstalled(directory);

        /// <summary>
        /// Recognises one utterance. Runs on a worker thread because the first call also loads the model.
        /// </summary>
        public Task<string> TranscribeAsync(VoiceAudioClip clip, CancellationToken cancellationToken = default)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            return Task.Run(() => Transcribe(clip), cancellationToken);
        }

        /// <summary>Recognises one utterance of 16 kHz mono samples; empty text means nothing was said.</summary>
        public string Transcribe(VoiceAudioClip clip) => TranscribeDetailed(clip).Text;

        /// <summary>Same as <see cref="Transcribe"/> but also keeps the language token from SenseVoice output.</summary>
        public SpeechRecognitionDetail TranscribeDetailed(VoiceAudioClip clip)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));

            var started = System.Diagnostics.Stopwatch.StartNew();
            var samples = ToFloats(clip.Samples);
            if (samples.Length == 0)
            {
                Logger.Debug("[Voice] 离线语音识别跳过 reason=empty_samples");
                return new SpeechRecognitionDetail();
            }
            Logger.Debug($"[Voice] 离线语音识别开始 samples={clip.Samples.Length} rate={clip.SampleRateHz}Hz lang={clip.Lang}");

            lock (_gate)
            {
                EnsureLoaded();
                float[] features;
                using (var stream = new OfflineStream(_mvnPath!, _frontendConfig!))
                {
                    stream.AddSamples(samples);
                    features = stream.OfflineInputEntity.Speech ?? Array.Empty<float>();
                }

                var frames = features.Length / FeatureWidth;
                if (frames == 0)
                {
                    Logger.Debug($"[Voice] 离线语音识别跳过 reason=empty_features samples={clip.Samples.Length} rate={clip.SampleRateHz}Hz");
                    return new SpeechRecognitionDetail();
                }

                var inputs = new List<NamedOnnxValue>(4)
                {
                    NamedOnnxValue.CreateFromTensor("speech", new DenseTensor<float>(features, new[] { 1, frames, FeatureWidth })),
                    NamedOnnxValue.CreateFromTensor("speech_lengths", new DenseTensor<int>(new[] { frames }, new[] { 1 })),
                    NamedOnnxValue.CreateFromTensor("language", new DenseTensor<int>(new[] { AutoLanguageId }, new[] { 1 })),
                    NamedOnnxValue.CreateFromTensor("textnorm", new DenseTensor<int>(new[] { WithItnTextNormId }, new[] { 1 }))
                };

                using var results = _session!.Run(inputs, new[] { "ctc_logits" });
                var logits = results.First().AsTensor<float>();
                var raw = DecodeCtc(logits, _tokens!);
                var detail = new SpeechRecognitionDetail
                {
                    Text = CleanTranscript(raw),
                    Language = ExtractLanguage(raw),
                    Event = ExtractEvent(raw),
                    RawText = raw
                };
                Logger.Debug($"[Voice] 离线语音识别完成 chars={detail.Text.Length} language={detail.Language} event={detail.Event} frames={frames} elapsed={started.ElapsedMilliseconds}ms");
                return detail;
            }
        }

        public Task<SpeechRecognitionDetail> TranscribeDetailedAsync(VoiceAudioClip clip, CancellationToken cancellationToken = default)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            return Task.Run(() => TranscribeDetailed(clip), cancellationToken);
        }

        /// <summary>Extracts the SenseVoice language control token such as &lt;|zh|&gt; / &lt;|en|&gt;.</summary>
        public static string ExtractLanguage(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var match = LanguageTag.Match(raw);
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() : "";
        }

        /// <summary>Extracts the SenseVoice audio event token such as &lt;|Speech|&gt; or &lt;|BGM|&gt;.</summary>
        public static string ExtractEvent(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var match = EventTag.Match(raw);
            if (!match.Success) return "";
            var value = match.Groups[1].Value.ToLowerInvariant();
            return value switch
            {
                "speech" => "Speech",
                "bgm" => "BGM",
                "applause" => "Applause",
                "laughter" => "Laughter",
                "cry" => "Cry",
                "sneeze" => "Sneeze",
                "cough" => "Cough",
                _ => ""
            };
        }

        /// <summary>
        /// Loads the engine ahead of the first sentence: the constructor reads a 228 MB model, and paying that
        /// while the speaker waits is the difference between an instant answer and a two second one.
        /// </summary>
        public static void Warm(string? directory = null)
        {
            if (!IsReady(directory))
            {
                Logger.Debug($"[Voice] 离线语音预热跳过 reason=model_missing directory={VoiceModelStore.Resolve(directory)}");
                return;
            }

            int generation;
            lock (SharedGate) { generation = _warmGeneration; }
            Logger.Debug($"[Voice] 离线语音预热开始 directory={VoiceModelStore.Resolve(directory)}");

            Task.Run(() =>
            {
                try
                {
                    var recognizer = For(directory);
                    lock (SharedGate)
                    {
                        if (generation != _warmGeneration || !ReferenceEquals(_shared, recognizer)) return;
                    }
                    recognizer.EnsureLoaded();
                    // If the switch was turned off (Forget) while the model was loading, drop the
                    // session again so an off subtitle pipeline never keeps a warm model in memory.
                    lock (SharedGate)
                    {
                        if (generation != _warmGeneration || !ReferenceEquals(_shared, recognizer))
                            recognizer.Dispose();
                    }
                    Logger.Info("[Voice] 离线语音预热完成");
                }
                catch (Exception ex) { Logger.Error($"[Voice] 离线语音预热失败 error={ex.GetType().Name}: {ex.Message}"); }
            });
        }

        private void EnsureLoaded()
        {
            lock (_gate)
            {
                if (_session != null) return;
                var started = System.Diagnostics.Stopwatch.StartNew();

                var model = Path.Combine(_directory, VoiceModelStore.ModelFileName);
                var config = Path.Combine(_directory, VoiceModelStore.ConfigFileName);
                var mvn = Path.Combine(_directory, VoiceModelStore.MvnFileName);
                var tokens = Path.Combine(_directory, VoiceModelStore.TokensFileName);

                foreach (var path in new[] { model, config, mvn, tokens })
                {
                    if (!File.Exists(path))
                    {
                        Logger.Error($"[Voice] 离线语音模型文件缺失 path={path}");
                        throw new FileNotFoundException("speech model file is missing", path);
                    }
                }

                _tokens = File.ReadAllLines(tokens, Encoding.UTF8)
                    .Select(line => line.Split('\t')[0])
                    .ToArray();
                _mvnPath = mvn;
                _frontendConfig = CreateFrontendConfig();

                // The engine defaults to one thread; a spoken command is latency sensitive and the box is idle.
                var threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
                using var options = new SessionOptions();
                options.IntraOpNumThreads = threads;
                options.InterOpNumThreads = 1;
                options.LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL;
                _session = new InferenceSession(model, options);
                Logger.Info($"[Voice] 离线语音引擎加载完成 directory={_directory} model={model} threads={threads} elapsed={started.ElapsedMilliseconds}ms");
            }
        }

        /// <summary>
        /// Greedy CTC decoding: keep the argmax of each frame, collapse runs of the same token and drop
        /// blanks. SenseVoice emits each character over several frames, so skipping the collapse would
        /// repeat every letter in the transcript.
        /// </summary>
        private static string DecodeCtc(Tensor<float> logits, string[] tokens)
        {
            var timeSteps = logits.Dimensions[logits.Dimensions.Length - 2];
            var vocab = logits.Dimensions[logits.Dimensions.Length - 1];
            var builder = new StringBuilder();
            var previous = -1;

            for (var t = 0; t < timeSteps; t++)
            {
                var best = BlankTokenId;
                var bestValue = float.NegativeInfinity;
                for (var k = 0; k < vocab; k++)
                {
                    var value = logits[0, t, k];
                    if (value > bestValue)
                    {
                        bestValue = value;
                        best = k;
                    }
                }

                if (best == previous) continue;
                previous = best;
                if (best == BlankTokenId) continue;
                if (best == EosTokenId) break;
                if (best >= 0 && best < tokens.Length) builder.Append(tokens[best]);
            }

            return builder.ToString().Replace("▁", " ").Trim();
        }

        private static ConfEntity CreateFrontendConfig() => new ConfEntity
        {
            frontend = "wav_frontend",
            frontend_conf = new FrontendConfEntity
            {
                fs = 16000,
                window = "hamming",
                n_mels = 80,
                frame_length = 25,
                frame_shift = 10,
                dither = 0,
                lfr_m = 7,
                lfr_n = 6,
                snip_edges = true
            }
        };

        /// <summary>
        /// The SenseVoice front end prefixes every sentence with its own control tokens - language, emotion,
        /// audio event and ITN mode, as in "&lt;|yue|&gt; &lt;|NEUTRAL|&gt; &lt;|Speech|&gt; &lt;|woitn|&gt; 大家好". They are not
        /// words anybody said: the command router would match nothing and then read them back as part of the
        /// "not understood" answer, so only the plain sentence is kept.
        /// </summary>
        public static string CleanTranscript(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";

            return TranscriptSpace.Replace(TranscriptTag.Replace(raw, " "), " ").Trim();
        }

        /// <summary>16-bit PCM to the normalised floats the front end expects.</summary>
        public static float[] ToFloats(short[] samples)
        {
            if (samples == null || samples.Length == 0) return Array.Empty<float>();

            var floats = new float[samples.Length];
            for (var i = 0; i < samples.Length; i++) floats[i] = samples[i] / 32768f;
            return floats;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                Logger.Debug($"[Voice] 离线语音引擎实例已释放 directory={_directory} hadSession={_session != null}");
                _session?.Dispose();
                _session = null;
                _tokens = null;
                _mvnPath = null;
                _frontendConfig = null;
            }
        }
    }
}
