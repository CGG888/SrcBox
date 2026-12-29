using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient;
using LibmpvIptvClient.Services.RealtimeSubtitle;
using LibmpvIptvClient.Services.Translation;
using LibmpvIptvClient.Services.WebRemote.Voice;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class RealtimeTranslationConfigTests
    {
        [TestMethod]
        public void Defaults_AreDisabledAndKeylessMyMemoryOnly()
        {
            var cfg = new RealtimeTranslationConfig();
            Assert.IsFalse(cfg.Enabled);
            Assert.IsFalse(cfg.AutoStartOnPlay);
            Assert.AreEqual("auto", cfg.SourceLanguage);
            Assert.AreEqual("zh-Hans", cfg.TargetLanguage);
            Assert.AreEqual(1, cfg.Providers.Count);
            Assert.AreEqual(TranslationProviderKind.MyMemory, cfg.Providers[0].Kind);
            Assert.AreEqual(TranslationProviderPresets.MyMemoryPresetId, cfg.Providers[0].PresetId);
            Assert.IsTrue(cfg.Providers[0].Enabled);
            Assert.AreEqual("", cfg.Providers[0].EncryptedApiKey);
            Assert.AreEqual("", cfg.Providers[0].ApiKey);
        }

        [TestMethod]
        public void Normalize_ClampsOutOfRangeValues()
        {
            var cfg = new RealtimeTranslationConfig
            {
                SourceLanguage = "",
                TargetLanguage = "",
                VadSensitivity = "bogus",
                SegmentSilenceMs = 10,
                SegmentMaxSeconds = 99,
                BatchWindowMs = 99999,
                TimeoutMs = 10,
                Style = new SubtitleStyleConfig
                {
                    FontSize = 999,
                    BackgroundOpacity = 4,
                    MaxLines = 99,
                    HorizontalAlignment = "Diagonal",
                    Position = "Middle",
                    SubtitleMode = "Weird",
                    OriginalPosition = "Left",
                    OriginalFontScale = 4,
                    TextColor = "not-a-color",
                    HoldMs = 99999
                }
            };

            cfg.Normalize();

            Assert.AreEqual("auto", cfg.SourceLanguage);
            Assert.AreEqual("zh-Hans", cfg.TargetLanguage);
            Assert.AreEqual("normal", cfg.VadSensitivity);
            Assert.AreEqual(250, cfg.SegmentSilenceMs);
            Assert.AreEqual(15, cfg.SegmentMaxSeconds);
            Assert.AreEqual(3000, cfg.BatchWindowMs);
            Assert.AreEqual(1000, cfg.TimeoutMs);
            Assert.AreEqual(72, cfg.Style.FontSize);
            Assert.AreEqual(1, cfg.Style.BackgroundOpacity);
            Assert.AreEqual(4, cfg.Style.MaxLines);
            Assert.AreEqual("Center", cfg.Style.HorizontalAlignment);
            Assert.AreEqual("Bottom", cfg.Style.Position);
            Assert.AreEqual("Translated", cfg.Style.SubtitleMode);
            Assert.AreEqual("Below", cfg.Style.OriginalPosition);
            Assert.AreEqual(1, cfg.Style.OriginalFontScale);
            Assert.AreEqual("#FFFFFF", cfg.Style.TextColor);
            Assert.AreEqual(20000, cfg.Style.HoldMs);
        }

        [TestMethod]
        public void Clone_IsDeepForStyleAndProviders()
        {
            var cfg = new RealtimeTranslationConfig();
            cfg.Style.FontSize = 42;
            cfg.Providers[0].ApiKey = "secret";
            cfg.Providers.Add(TranslationProviderPresets.CreateConfig("zhipu-flash"));

            var copy = cfg.Clone();
            copy.Style.FontSize = 20;
            copy.Providers[0].Enabled = false;
            copy.Providers[1].ApiKey = "other";
            cfg.Providers.Add(TranslationProviderPresets.CreateConfig("groq"));

            Assert.AreEqual(42, cfg.Style.FontSize);
            Assert.IsTrue(cfg.Providers[0].Enabled);
            Assert.AreEqual("", cfg.Providers[1].ApiKey);
            Assert.AreEqual(2, copy.Providers.Count);
        }

        [TestMethod]
        public void ProviderSecrets_ProtectAndResolveViaDpapi()
        {
            var p = new TranslationProviderConfig { ApiKey = "plain-key", SecondarySecret = "second" };
            p.ProtectSecrets();

            Assert.AreEqual("", p.ApiKey);
            Assert.AreEqual("", p.SecondarySecret);
            Assert.IsTrue(p.EncryptedApiKey.Length > 0);
            Assert.AreNotEqual("plain-key", p.EncryptedApiKey);
            Assert.AreEqual("plain-key", p.ResolveApiKey());
            Assert.AreEqual("second", p.ResolveSecondarySecret());
        }

        [TestMethod]
        public void ColorUtil_NormalizesHexAndParsesArgb()
        {
            Assert.AreEqual("#A1B2C3", SubtitleColorUtil.NormalizeHex("#a1b2c3", "#000000"));
            Assert.AreEqual("#A1B2C3", SubtitleColorUtil.NormalizeHex("80a1b2c3", "#000000"));
            Assert.AreEqual("#123456", SubtitleColorUtil.NormalizeHex("bad", "#123456"));
            Assert.IsTrue(SubtitleColorUtil.TryParseRgb("#A1B2C3", out var r, out var g, out var b));
            Assert.AreEqual(0xA1, r);
            Assert.AreEqual(0xB2, g);
            Assert.AreEqual(0xC3, b);
            Assert.IsFalse(SubtitleColorUtil.TryParseRgb("", out _, out _, out _));
        }
    }

    [TestClass]
    public class TranslationProviderPresetTests
    {
        [TestMethod]
        public void Presets_CoverFreeDomesticReservedAndCustom()
        {
            Assert.AreEqual(1, TranslationProviderPresets.ByGroup("custom").Count(p => p.PresetId == TranslationProviderPresets.CustomOpenAiPresetId));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "opencode-zen"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "zhipu-flash"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "siliconflow"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "modelscope"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "openrouter-free"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "groq-free"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "gemini-free"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "cloudflare-workers-ai"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "azure-translator-f0"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("free").Any(p => p.PresetId == "mymemory"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("domestic").Count() >= 7);
            Assert.IsTrue(TranslationProviderPresets.ByGroup("reserved").Count() >= 6);
        }

        [TestMethod]
        public void SupportedKinds_AreOnlyOpenAiAzureMyMemory()
        {
            Assert.IsTrue(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.OpenAiCompatible));
            Assert.IsTrue(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.AzureTranslator));
            Assert.IsTrue(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.MyMemory));
            Assert.IsFalse(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.BaiduTranslate));
            Assert.IsFalse(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.YoudaoTranslate));
            Assert.IsFalse(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.TencentTmt));
            Assert.IsFalse(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.AliyunMt));
            Assert.IsFalse(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.DeepL));
            Assert.IsFalse(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.LibreTranslate));
        }

        [TestMethod]
        public void ReservedPresets_CreateDisabledConfigs()
        {
            var cfg = TranslationProviderPresets.CreateConfig("deepl");
            Assert.IsFalse(cfg.Enabled);
            Assert.AreEqual(TranslationProviderKind.DeepL, cfg.Kind);

            var custom = TranslationProviderPresets.CreateConfig(TranslationProviderPresets.CustomOpenAiPresetId);
            Assert.IsTrue(custom.Enabled);
            Assert.AreEqual(TranslationProviderKind.OpenAiCompatible, custom.Kind);
        }

        [TestMethod]
        public void LanguageMap_MyMemoryCodesAndAsrNormalization()
        {
            Assert.AreEqual("zh-CN", TranslationLanguageMap.ToMyMemory("zh-Hans"));
            Assert.AreEqual("zh-TW", TranslationLanguageMap.ToMyMemory("zh-Hant"));
            Assert.AreEqual("", TranslationLanguageMap.ToMyMemory("auto"));
            Assert.AreEqual("zh", TranslationLanguageMap.NormalizeSourceFromAsr("zh"));
            Assert.AreEqual("zh-Hant", TranslationLanguageMap.NormalizeSourceFromAsr("zh-Hant"));
            Assert.AreEqual("yue", TranslationLanguageMap.NormalizeSourceFromAsr("yue"));
            Assert.AreEqual("en", TranslationLanguageMap.NormalizeSourceFromAsr("en-US"));
            Assert.AreEqual("auto", TranslationLanguageMap.NormalizeSourceFromAsr("de"));
        }
    }

    [TestClass]
    public class TranslationRouterTests
    {
        private sealed class FakeTranslationService : ITranslationService
        {
            public Func<TranslationRequest, TranslationProviderConfig, TranslationResult> Handler { get; set; }
                = (_, _) => TranslationResult.Ok("ok", "id", "name", 1);
            public int Calls { get; private set; }

            public Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult(Handler(request, config));
            }

            public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        private static RealtimeTranslationConfig TwoProviders()
        {
            var cfg = new RealtimeTranslationConfig
            {
                Providers = new List<TranslationProviderConfig>
                {
                    new()
                    {
                        Id = "p1", Name = "First", Kind = TranslationProviderKind.OpenAiCompatible,
                        Enabled = true, BaseUrl = "http://one", Model = "m1"
                    },
                    new()
                    {
                        Id = "p2", Name = "Second", Kind = TranslationProviderKind.MyMemory,
                        Enabled = true
                    }
                }
            };
            return cfg;
        }

        [TestMethod]
        public async Task Fallback_GoesToNextProviderAndCachesSuccess()
        {
            var fake = new FakeTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var cfg = TwoProviders();
            var callsByProvider = new Dictionary<string, int>();

            fake.Handler = (req, p) =>
            {
                callsByProvider[p.Id] = callsByProvider.TryGetValue(p.Id, out var n) ? n + 1 : 1;
                return p.Id == "p1"
                    ? TranslationResult.Fail(TranslationErrorKind.Auth, "bad key", p.Id, p.Name)
                    : TranslationResult.Ok("你好", p.Id, p.Name, 3);
            };

            var request = new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" };
            var first = await router.TranslateAsync(cfg, request);
            Assert.IsTrue(first.Success);
            Assert.AreEqual("你好", first.Text);
            Assert.AreEqual("p2", first.ProviderId);

            // Second call must hit the LRU cache and not invoke either provider again.
            var second = await router.TranslateAsync(cfg, request);
            Assert.IsTrue(second.Success);
            Assert.AreEqual("你好", second.Text);
            Assert.AreEqual(1, callsByProvider["p1"]);
            Assert.AreEqual(1, callsByProvider["p2"]);

            // The failed provider stays in cooldown and is skipped for a new text.
            var third = await router.TranslateAsync(cfg, new TranslationRequest { Text = "world", SourceLanguage = "en", TargetLanguage = "zh-Hans" });
            Assert.IsTrue(third.Success);
            Assert.AreEqual(1, callsByProvider["p1"]);
            Assert.AreEqual(2, callsByProvider["p2"]);
            Assert.AreEqual(1, router.Usage.GetTodayRequests("p1"));
            Assert.AreEqual(2, router.Usage.GetTodayRequests("p2"));
        }

        [TestMethod]
        public async Task AllProvidersFailing_ReturnsFailureAndCooldownsEach()
        {
            var fake = new FakeTranslationService
            {
                Handler = (_, p) => TranslationResult.Fail(TranslationErrorKind.Network, "offline", p.Id, p.Name)
            };
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var cfg = TwoProviders();

            var result = await router.TranslateAsync(cfg, new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" });
            Assert.IsFalse(result.Success);
            Assert.AreEqual(2, fake.Calls);

            var again = await router.TranslateAsync(cfg, new TranslationRequest { Text = "next", SourceLanguage = "en", TargetLanguage = "zh-Hans" });
            Assert.IsFalse(again.Success);
            Assert.AreEqual(2, fake.Calls, "Cooling-down providers must be skipped until cooldown expires.");
        }

        [TestMethod]
        public async Task UnsupportedProvider_IsSkipped()
        {
            var fake = new FakeTranslationService
            {
                Handler = (_, p) => TranslationResult.Ok("ok", p.Id, p.Name, 1)
            };
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var cfg = new RealtimeTranslationConfig
            {
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "r1", Name = "Reserved", Kind = TranslationProviderKind.DeepL, Enabled = true, BaseUrl = "http://x" },
                    new() { Id = "p2", Name = "MyMemory", Kind = TranslationProviderKind.MyMemory, Enabled = true }
                }
            };

            var result = await router.TranslateAsync(cfg, new TranslationRequest { Text = "hi", SourceLanguage = "en", TargetLanguage = "zh-Hans" });
            Assert.IsTrue(result.Success);
            Assert.AreEqual("p2", result.ProviderId);
            Assert.AreEqual(1, fake.Calls);
        }

        [TestMethod]
        public async Task LocalRpdLimit_BlocksBeforeCallingProvider()
        {
            var fake = new FakeTranslationService();
            var usage = new TranslationUsageStore(persist: false);
            usage.RecordRequest("p2", 4, true);
            var router = new TranslationRouter(usage: usage, factory: _ => fake);
            var p = new TranslationProviderConfig
            {
                Id = "p2", Name = "MyMemory", Kind = TranslationProviderKind.MyMemory,
                Enabled = true, Rpd = 1
            };
            var cfg = new RealtimeTranslationConfig { Providers = new List<TranslationProviderConfig> { p } };

            var result = await router.TranslateAsync(cfg, new TranslationRequest { Text = "hi", SourceLanguage = "en", TargetLanguage = "zh-Hans" });
            Assert.IsFalse(result.Success);
            Assert.AreEqual(TranslationErrorKind.RateLimited, result.ErrorKind);
            Assert.AreEqual(0, fake.Calls);
        }
    }

    [TestClass]
    public class RealtimeSubtitleCoordinatorTests
    {
        private sealed class FakeTranslationService : ITranslationService
        {
            public Func<TranslationRequest, TranslationProviderConfig, TranslationResult> Handler { get; set; }
                = (_, _) => TranslationResult.Fail(TranslationErrorKind.Network, "offline");

            public Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult(Handler(request, config));

            public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        private static RealtimeTranslationConfig Config(bool fallbackToOriginal = true)
        {
            var cfg = new RealtimeTranslationConfig
            {
                SourceLanguage = "auto",
                TargetLanguage = "zh-Hans",
                FallbackToOriginal = fallbackToOriginal,
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "p1", Name = "Fake", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "http://x", Model = "m" }
                }
            };
            cfg.Normalize();
            return cfg;
        }

        [TestMethod]
        public async Task SameLanguage_ReturnsOriginalWithoutCallingProvider()
        {
            var fake = new FakeTranslationService { Handler = (_, _) => throw new Exception("must not be called") };
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);

            var display = await coordinator.ProcessSegmentAsync("你好世界", "zh", Config());

            Assert.IsNotNull(display);
            Assert.IsFalse(display.IsFallback);
            Assert.AreEqual("你好世界", display.TranslatedText);
            Assert.AreEqual("你好世界", display.OriginalText);
        }

        [TestMethod]
        public async Task TranslationSuccess_ProducesTranslatedCard()
        {
            var fake = new FakeTranslationService
            {
                Handler = (req, p) => TranslationResult.Ok("Hello world", p.Id, p.Name, 5)
            };
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var cfg = Config(true);
            coordinator.UpdateConfig(cfg);

            var display = await coordinator.ProcessSegmentAsync("hello", "en", cfg);

            Assert.IsNotNull(display);
            Assert.IsFalse(display.IsFallback);
            Assert.AreEqual("Hello world", display.TranslatedText);
            Assert.AreEqual("hello", display.OriginalText);
            Assert.AreEqual("Fake", display.ProviderName);
        }

        [TestMethod]
        public async Task AllProvidersFailing_FallsBackToOriginalText()
        {
            var fake = new FakeTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);

            var display = await coordinator.ProcessSegmentAsync("hello", "en", Config(true));

            Assert.IsNotNull(display);
            Assert.IsTrue(display.IsFallback);
            Assert.AreEqual("hello", display.OriginalText);
            Assert.AreEqual("hello", display.TranslatedText);
            Assert.IsFalse(string.IsNullOrWhiteSpace(display.StatusText));
        }

        [TestMethod]
        public async Task FallbackBadgeReflectsFallbackToOriginalSetting()
        {
            var fake = new FakeTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);

            var display = await coordinator.ProcessSegmentAsync("hello", "en", Config(false));

            Assert.IsNotNull(display);
            Assert.IsTrue(display.IsFallback);
            Assert.AreEqual("hello", display.TranslatedText);
            Assert.AreNotEqual("", display.StatusText);
        }
    }

    [TestClass]
    public class VadSegmenterTests
    {
        private static short[] Silence(int ms, int amp = 0)
        {
            var data = new short[VadSegmenter.SampleRate * ms / 1000];
            for (var i = 0; i < data.Length; i++) data[i] = (short)amp;
            return data;
        }

        private static short[] Tone(int ms, short amplitude = 3000)
        {
            var n = VadSegmenter.SampleRate * ms / 1000;
            var data = new short[n];
            for (var i = 0; i < n; i++)
                data[i] = (short)((i % 2 == 0) ? amplitude : -amplitude);
            return data;
        }

        [TestMethod]
        public void Silence_ProducesNoSegments()
        {
            var vad = new VadSegmenter();
            var output = new List<short[]>();
            vad.Push(Silence(1500), output);
            vad.Flush(output);
            Assert.AreEqual(0, output.Count);
        }

        [TestMethod]
        public void SpeechThenSilence_EmitsOneSegment()
        {
            var vad = new VadSegmenter { SilenceMs = 400 };
            var output = new List<short[]>();
            vad.Push(Tone(800), output);
            Assert.AreEqual(0, output.Count, "Segment must wait for trailing silence before finalizing.");
            vad.Push(Silence(700), output);
            Assert.AreEqual(1, output.Count);
            Assert.IsTrue(output[0].Length > VadSegmenter.SampleRate / 2);
        }

        [TestMethod]
        public void Flush_EmitsBufferedSpeechSegment()
        {
            var vad = new VadSegmenter();
            var output = new List<short[]>();
            vad.Push(Tone(500), output);
            vad.Flush(output);
            Assert.AreEqual(1, output.Count);
        }

        [TestMethod]
        public void MaxSeconds_ForcesSegmentBoundary()
        {
            var vad = new VadSegmenter { MaxSeconds = 2 };
            var output = new List<short[]>();
            vad.Push(Tone(3200), output);
            Assert.IsTrue(output.Count >= 1);
            Assert.IsTrue(output[0].Length <= VadSegmenter.SampleRate * 2);
        }

        [TestMethod]
        public void SensitivityThresholds_AreOrdered()
        {
            Assert.IsTrue(VadSegmenter.ThresholdForSensitivity("low") > VadSegmenter.ThresholdForSensitivity("normal"));
            Assert.IsTrue(VadSegmenter.ThresholdForSensitivity("normal") > VadSegmenter.ThresholdForSensitivity("high"));
            Assert.AreEqual(0.02, VadSegmenter.ThresholdForSensitivity(null));
        }
    }

    [TestClass]
    public class SpeechLanguageExtractionTests
    {
        [TestMethod]
        public void ExtractLanguage_ReadsSenseVoiceControlToken()
        {
            Assert.AreEqual("zh", OfflineSpeechRecognizer.ExtractLanguage("<|zh|><|NEUTRAL|><|Speech|><|woitn|>你好"));
            Assert.AreEqual("yue", OfflineSpeechRecognizer.ExtractLanguage("<|yue|>早唞"));
            Assert.AreEqual("en", OfflineSpeechRecognizer.ExtractLanguage("<|EN|>hello"));
            Assert.AreEqual("", OfflineSpeechRecognizer.ExtractLanguage("plain text"));
            Assert.AreEqual("", OfflineSpeechRecognizer.ExtractLanguage(null));
        }
    }
}
