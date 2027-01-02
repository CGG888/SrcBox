using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient;
using LibmpvIptvClient.Helpers;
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
            Assert.AreEqual(350, cfg.SegmentSilenceMs);
            Assert.AreEqual(4, cfg.SegmentMaxSeconds);
        }

        [TestMethod]
        public void Normalize_DoesNotRewriteUserSelectedModel()
        {
            var cfg = new RealtimeTranslationConfig
            {
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "d1", PresetId = "deepseek", Name = "DeepSeek", Kind = TranslationProviderKind.OpenAiCompatible, BaseUrl = "https://api.deepseek.com", Model = "deepseek-chat" },
                    new() { Id = "d2", PresetId = "deepseek", Name = "DeepSeek 2", Kind = TranslationProviderKind.OpenAiCompatible, BaseUrl = "https://api.deepseek.com", Model = "deepseek-reasoner" }
                }
            };

            cfg.Normalize();

            Assert.AreEqual("deepseek-chat", cfg.Providers[0].Model);
            Assert.AreEqual("deepseek-reasoner", cfg.Providers[1].Model);
        }

        [TestMethod]
        public void LoadFrom_MigratesPresetModelsOnceAndKeepsLaterSelections()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srcbox-rt-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                var path = System.IO.Path.Combine(dir, PlaybackSettings.FileName);
                System.IO.File.WriteAllText(path, """
                {
                  "SettingsSchemaVersion": 3,
                  "RealtimeTranslation": {
                    "Providers": [
                      { "Id": "d1", "PresetId": "deepseek", "Name": "DeepSeek", "Kind": 0, "Enabled": true, "BaseUrl": "https://api.deepseek.com", "Model": "deepseek-chat" }
                    ]
                  }
                }
                """);

                var migrated = PlaybackSettings.LoadFrom(path);
                Assert.AreEqual(4, migrated.SettingsSchemaVersion);
                Assert.AreEqual("deepseek-flash", migrated.RealtimeTranslation!.Providers[0].Model,
                    "legacy schema migrates old preset model ids once");

                migrated.RealtimeTranslation.Providers[0].Model = "deepseek-chat";
                migrated.SaveTo(path);

                var reloaded = PlaybackSettings.LoadFrom(path);
                Assert.AreEqual("deepseek-chat", reloaded.RealtimeTranslation!.Providers[0].Model,
                    "a model selected after migration must survive save and reload");
            }
            finally
            {
                try { System.IO.Directory.Delete(dir, true); } catch { }
            }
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
        public void SubtitleStyle_OriginalFontSizeIsIndependentWithLegacyMigration()
        {
            var legacy = new SubtitleStyleConfig { FontSize = 40, OriginalFontScale = 0.5 };
            legacy.Normalize();
            Assert.AreEqual(20, legacy.OriginalFontSize, "Legacy configs without OriginalFontSize derive it from the scale.");

            var independent = new SubtitleStyleConfig { FontSize = 24, OriginalFontSize = 42 };
            independent.Normalize();
            Assert.AreEqual(42, independent.OriginalFontSize);
            Assert.AreEqual(24, independent.FontSize);

            var clamped = new SubtitleStyleConfig { OriginalFontSize = 999 };
            clamped.Normalize();
            Assert.AreEqual(72, clamped.OriginalFontSize);

            var copy = independent.Clone();
            Assert.AreEqual(42, copy.OriginalFontSize);
        }

        [TestMethod]
        public void SubtitleStyle_IndependentOriginalStyleNormalizesAndClones()
        {
            var style = new SubtitleStyleConfig
            {
                FontFamily = "Segoe UI",
                FontWeight = "Bold",
                OutlineColor = "#112233",
                OutlineThickness = 3,
                OriginalFontFamily = "",
                OriginalFontWeight = "",
                OriginalOutlineColor = "",
                OriginalOutlineThickness = -1,
                OriginalGap = 99,
                LineSpacing = 5,
                OriginalLineSpacing = 0.1,
                OriginalBackgroundOpacity = 3,
                OriginalBackgroundCornerRadius = 99
            };
            style.Normalize();

            Assert.AreEqual("Segoe UI", style.OriginalFontFamily);
            Assert.AreEqual("Bold", style.OriginalFontWeight);
            Assert.AreEqual("#112233", style.OriginalOutlineColor);
            Assert.AreEqual(3, style.OriginalOutlineThickness);
            Assert.AreEqual(40, style.OriginalGap);
            Assert.AreEqual(2.0, style.LineSpacing);
            Assert.AreEqual(0.8, style.OriginalLineSpacing);
            Assert.AreEqual(1, style.OriginalBackgroundOpacity);
            Assert.AreEqual(24, style.OriginalBackgroundCornerRadius);

            var copy = style.Clone();
            copy.OriginalFontFamily = "Arial";
            Assert.AreEqual("Segoe UI", style.OriginalFontFamily);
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
            Assert.IsTrue(TranslationProviderPresets.ByGroup("domestic").Any(p => p.PresetId == "baidu-fanyi"));
            Assert.IsTrue(TranslationProviderPresets.ByGroup("domestic").Count() >= 8);
            Assert.IsTrue(TranslationProviderPresets.ByGroup("reserved").Count() >= 5);
        }

        [TestMethod]
        public void SupportedKinds_IncludeOpenAiAzureMyMemoryAndBaidu()
        {
            Assert.IsTrue(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.OpenAiCompatible));
            Assert.IsTrue(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.AzureTranslator));
            Assert.IsTrue(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.MyMemory));
            Assert.IsTrue(TranslationProviderPresets.IsKindSupported(TranslationProviderKind.BaiduTranslate));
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
        public void Presets_UseCurrentOfficialEndpointsAndModels()
        {
            Assert.AreEqual("deepseek-v4.1-flash", TranslationProviderPresets.CreateConfig("opencode-zen").Model);
            Assert.AreEqual("glm-4.7-flash", TranslationProviderPresets.CreateConfig("zhipu-flash").Model);
            Assert.AreEqual("tencent/Hunyuan-MT-7B", TranslationProviderPresets.CreateConfig("siliconflow").Model);
            Assert.AreEqual("gemini-3.5-flash-lite", TranslationProviderPresets.CreateConfig("gemini-free").Model);

            var deepseek = TranslationProviderPresets.CreateConfig("deepseek");
            Assert.AreEqual("https://api.deepseek.com", deepseek.BaseUrl);
            Assert.AreEqual("deepseek-flash", deepseek.Model);

            var hunyuan = TranslationProviderPresets.CreateConfig("tencent-hunyuan");
            Assert.AreEqual("https://api.hunyuan.cloud.tencent.com/v1", hunyuan.BaseUrl);
            Assert.AreEqual("hy4-flash", hunyuan.Model);

            var xunfei = TranslationProviderPresets.CreateConfig("xunfei-spark");
            Assert.AreEqual("https://maas-api.cn-huabei-1.xf-yun.com/v2", xunfei.BaseUrl);
            Assert.AreEqual("spark-x2.6-4b", xunfei.Model);

            var moonshot = TranslationProviderPresets.CreateConfig("moonshot");
            Assert.AreEqual("https://api.moonshot.cn/v1", moonshot.BaseUrl);
            Assert.AreEqual("kimi-k3.2-flash", moonshot.Model);

            var aiApi = TranslationProviderPresets.CreateConfig("aiapi-network");
            Assert.AreEqual("https://api.aiapi.network/v1", aiApi.BaseUrl);
            Assert.AreEqual("glm-5.3-flash", aiApi.Model);
            var aiApiPreset = TranslationProviderPresets.Find("aiapi-network")!;
            Assert.AreEqual("global", aiApiPreset.Group);
            Assert.IsTrue(aiApiPreset.PinEndpoint);
            Assert.IsTrue(aiApiPreset.RequiresKey);
            Assert.AreEqual("RealtimeTranslation_PresetHint_Paid", aiApiPreset.QuotaHint);
        }

        [TestMethod]
        public void MigrateLegacy_UpdatesOutdatedPresetDefaultsOnly()
        {
            var zen = TranslationProviderPresets.CreateConfig("opencode-zen");
            zen.BaseUrl = "https://opencode.ai/zen/v1";
            zen.Model = "hy4-flash-free";
            TranslationProviderPresets.MigrateLegacy(zen);
            Assert.AreEqual("https://opencode.ai/inference/openai/v1", zen.BaseUrl);
            Assert.AreEqual("deepseek-v4.1-flash", zen.Model);

            var oldFreeZen = TranslationProviderPresets.CreateConfig("opencode-zen");
            oldFreeZen.Model = "deepseek-v4.1-flash-free";
            TranslationProviderPresets.MigrateLegacy(oldFreeZen);
            Assert.AreEqual("deepseek-v4.1-flash", oldFreeZen.Model);

            var customZen = TranslationProviderPresets.CreateConfig("opencode-zen");
            customZen.BaseUrl = "https://example.test/v1";
            customZen.Model = "my-custom-model";
            TranslationProviderPresets.MigrateLegacy(customZen);
            Assert.AreEqual("https://example.test/v1", customZen.BaseUrl);
            Assert.AreEqual("my-custom-model", customZen.Model);

            var zhipu = TranslationProviderPresets.CreateConfig("zhipu-flash");
            zhipu.Model = "glm-4.5-flash";
            TranslationProviderPresets.MigrateLegacy(zhipu);
            Assert.AreEqual("glm-4.7-flash", zhipu.Model);

            var gemini = TranslationProviderPresets.CreateConfig("gemini-free");
            gemini.Model = "gemini-2.0-flash-lite";
            TranslationProviderPresets.MigrateLegacy(gemini);
            Assert.AreEqual("gemini-3.5-flash-lite", gemini.Model);

            var deepseek = TranslationProviderPresets.CreateConfig("deepseek");
            deepseek.BaseUrl = "https://api.deepseek.com/v1";
            deepseek.Model = "deepseek-chat";
            TranslationProviderPresets.MigrateLegacy(deepseek);
            Assert.AreEqual("https://api.deepseek.com", deepseek.BaseUrl);
            Assert.AreEqual("deepseek-flash", deepseek.Model);

            var xunfei = TranslationProviderPresets.CreateConfig("xunfei-spark");
            xunfei.BaseUrl = "https://spark-api-open.xf-yun.com/v1";
            xunfei.Model = "generalv3.5";
            TranslationProviderPresets.MigrateLegacy(xunfei);
            Assert.AreEqual("https://maas-api.cn-huabei-1.xf-yun.com/v2", xunfei.BaseUrl);
            Assert.AreEqual("spark-x2.6-4b", xunfei.Model);

            var hunyuan = TranslationProviderPresets.CreateConfig("tencent-hunyuan");
            hunyuan.Model = "hunyuan-turbos-latest";
            TranslationProviderPresets.MigrateLegacy(hunyuan);
            Assert.AreEqual("hy4-flash", hunyuan.Model);

            var moonshot = TranslationProviderPresets.CreateConfig("moonshot");
            moonshot.Model = "moonshot-v1-8k";
            TranslationProviderPresets.MigrateLegacy(moonshot);
            Assert.AreEqual("kimi-k3.2-flash", moonshot.Model);

            var modelscope = TranslationProviderPresets.CreateConfig("modelscope");
            modelscope.Model = "";
            TranslationProviderPresets.MigrateLegacy(modelscope);
            Assert.AreEqual("deepseek-ai/DeepSeek-V4.1-Flash", modelscope.Model);

            var customModelScope = TranslationProviderPresets.CreateConfig("modelscope");
            customModelScope.BaseUrl = "https://example.test/v1";
            customModelScope.Model = "";
            TranslationProviderPresets.MigrateLegacy(customModelScope);
            Assert.AreEqual("", customModelScope.Model);
        }

        [TestMethod]
        public void LanguageMap_MyMemoryCodesAndAsrNormalization()
        {
            Assert.AreEqual("zh-CN", TranslationLanguageMap.ToMyMemory("zh-Hans"));
            Assert.AreEqual("zh-TW", TranslationLanguageMap.ToMyMemory("zh-Hant"));
            Assert.AreEqual("Autodetect", TranslationLanguageMap.ToMyMemory("auto"));
            Assert.AreEqual("zh", TranslationLanguageMap.NormalizeSourceFromAsr("zh"));
            Assert.AreEqual("zh-Hant", TranslationLanguageMap.NormalizeSourceFromAsr("zh-Hant"));
            Assert.AreEqual("yue", TranslationLanguageMap.NormalizeSourceFromAsr("yue"));
            Assert.AreEqual("en", TranslationLanguageMap.NormalizeSourceFromAsr("en-US"));
            Assert.AreEqual("de", TranslationLanguageMap.NormalizeSourceFromAsr("de"));
            Assert.AreEqual("de", TranslationLanguageMap.NormalizeSourceFromAsr("de-DE"));
            Assert.AreEqual("fr", TranslationLanguageMap.NormalizeSourceFromAsr("fra"));
            Assert.AreEqual("ja", TranslationLanguageMap.NormalizeSourceFromAsr("ja-JP"));
            Assert.AreEqual("zh-Hant", TranslationLanguageMap.NormalizeSourceFromAsr("zh-TW"));
            Assert.AreEqual("auto", TranslationLanguageMap.NormalizeSourceFromAsr("xx"));
            CollectionAssert.AreEqual(
                new[] { "auto", "zh", "yue", "en", "ja", "ko" },
                TranslationLanguageMap.SourceLanguages.Select(x => x.Code).ToArray(),
                "Only languages the local SenseVoice model recognizes belong in the source list.");
            Assert.IsFalse(TranslationLanguageMap.SourceLanguages.Any(x => x.Code == "fr"));
            Assert.IsFalse(TranslationLanguageMap.SourceLanguages.Any(x => x.Code == "zh-Hant"));
        }

        [TestMethod]
        public void Normalize_UnsupportedSourceLanguageFallsBackToAuto()
        {
            var cfg = new RealtimeTranslationConfig { SourceLanguage = "fr" };
            cfg.Normalize();
            Assert.AreEqual("auto", cfg.SourceLanguage);

            cfg.SourceLanguage = "zh-Hant";
            cfg.Normalize();
            Assert.AreEqual("auto", cfg.SourceLanguage);

            cfg.SourceLanguage = "yue";
            cfg.Normalize();
            Assert.AreEqual("yue", cfg.SourceLanguage);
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
        public async Task Timeout_IsClassifiedAsTimeoutNotCancelled()
        {
            var cfg = new RealtimeTranslationConfig
            {
                TimeoutMs = 1000,
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "slow", Name = "Slow", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "http://x", Model = "m" }
                }
            };

            var service = new HangingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => service);
            var result = await router.TranslateAsync(cfg,
                new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" });

            Assert.IsFalse(result.Success);
            Assert.AreEqual(TranslationErrorKind.Timeout, result.ErrorKind);
        }

        [TestMethod]
        public async Task ConcurrentRequests_AreBoundedPerProvider()
        {
            var service = new CountingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => service);
            var cfg = new RealtimeTranslationConfig
            {
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "p1", Name = "Slow", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "http://x", Model = "m" }
                }
            };

            var tasks = Enumerable.Range(0, 4)
                .Select(i => router.TranslateAsync(cfg, new TranslationRequest { Text = "sentence " + i, SourceLanguage = "en", TargetLanguage = "zh-Hans" }))
                .ToList();
            await Task.Delay(100);
            Assert.AreEqual(3, service.Started, "Only three requests may run at once for one provider.");

            service.ReleaseAll();
            var results = await Task.WhenAll(tasks);
            Assert.IsTrue(results.All(r => r.Success));
            Assert.AreEqual(4, service.Started);
        }

        private sealed class HangingTranslationService : ITranslationService
        {
            public async Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return TranslationResult.Ok("never", config.Id, config.Name, 0);
                }
                catch (OperationCanceledException)
                {
                    // Real adapters classify against the token they received (the linked timeout token).
                    return TranslationResult.Fail(TranslationErrorKind.Cancelled, "Cancelled", config.Id, config.Name);
                }
            }

            public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        private sealed class CountingTranslationService : ITranslationService
        {
            private readonly TaskCompletionSource<bool> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _started;
            public int Started => Volatile.Read(ref _started);
            public void ReleaseAll() => _gate.TrySetResult(true);

            public async Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _started);
                await _gate.Task.ConfigureAwait(false);
                return TranslationResult.Ok("translated " + request.Text, config.Id, config.Name, 1);
            }

            public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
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

        [TestMethod]
        public async Task CachedTranslation_IsReturnedEvenAfterDailyLimitIsReached()
        {
            var fake = new FakeTranslationService
            {
                Handler = (req, p) => TranslationResult.Ok("你好", p.Id, p.Name, 2)
            };
            var usage = new TranslationUsageStore(persist: false);
            var router = new TranslationRouter(usage: usage, factory: _ => fake);
            var p = new TranslationProviderConfig
            {
                Id = "p2", Name = "MyMemory", Kind = TranslationProviderKind.MyMemory,
                Enabled = true, Rpd = 1
            };
            var cfg = new RealtimeTranslationConfig { Providers = new List<TranslationProviderConfig> { p } };
            var request = new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" };

            var first = await router.TranslateAsync(cfg, request);
            var second = await router.TranslateAsync(cfg, request);

            Assert.IsTrue(first.Success);
            Assert.IsTrue(second.Success);
            Assert.AreEqual("你好", second.Text);
            Assert.AreEqual(1, fake.Calls);
        }

        [TestMethod]
        public async Task OpenAiCompatible_NormalAndStreamingModesShareContract()
        {
            var seenBodies = new List<string>();
            var http = new HttpClient(new StubHttpHandler(request =>
            {
                var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                seenBodies.Add(body);
                if (body.Contains("\"stream\":true"))
                {
                    var sse = "data: {\"choices\":[{\"delta\":{\"content\":\"你\"}}]}\n\n" +
                              "data: {\"choices\":[{\"delta\":{\"content\":\"好\"}}]}\n\n" +
                              "data: [DONE]\n\n";
                    var content = new StringContent(sse, Encoding.UTF8);
                    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"你好\"}}]}", Encoding.UTF8, "application/json")
                };
            }));
            var service = new OpenAiCompatibleTranslationService(http);
            var config = new TranslationProviderConfig
            {
                Id = "p1", Name = "Fake", Kind = TranslationProviderKind.OpenAiCompatible,
                Enabled = true, BaseUrl = "https://example.test/v1", Model = "m", Streaming = true
            };
            var request = new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" };

            var normal = await service.TranslateAsync(request, config, CancellationToken.None);
            Assert.IsTrue(normal.Success);
            Assert.AreEqual("你好", normal.Text);
            StringAssert.Contains(seenBodies[0], "\"stream\":false");

            var chunks = new List<string>();
            var streamed = await service.TranslateStreamAsync(
                request, config, text => { chunks.Add(text); return Task.CompletedTask; }, CancellationToken.None);
            Assert.IsTrue(streamed.Success);
            Assert.AreEqual("你好", streamed.Text);
            CollectionAssert.AreEqual(new[] { "你", "你好" }, chunks);
            StringAssert.Contains(seenBodies[1], "\"stream\":true");
        }

        [TestMethod]
        public async Task OpenAiCompatible_StreamingCancellationEndsCleanly()
        {
            var sse = "data: {\"choices\":[{\"delta\":{\"content\":\"你\"}}]}\n\ndata: [DONE]\n\n";
            var http = new HttpClient(new StubHttpHandler(_ =>
            {
                var content = new StringContent(sse, Encoding.UTF8);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }));
            var service = new OpenAiCompatibleTranslationService(http);
            var config = new TranslationProviderConfig
            {
                Id = "p1", Name = "Fake", Kind = TranslationProviderKind.OpenAiCompatible,
                Enabled = true, BaseUrl = "https://example.test/v1", Model = "m", Streaming = true
            };
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var chunks = new List<string>();
            var result = await service.TranslateStreamAsync(
                new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" },
                config, text => { chunks.Add(text); return Task.CompletedTask; }, cts.Token);

            Assert.IsFalse(result.Success);
            Assert.AreEqual(TranslationErrorKind.Cancelled, result.ErrorKind);
            Assert.AreEqual(0, chunks.Count);
        }

        private sealed class StubHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
            public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) => _handler = handler;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(_handler(request));
        }

        [TestMethod]
        public void HttpFailure_429QuotaBody_IsQuotaAndPreservesMessage()
        {
            var body = "{\"type\":\"error\",\"error\":{\"type\":\"FreeUsageLimitError\",\"message\":\"Free usage limit reached. Please subscribe to OpenCode Go.\"}}";
            var result = TranslationHttpHelper.ClassifyHttpFailure(429, body, "p", "OpenCode Zen", 3608);

            Assert.AreEqual(TranslationErrorKind.Quota, result.ErrorKind);
            StringAssert.Contains(result.ErrorMessage, "Free usage limit reached");
            Assert.AreEqual(3608, result.RetryAfterSeconds);
        }

        [TestMethod]
        public void HttpFailure_Auth_KeepsProviderDetail()
        {
            var result = TranslationHttpHelper.ClassifyHttpFailure(
                401, "{\"error\":{\"message\":\"Invalid API key provided\"}}", "p", "Provider", 0);

            Assert.AreEqual(TranslationErrorKind.Auth, result.ErrorKind);
            StringAssert.Contains(result.ErrorMessage, "Invalid API key provided");
        }

        [TestMethod]
        public async Task MyMemory_429WarningBody_IsQuotaWithRetryAfter()
        {
            var body = "{\"responseData\":{\"translatedText\":\"MYMEMORY WARNING: YOU USED ALL AVAILABLE FREE TRANSLATIONS FOR TODAY.\"},\"responseStatus\":429}";
            var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            }));
            var service = new MyMemoryTranslationService(http);
            var config = new TranslationProviderConfig
            {
                Id = "m1", Name = "MyMemory", Kind = TranslationProviderKind.MyMemory, Enabled = true
            };

            var result = await service.TranslateAsync(
                new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" },
                config, CancellationToken.None);

            Assert.AreEqual(TranslationErrorKind.Quota, result.ErrorKind);
            Assert.AreEqual(3600, result.RetryAfterSeconds);
            StringAssert.Contains(result.ErrorMessage, "MYMEMORY WARNING");
        }

        [TestMethod]
        public async Task OpenAiCompatible_LegacyZenBaseUrlIsMigrated()
        {
            Uri? seenUri = null;
            var http = new HttpClient(new StubHttpHandler(request =>
            {
                seenUri = request.RequestUri;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"choices\":[{\"message\":{\"content\":\"你好\"}}]}",
                        Encoding.UTF8, "application/json")
                };
            }));
            var service = new OpenAiCompatibleTranslationService(http);
            var config = new TranslationProviderConfig
            {
                Id = "z1", Name = "OpenCode Zen", Kind = TranslationProviderKind.OpenAiCompatible,
                Enabled = true, BaseUrl = "https://opencode.ai/zen/v1", Model = "deepseek-v4.1-flash-free"
            };

            var result = await service.TranslateAsync(
                new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" },
                config, CancellationToken.None);

            Assert.IsTrue(result.Success);
            Assert.AreEqual("https://opencode.ai/inference/openai/v1/chat/completions", seenUri!.ToString());
        }

        [TestMethod]
        public async Task OpenAiCompatible_GeminiFallsBackToNativeModelList()
        {
            var requested = new List<string>();
            var http = new HttpClient(new StubHttpHandler(request =>
            {
                var url = request.RequestUri!.ToString();
                requested.Add(url);
                if (url.Contains("/openai/models", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (url.Contains("generativelanguage.googleapis.com/v1beta/models?key=g-key", StringComparison.OrdinalIgnoreCase))
                {
                    var body = "{\"models\":[" +
                        "{\"name\":\"models/gemini-3.5-flash-lite\",\"supportedGenerationMethods\":[\"generateContent\"]}," +
                        "{\"name\":\"models/text-embedding-004\",\"supportedGenerationMethods\":[\"embedContent\"]}]}";
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));
            var service = new OpenAiCompatibleTranslationService(http);
            var config = new TranslationProviderConfig
            {
                Id = "g1", Name = "Gemini", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true,
                BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
                ApiKey = "g-key", Model = "gemini-3.5-flash-lite"
            };

            var models = await service.ListModelsAsync(config, CancellationToken.None);

            CollectionAssert.AreEqual(new[] { "gemini-3.5-flash-lite" }, models.ToList());
            Assert.IsTrue(requested.Any(u => u.Contains("generativelanguage.googleapis.com/v1beta/models?key=g-key", StringComparison.OrdinalIgnoreCase)));
        }

        [TestMethod]
        public async Task OpenAiCompatible_CloudflareUsesModelSearchEndpoint()
        {
            var requested = new List<string>();
            var http = new HttpClient(new StubHttpHandler(request =>
            {
                var url = request.RequestUri!.ToString();
                requested.Add(url);
                if (url.Contains("/ai/models/search", StringComparison.OrdinalIgnoreCase))
                {
                    var body = "{\"success\":true,\"result\":[{\"name\":\"@cf/meta/llama-3-8b-instruct\"}]}";
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));
            var service = new OpenAiCompatibleTranslationService(http);
            var config = new TranslationProviderConfig
            {
                Id = "cf1", Name = "Cloudflare", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true,
                BaseUrl = "https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1",
                AccountId = "acc123", ApiKey = "cf-key", Model = "@cf/meta/llama-3-8b-instruct"
            };

            var models = await service.ListModelsAsync(config, CancellationToken.None);

            CollectionAssert.AreEqual(new[] { "@cf/meta/llama-3-8b-instruct" }, models.ToList());
            Assert.IsTrue(requested.Any(u => u.Contains("accounts/acc123/ai/models/search", StringComparison.OrdinalIgnoreCase)));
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

        private sealed class PendingTranslationService : ITranslationService
        {
            public List<TaskCompletionSource<TranslationResult>> Pending { get; } = new();

            public Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken)
            {
                var tcs = new TaskCompletionSource<TranslationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (Pending) Pending.Add(tcs);
                return tcs.Task;
            }

            public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        [TestMethod]
        public async Task Sentences_AreTranslatedConcurrentlyButReturnedInOrder()
        {
            var fake = new PendingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);

            var work = coordinator.ProcessSegmentCardsAsync("Hello world. How are you?", "en", Config());
            Assert.AreEqual(2, fake.Pending.Count, "Both sentences must start translating before either finishes.");

            fake.Pending[1].SetResult(TranslationResult.Ok("你好吗？", "p1", "Fake", 2));
            fake.Pending[0].SetResult(TranslationResult.Ok("你好世界。", "p1", "Fake", 2));
            var cards = await work.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(2, cards.Count);
            Assert.AreEqual("Hello world.", cards[0].OriginalText);
            Assert.AreEqual("你好世界。", cards[0].TranslatedText);
            Assert.AreEqual("How are you?", cards[1].OriginalText);
            Assert.AreEqual("你好吗？", cards[1].TranslatedText);
            Assert.IsTrue(cards[0].Sequence < cards[1].Sequence);
        }

        [TestMethod]
        public async Task ConcurrentFallback_KeepsSentenceSequenceOrder()
        {
            var fake = new PendingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);

            var work = coordinator.ProcessSegmentCardsAsync("Hello world. How are you?", "en", Config());
            Assert.AreEqual(2, fake.Pending.Count);
            fake.Pending[1].SetResult(TranslationResult.Fail(TranslationErrorKind.Network, "offline", "p1", "Fake"));
            fake.Pending[0].SetResult(TranslationResult.Fail(TranslationErrorKind.Network, "offline", "p1", "Fake"));
            var cards = await work.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(2, cards.Count);
            Assert.IsTrue(cards.All(c => c.IsFallback));
            Assert.IsTrue(cards[0].Sequence < cards[1].Sequence,
                "A fallback card must keep the sequence assigned to its sentence.");
        }

        [TestMethod]
        public async Task LaterBatch_DoesNotPublishAheadOfEarlierBatch()
        {
            var fake = new PendingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var cfg = Config();
            coordinator.UpdateConfig(cfg);
            coordinator.StartSession();
            try
            {
                var received = new List<SubtitleDisplay>();
                var gate = new object();
                var secondPublished = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
                coordinator.SubtitleReady += d =>
                {
                    lock (gate) received.Add(d);
                    if (d.OriginalText == "Second batch.") secondPublished.TrySetResult(d);
                };

                coordinator.Submit(new SpeechSegmentResult { Text = "First batch.", DetectedLanguage = "en" });
                coordinator.Submit(new SpeechSegmentResult { Text = "Second batch.", DetectedLanguage = "en" });
                Assert.AreEqual(2, fake.Pending.Count);

                fake.Pending[1].SetResult(TranslationResult.Ok("第二批。", "p1", "Fake", 2));
                await Task.Delay(150);
                lock (gate) Assert.AreEqual(0, received.Count, "A later batch must wait for the earlier batch to keep subtitle order.");
                Assert.IsFalse(secondPublished.Task.IsCompleted);

                fake.Pending[0].SetResult(TranslationResult.Ok("第一批。", "p1", "Fake", 2));
                await secondPublished.Task.WaitAsync(TimeSpan.FromSeconds(5));
                lock (gate)
                {
                    Assert.AreEqual(2, received.Count);
                    Assert.AreEqual("First batch.", received[0].OriginalText);
                    Assert.AreEqual("第一批。", received[0].TranslatedText);
                    Assert.AreEqual("Second batch.", received[1].OriginalText);
                    Assert.IsTrue(received[0].Sequence < received[1].Sequence);
                }
            }
            finally
            {
                foreach (var pending in fake.Pending) pending.TrySetCanceled();
                coordinator.StopSession();
                coordinator.Dispose();
            }
        }

        [TestMethod]
        public async Task Submit_RecordsPreviewAndFinalLatency()
        {
            var fake = new PendingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var now = new DateTime(2026, 12, 29, 0, 0, 10, DateTimeKind.Utc);
            var coordinator = new RealtimeSubtitleCoordinator(router, () => now);
            var cfg = Config();
            coordinator.UpdateConfig(cfg);
            coordinator.StartSession();
            try
            {
                var previewReady = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
                var finalReady = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
                coordinator.SubtitlePreviewReady += d => previewReady.TrySetResult(d);
                coordinator.SubtitleReady += d => finalReady.TrySetResult(d);

                var audioEnd = now.AddMilliseconds(-700);
                coordinator.Submit(new SpeechSegmentResult
                {
                    Text = "Hello world.",
                    DetectedLanguage = "en",
                    AudioStartUtc = audioEnd.AddSeconds(-2),
                    AudioEndUtc = audioEnd
                });
                await previewReady.Task.WaitAsync(TimeSpan.FromSeconds(5));

                var snapshot = coordinator.LatencySnapshot();
                Assert.AreEqual(1, snapshot.PreviewSamples);
                Assert.AreEqual(700, snapshot.PreviewP50Ms, 0.01);
                Assert.AreEqual(0, snapshot.FinalSamples);

                now = now.AddMilliseconds(250);
                fake.Pending[0].SetResult(TranslationResult.Ok("你好世界。", "p1", "Fake", 250));
                await finalReady.Task.WaitAsync(TimeSpan.FromSeconds(5));

                snapshot = coordinator.LatencySnapshot();
                Assert.AreEqual(1, snapshot.FinalSamples);
                Assert.AreEqual(950, snapshot.FinalP50Ms, 0.01);
                Assert.AreEqual(250, snapshot.TranslationP50Ms, 0.01);
            }
            finally
            {
                foreach (var pending in fake.Pending) pending.TrySetCanceled();
                coordinator.StopSession();
                coordinator.Dispose();
            }
        }

        [TestMethod]
        public async Task Submit_EmitsOriginalPreviewImmediatelyWithAudioSpanAndSequence()
        {
            var fake = new PendingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var cfg = Config();
            coordinator.UpdateConfig(cfg);
            coordinator.StartSession();
            try
            {
                var previews = new List<SubtitleDisplay>();
                var finals = new List<SubtitleDisplay>();
                var gate = new object();
                var previewReady = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
                var firstFinal = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
                var secondFinal = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
                coordinator.SubtitlePreviewReady += d =>
                {
                    lock (gate) previews.Add(d);
                    previewReady.TrySetResult(d);
                };
                coordinator.SubtitleReady += d =>
                {
                    lock (gate) finals.Add(d);
                    if (d.OriginalText.StartsWith("Hello", StringComparison.Ordinal)) firstFinal.TrySetResult(d);
                    else secondFinal.TrySetResult(d);
                };

                var audioStart = new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);
                var audioEnd = audioStart.AddSeconds(4);
                coordinator.Submit(new SpeechSegmentResult
                {
                    Text = "Hello world. How are you?",
                    DetectedLanguage = "en",
                    AudioStartUtc = audioStart,
                    AudioEndUtc = audioEnd
                });

                var preview = await previewReady.Task.WaitAsync(TimeSpan.FromSeconds(2));
                Assert.IsTrue(preview.IsPreview);
                Assert.AreEqual("Hello world. How are you?", preview.OriginalText);
                Assert.AreEqual("Hello world. How are you?", preview.TranslatedText);
                Assert.AreEqual(audioStart, preview.AudioStartUtc);
                Assert.AreEqual(audioEnd, preview.AudioEndUtc);
                Assert.AreEqual(2, fake.Pending.Count);
                lock (gate)
                {
                    Assert.AreEqual(1, previews.Count, "One original preview card is emitted per recognized segment.");
                    Assert.AreEqual(0, finals.Count, "Translation cards must not arrive before translations finish.");
                }

                fake.Pending[0].SetResult(TranslationResult.Ok("你好世界。", "p1", "Fake", 2));
                fake.Pending[1].SetResult(TranslationResult.Ok("你好吗？", "p1", "Fake", 2));
                var first = await firstFinal.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var second = await secondFinal.Task.WaitAsync(TimeSpan.FromSeconds(5));

                Assert.AreEqual(preview.Sequence, first.Sequence, "The final card replaces its preview using the same sequence.");
                Assert.AreEqual(audioStart, first.AudioStartUtc);
                Assert.IsTrue(first.AudioEndUtc > audioStart && first.AudioEndUtc < audioEnd);
                Assert.AreEqual(first.AudioEndUtc, second.AudioStartUtc);
                Assert.AreEqual(audioEnd, second.AudioEndUtc);
                Assert.AreEqual(first.Sequence + 1, second.Sequence);
            }
            finally
            {
                foreach (var pending in fake.Pending) pending.TrySetCanceled();
                coordinator.StopSession();
                coordinator.Dispose();
            }
        }

        [TestMethod]
        public async Task Submit_StreamsFirstCardBeforeLaterSentenceCompletes()
        {
            var fake = new PendingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var cfg = Config();
            coordinator.UpdateConfig(cfg);
            coordinator.StartSession();
            try
            {
                var firstReady = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
                var secondReady = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
                coordinator.SubtitleReady += d =>
                {
                    if (d.OriginalText.StartsWith("Hello", StringComparison.Ordinal)) firstReady.TrySetResult(d);
                    else secondReady.TrySetResult(d);
                };

                coordinator.Submit(new SpeechSegmentResult { Text = "Hello world. How are you?", DetectedLanguage = "en" });
                Assert.AreEqual(2, fake.Pending.Count);

                fake.Pending[0].SetResult(TranslationResult.Ok("你好世界。", "p1", "Fake", 2));
                var first = await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.AreEqual("Hello world.", first.OriginalText);
                Assert.IsFalse(secondReady.Task.IsCompleted, "The second card is still waiting for its translation.");

                fake.Pending[1].SetResult(TranslationResult.Ok("你好吗？", "p1", "Fake", 2));
                var second = await secondReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.AreEqual("How are you?", second.OriginalText);
                Assert.IsTrue(first.Sequence < second.Sequence);
            }
            finally
            {
                foreach (var pending in fake.Pending) pending.TrySetCanceled();
                coordinator.StopSession();
                coordinator.Dispose();
            }
        }

        [TestMethod]
        public async Task Submit_WithoutActiveSession_DropsLateSegmentsWithoutTranslation()
        {
            var fake = new PendingTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            coordinator.UpdateConfig(Config());
            var previews = new List<string>();
            var gate = new object();
            coordinator.SubtitlePreviewReady += d =>
            {
                lock (gate) previews.Add(d.OriginalText);
            };
            try
            {
                // Switch off (no session): a late segment must never call the translation API.
                coordinator.Submit(new SpeechSegmentResult { Text = "Hello world.", DetectedLanguage = "en" });
                Assert.AreEqual(0, fake.Pending.Count);

                coordinator.StartSession();
                coordinator.Submit(new SpeechSegmentResult { Text = "Before stop.", DetectedLanguage = "en" });
                Assert.AreEqual(1, fake.Pending.Count);

                coordinator.StopSession();
                coordinator.Submit(new SpeechSegmentResult { Text = "After stop.", DetectedLanguage = "en" });
                await Task.Delay(100);
                Assert.AreEqual(1, fake.Pending.Count, "A stopped session must not submit new translation requests.");
                lock (gate)
                {
                    Assert.AreEqual(1, previews.Count, "A stopped session must not emit previews for late segments.");
                    Assert.AreEqual("Before stop.", previews[0]);
                }
            }
            finally
            {
                foreach (var pending in fake.Pending) pending.TrySetCanceled();
                coordinator.StopSession();
                coordinator.Dispose();
            }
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
        public void SpanOutput_ReportsAbsoluteStartAndEnd()
        {
            var vad = new VadSegmenter { SilenceMs = 300 };
            var output = new List<AudioSegmentSpan>();
            vad.Push(Silence(500), output);
            vad.Push(Tone(500), output);
            Assert.AreEqual(0, output.Count, "Segment must wait for trailing silence before finalizing.");
            vad.Push(Silence(700), output);

            Assert.AreEqual(1, output.Count);
            var span = output[0];
            Assert.AreEqual(8000, span.StartSample);
            Assert.AreEqual(span.StartSample + span.Length, span.EndSample);
            Assert.AreEqual(9600, span.Length, "500 ms speech plus 100 ms kept trailing silence.");
            Assert.IsTrue(span.EndSample <= vad.TotalSamples);
        }

        [TestMethod]
        public void SpanOutput_FlushReportsStartAndLength()
        {
            var vad = new VadSegmenter();
            var output = new List<AudioSegmentSpan>();
            vad.Push(Silence(200), output);
            vad.Push(Tone(500), output);
            vad.Flush(output);

            Assert.AreEqual(1, output.Count);
            Assert.AreEqual(3200, output[0].StartSample);
            Assert.AreEqual(output[0].StartSample + output[0].Length, output[0].EndSample);
            Assert.AreEqual(8000, output[0].Length);
        }

        [TestMethod]
        public void QuietSpeech_AboveAmbientFloor_IsDetected()
        {
            // Low system volume: ambient ~0.0046 RMS, speech ~0.0107 RMS. The old fixed 0.01+
            // threshold dropped every segment, so no subtitle was ever produced.
            var vad = new VadSegmenter
            {
                SilenceMs = 300,
                Threshold = VadSegmenter.ThresholdForSensitivity("high")
            };
            var output = new List<short[]>();
            vad.Push(Silence(600, amp: 150), output);
            vad.Push(Tone(800, amplitude: 350), output);
            vad.Push(Silence(700, amp: 150), output);
            Assert.AreEqual(1, output.Count);
            Assert.IsTrue(output[0].Length > VadSegmenter.SampleRate / 2);
        }

        [TestMethod]
        public void TryGetActiveSegment_ReturnsSnapshotWhileSpeaking()
        {
            var vad = new VadSegmenter { SilenceMs = 300 };
            var output = new List<AudioSegmentSpan>();
            vad.Push(Silence(200, amp: 100), output);
            Assert.IsFalse(vad.TryGetActiveSegment(out _, out _));
            vad.Push(Tone(600, amplitude: 3000), output);
            Assert.IsTrue(vad.TryGetActiveSegment(out var snapshot, out var startSample));
            Assert.IsTrue(snapshot.Length >= VadSegmenter.SampleRate / 2);
            Assert.AreEqual(3200, startSample);
            vad.Push(Silence(700, amp: 100), output);
            Assert.IsFalse(vad.TryGetActiveSegment(out _, out _));
        }

        [TestMethod]
        public void SensitivityThresholds_AreOrdered()
        {
            Assert.IsTrue(VadSegmenter.ThresholdForSensitivity("low") > VadSegmenter.ThresholdForSensitivity("normal"));
            Assert.IsTrue(VadSegmenter.ThresholdForSensitivity("normal") > VadSegmenter.ThresholdForSensitivity("high"));
            Assert.AreEqual(0.0012, VadSegmenter.ThresholdForSensitivity(null));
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

        [TestMethod]
        public void ResolveSourceLanguage_DetectsScriptsAndLatinLanguagesWithoutAssumingEnglish()
        {
            Assert.AreEqual("ja", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "こんにちは世界"));
            Assert.AreEqual("ko", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "안녕하세요"));
            Assert.AreEqual("ru", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "Привет мир"));
            Assert.AreEqual("ar", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "مرحبا بالعالم"));
            Assert.AreEqual("th", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "สวัสดีชาวโลก"));
            Assert.AreEqual("zh", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "今天天气不错"));
            Assert.AreEqual("en", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "Hello, how are you?"));
            Assert.AreEqual("fr", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "Bonjour tout le monde, comment allez-vous ?"));
            Assert.AreEqual("de", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "Guten Morgen, wie geht es dir?"));
            Assert.AreEqual("es", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "Hola, ¿cómo estás? Gracias"));
            Assert.AreEqual("auto", RealtimeSubtitleCoordinator.ResolveSourceLanguage("", "xyzzy plugh"));
            Assert.AreEqual("fr", RealtimeSubtitleCoordinator.ResolveSourceLanguage("en", "Bonjour tout le monde, comment allez-vous ?"));
        }

        [TestMethod]
        public void ResolveSourceLanguage_CorrectsAsrTagsThatContradictTranscriptScript()
        {
            // English tagged as Chinese/Cantonese/Japanese must not be skipped as same-language.
            Assert.AreEqual("en", RealtimeSubtitleCoordinator.ResolveSourceLanguage("zh", "Hello, how are you?"));
            Assert.AreEqual("en", RealtimeSubtitleCoordinator.ResolveSourceLanguage("yue", "The Sudanese army and paramilitary forces have clashed."));
            Assert.AreEqual("en", RealtimeSubtitleCoordinator.ResolveSourceLanguage("ja", "Breaking news from Beijing."));
            Assert.AreEqual("auto", RealtimeSubtitleCoordinator.ResolveSourceLanguage("zh", "xyzzy plugh"));
            // Chinese/Japanese/Korean tagged as English is corrected from the script.
            Assert.AreEqual("zh", RealtimeSubtitleCoordinator.ResolveSourceLanguage("en", "今天天气不错"));
            Assert.AreEqual("ja", RealtimeSubtitleCoordinator.ResolveSourceLanguage("en", "こんにちは世界"));
            Assert.AreEqual("ko", RealtimeSubtitleCoordinator.ResolveSourceLanguage("en", "안녕하세요"));
            Assert.AreEqual("zh", RealtimeSubtitleCoordinator.ResolveSourceLanguage("ja", "不。"));
            // Matching tags stay intact.
            Assert.AreEqual("zh", RealtimeSubtitleCoordinator.ResolveSourceLanguage("zh", "今天天气不错"));
            Assert.AreEqual("en", RealtimeSubtitleCoordinator.ResolveSourceLanguage("en", "Hello, how are you?"));
        }
    }

    [TestClass]
    public class TranslationQualityTests
    {
        [TestMethod]
        public void OutputValidator_FlagsEchoedSentences()
        {
            var req = new TranslationRequest { Text = "Hello world, how are you?", SourceLanguage = "en", TargetLanguage = "zh-Hans" };
            Assert.IsTrue(TranslationOutputValidator.IsUntranslated(req, "Hello world, how are you?"));
            Assert.IsTrue(TranslationOutputValidator.IsUntranslated(req, "hello world how are you"));
            Assert.IsFalse(TranslationOutputValidator.IsUntranslated(req, "你好世界，你好吗？"));
        }

        [TestMethod]
        public void OutputValidator_AllowsShortNamesAcronymsAndNumbers()
        {
            var ok = new TranslationRequest { Text = "OK", TargetLanguage = "zh-Hans" };
            Assert.IsFalse(TranslationOutputValidator.IsUntranslated(ok, "OK"));
            var iphone = new TranslationRequest { Text = "iPhone 15", TargetLanguage = "zh-Hans" };
            Assert.IsFalse(TranslationOutputValidator.IsUntranslated(iphone, "iPhone 15"));
            var chinese = new TranslationRequest { Text = "今天天气不错。", TargetLanguage = "en" };
            Assert.IsTrue(TranslationOutputValidator.IsUntranslated(chinese, "今天天气不错。"));
            var withDigit = new TranslationRequest { Text = "I have 2 apples", TargetLanguage = "zh-Hans" };
            Assert.IsTrue(TranslationOutputValidator.IsUntranslated(withDigit, "I have 2 apples"));
            var chineseWithDigit = new TranslationRequest { Text = "今天有2个苹果", TargetLanguage = "en" };
            Assert.IsTrue(TranslationOutputValidator.IsUntranslated(chineseWithDigit, "今天有2个苹果"));
        }

        [TestMethod]
        public void PromptBuilder_KeepsUserPromptPureAndSetsLanguages()
        {
            var system = TranslationPromptBuilder.BuildSystemPrompt("zh-Hans", "", "en");
            StringAssert.Contains(system, "Simplified Chinese");
            StringAssert.Contains(system, "English");
            StringAssert.Contains(system, "Never copy");
            Assert.AreEqual("Hello world", TranslationPromptBuilder.BuildUserPrompt("Hello world", "en"));
        }

        [TestMethod]
        public void PromptBuilder_InjectsGlossaryAndContext()
        {
            var system = TranslationPromptBuilder.BuildSystemPrompt(
                "zh-Hans", "", "en", "OpenAI = OpenAI\nFermi = 费米", "Hello world. => 你好世界。");
            StringAssert.Contains(system, "Glossary");
            StringAssert.Contains(system, "Fermi = 费米");
            StringAssert.Contains(system, "Recent sentences for context");
            StringAssert.Contains(system, "Hello world. => 你好世界。");
        }

        [TestMethod]
        public void StreamDelta_ExtractsStringAndArrayContent()
        {
            Assert.AreEqual("你好", OpenAiCompatibleTranslationService.ExtractStreamDelta(
                "{\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}"));
            Assert.AreEqual("世界", OpenAiCompatibleTranslationService.ExtractStreamDelta(
                "{\"choices\":[{\"delta\":{\"content\":[{\"text\":\"世界\"}]}}]}"));
            Assert.AreEqual("", OpenAiCompatibleTranslationService.ExtractStreamDelta("[DONE]"));
        }

        [TestMethod]
        public void SpeechEventTag_DistinguishesSpeechFromMusic()
        {
            Assert.AreEqual("Speech", OfflineSpeechRecognizer.ExtractEvent("<|en|><|NEUTRAL|><|Speech|><|woitn|> hello"));
            Assert.AreEqual("BGM", OfflineSpeechRecognizer.ExtractEvent("<|zh|><|NEUTRAL|><|BGM|><|woitn|> music"));
            Assert.AreEqual("", OfflineSpeechRecognizer.ExtractEvent("plain text"));
            Assert.IsTrue(new SpeechRecognitionDetail { Text = "hello", Event = "Speech" }.IsSpeechEvent);
            Assert.IsTrue(new SpeechRecognitionDetail { Text = "hello" }.IsSpeechEvent);
            Assert.IsFalse(new SpeechRecognitionDetail { Text = "music", Event = "BGM" }.IsSpeechEvent);
        }

        [TestMethod]
        public void CleanTranslationOutput_StripsFencesLabelsAndQuotes()
        {
            Assert.AreEqual("Hello", OpenAiCompatibleTranslationService.CleanTranslationOutput("```\n译文：Hello\n```"));
            Assert.AreEqual("Hello", OpenAiCompatibleTranslationService.CleanTranslationOutput("\"Hello\""));
            Assert.AreEqual("Hello", OpenAiCompatibleTranslationService.CleanTranslationOutput("Translation: Hello"));
        }

        [TestMethod]
        public void ParseModelList_HandlesOpenAiGeminiAndCloudflareShapes()
        {
            var openAi = OpenAiCompatibleTranslationService.ParseModelList(
                "{\"data\":[{\"id\":\"gpt-4o-mini\"},{\"id\":\"glm-4-flash\"}]}");
            CollectionAssert.AreEqual(new[] { "gpt-4o-mini", "glm-4-flash" }, openAi);
            var gemini = OpenAiCompatibleTranslationService.ParseModelList(
                "{\"models\":[{\"name\":\"models/gemini-2.0-flash-lite\"}]}");
            CollectionAssert.AreEqual(new[] { "gemini-2.0-flash-lite" }, gemini);
            var cloudflare = OpenAiCompatibleTranslationService.ParseModelList(
                "{\"success\":true,\"result\":[{\"name\":\"@cf/meta/llama-3-8b-instruct\"}]}");
            CollectionAssert.AreEqual(new[] { "@cf/meta/llama-3-8b-instruct" }, cloudflare);
        }

        [TestMethod]
        public void ParseModelList_FiltersNonChatCatalogueEntries()
        {
            var body = "{\"data\":[" +
                "{\"id\":\"deepseek-v4.1-flash-free\",\"type\":\"chat\",\"api\":{\"chat-completions\":{\"base_url\":\"x\"}}}," +
                "{\"id\":\"image-model\",\"type\":\"image\"}," +
                "{\"id\":\"decision-model\",\"type\":\"decision\"}," +
                "{\"id\":\"anthropic-only\",\"api\":{\"messages\":{}}}]}";
            var models = OpenAiCompatibleTranslationService.ParseModelList(body);
            CollectionAssert.AreEqual(new[] { "deepseek-v4.1-flash-free" }, models);
        }

        [TestMethod]
        public void ExtractContent_DoesNotReturnReasoningOnlyOutput()
        {
            Assert.AreEqual("", OpenAiCompatibleTranslationService.ExtractContent(
                "{\"choices\":[{\"message\":{\"content\":\"\",\"reasoning_content\":\"thinking...\"}}]}"));
            Assert.AreEqual("你好", OpenAiCompatibleTranslationService.ExtractContent(
                "{\"choices\":[{\"message\":{\"content\":\"你好\"}}]}"));
        }
    }

    [TestClass]
    public class TranslationRouterQualityTests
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
                    new() { Id = "p1", Name = "Echo", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "http://one", Model = "m1" },
                    new() { Id = "p2", Name = "Good", Kind = TranslationProviderKind.MyMemory, Enabled = true }
                }
            };
            cfg.Normalize();
            return cfg;
        }

        [TestMethod]
        public async Task EchoingProvider_FallsBackToNextProvider()
        {
            var fake = new FakeTranslationService();
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            fake.Handler = (req, p) => p.Id == "p1"
                ? TranslationResult.Ok(req.Text, p.Id, p.Name, 2)
                : TranslationResult.Ok("你好世界", p.Id, p.Name, 3);

            var result = await router.TranslateAsync(TwoProviders(),
                new TranslationRequest { Text = "Hello world", SourceLanguage = "en", TargetLanguage = "zh-Hans" });

            Assert.IsTrue(result.Success);
            Assert.AreEqual("p2", result.ProviderId);
            Assert.AreEqual("你好世界", result.Text);
        }

        [TestMethod]
        public async Task AllProvidersEchoing_ReturnsUntranslatedWithoutCooldown()
        {
            var fake = new FakeTranslationService
            {
                Handler = (req, p) => TranslationResult.Ok(req.Text, p.Id, p.Name, 2)
            };
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var cfg = TwoProviders();
            var request = new TranslationRequest { Text = "Hello world", SourceLanguage = "en", TargetLanguage = "zh-Hans" };

            var first = await router.TranslateAsync(cfg, request);
            Assert.IsFalse(first.Success);
            Assert.AreEqual(TranslationErrorKind.Untranslated, first.ErrorKind);
            Assert.AreEqual(2, fake.Calls);

            var second = await router.TranslateAsync(cfg, new TranslationRequest { Text = "Another sentence", SourceLanguage = "en", TargetLanguage = "zh-Hans" });
            Assert.IsFalse(second.Success);
            Assert.AreEqual(4, fake.Calls, "Echoed text must not put providers into a long cooldown.");
        }
    }

    [TestClass]
    public class SubtitleTextSegmentationTests
    {
        [TestMethod]
        public void NormalizeTranscript_RemovesSpacesBetweenCjkCharacters()
        {
            Assert.AreEqual("你好世界。", SubtitleTextSegmenter.NormalizeTranscript(" 你 好 世 界 。 "));
            Assert.AreEqual("hello world", SubtitleTextSegmenter.NormalizeTranscript("hello   world"));
        }

        [TestMethod]
        public void SplitSentences_SplitsStrongPunctuationAndMergesFiller()
        {
            var sentences = SubtitleTextSegmenter.SplitSentences("嗯。今天天气不错！我们去公园吧？");
            Assert.AreEqual(2, sentences.Count);
            Assert.AreEqual("嗯。今天天气不错！", sentences[0]);
            Assert.AreEqual("我们去公园吧？", sentences[1]);
        }

        [TestMethod]
        public void SplitSentences_KeepsDecimalsAndAbbreviationsTogether()
        {
            var sentences = SubtitleTextSegmenter.SplitSentences("Version 3.14 is out. Dr. Smith agrees.");
            Assert.AreEqual(2, sentences.Count);
            Assert.AreEqual("Version 3.14 is out.", sentences[0]);
            Assert.AreEqual("Dr. Smith agrees.", sentences[1]);
        }

        [TestMethod]
        public void SplitSentences_BreaksLongSentenceAtSoftPunctuation()
        {
            var text = "今天天气非常不错，我们打算一起去公园散步，顺便买点水果和零食，然后晚上回家做饭吃，最后一起看电影。";
            var sentences = SubtitleTextSegmenter.SplitSentences(text);
            Assert.IsTrue(sentences.Count >= 2);
            Assert.IsTrue(sentences.All(s => SubtitleTextSegmenter.Weight(s) <= SubtitleTextSegmenter.MaxSentenceWeight));
        }

        [TestMethod]
        public void SplitSentences_HardSplitsLongUnpunctuatedChinese()
        {
            var text = "今天我们来聊一聊新版本更新之后字幕在屏幕上渲染方式的变化尤其是当说话人一直不停地讲话并且没有任何停顿的时候整句话会变得越来越长最终超过两行能够容纳的长度";
            var sentences = SubtitleTextSegmenter.SplitSentences(text);
            Assert.IsTrue(sentences.Count >= 2);
            Assert.IsTrue(sentences.All(s => SubtitleTextSegmenter.Weight(s) <= SubtitleTextSegmenter.MaxSentenceWeight));
            Assert.AreEqual(text, string.Concat(sentences), "Hard splitting must not drop characters.");
        }

        [TestMethod]
        public void SplitSentences_HardSplitsLongUnpunctuatedEnglishAtWordBoundaries()
        {
            var text = "so today we are going to talk about how the new update changes the way subtitles are rendered on screen when the speaker keeps talking without any pause and the sentence keeps growing";
            var sentences = SubtitleTextSegmenter.SplitSentences(text);
            Assert.IsTrue(sentences.Count >= 2);
            Assert.IsTrue(sentences.All(s => SubtitleTextSegmenter.Weight(s) <= SubtitleTextSegmenter.MaxSentenceWeight));
            Assert.AreEqual(text, string.Join(" ", sentences), "Words must stay whole and none may be dropped.");
        }

        [TestMethod]
        public void JoinSegments_JoinsCjkWithoutSpacesAndLatinWithSpaces()
        {
            Assert.AreEqual("你好世界", SubtitleTextSegmenter.JoinSegments(new[] { "你好", "世界" }));
            Assert.AreEqual("hello world", SubtitleTextSegmenter.JoinSegments(new[] { "hello", "world" }));
            Assert.AreEqual("你好。Hello", SubtitleTextSegmenter.JoinSegments(new[] { "你好。", "Hello" }));
        }

        [TestMethod]
        public async Task Coordinator_PublishesOneCardPerSentenceInOrder()
        {
            var fake = new FakeTextService((req, p) =>
                TranslationResult.Ok(req.Text.Contains("Hello") ? "你好世界。" : "你好吗？", p.Id, p.Name, 2));
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var cards = await coordinator.ProcessSegmentCardsAsync("Hello world. How are you?", "en",
                CoordinatorConfig());

            Assert.AreEqual(2, cards.Count);
            Assert.AreEqual("Hello world.", cards[0].OriginalText);
            Assert.AreEqual("你好世界。", cards[0].TranslatedText);
            Assert.AreEqual("How are you?", cards[1].OriginalText);
            Assert.AreEqual("你好吗？", cards[1].TranslatedText);
            Assert.IsTrue(cards[0].Sequence < cards[1].Sequence);
        }

        [TestMethod]
        public async Task Coordinator_FallbackSequenceRemainsMonotonic()
        {
            var fake = new FakeTextService((_, _) => TranslationResult.Fail(TranslationErrorKind.Network, "offline"));
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var cfg = CoordinatorConfig();

            var same = await coordinator.ProcessSegmentAsync("你好世界", "zh", cfg);
            var fallback = await coordinator.ProcessSegmentAsync("hello", "en", cfg);
            Assert.IsNotNull(same);
            Assert.IsNotNull(fallback);
            Assert.IsTrue(fallback!.Sequence > same!.Sequence,
                "Fallback cards must share the instance sequence counter or the window drops them.");
        }

        [TestMethod]
        public async Task Coordinator_PassesPreviousTranslationAsContext()
        {
            var requests = new List<TranslationRequest>();
            var fake = new FakeTextService((req, p) =>
            {
                requests.Add(req);
                return TranslationResult.Ok("译文" + requests.Count, p.Id, p.Name, 2);
            });
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var cfg = CoordinatorConfig();
            cfg.Glossary = "Fermi = 费米";
            await coordinator.ProcessSegmentCardsAsync("Hello world.", "en", cfg);
            await coordinator.ProcessSegmentCardsAsync("How are you?", "en", cfg);

            Assert.AreEqual(2, requests.Count);
            Assert.AreEqual("Fermi = 费米", requests[0].Glossary);
            Assert.AreEqual("", requests[0].Context);
            StringAssert.Contains(requests[1].Context, "Hello world. => 译文1");
            Assert.AreEqual("Fermi = 费米", requests[1].Glossary);
        }

        [TestMethod]
        public async Task Coordinator_StreamingDeltaEmitsTranslationPreview()
        {
            var fake = new FakeTextService(
                (req, p) => TranslationResult.Ok("你好世界。", p.Id, p.Name, 2),
                async (req, p, onChunk) =>
                {
                    await onChunk("你");
                    Thread.Sleep(110);
                    await onChunk("你好");
                    return TranslationResult.Ok("你好世界。", p.Id, p.Name, 2);
                });
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var previews = new List<SubtitleDisplay>();
            coordinator.SubtitlePreviewReady += d => previews.Add(d);
            var cfg = CoordinatorConfig();
            cfg.BatchWindowMs = 0;
            coordinator.UpdateConfig(cfg);
            coordinator.StartSession();
            var tcs = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
            coordinator.SubtitleReady += d => tcs.TrySetResult(d);
            coordinator.Submit(new SpeechSegmentResult { Text = "Hello world.", DetectedLanguage = "en", SegmentId = 7 });
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            coordinator.StopSession();

            Assert.IsTrue(previews.Any(p => p.IsPreview && p.SegmentId == 7 && p.TranslatedText == "你"));
            Assert.IsTrue(previews.Any(p => p.IsPreview && p.SegmentId == 7 && p.TranslatedText == "你好"));
        }

        [TestMethod]
        public void Coordinator_SubmitPartialEmitsPreviewWithSegmentId()
        {
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => new FakeTextService((_, _) => TranslationResult.Fail(TranslationErrorKind.Network, "offline")));
            var coordinator = new RealtimeSubtitleCoordinator(router);
            coordinator.UpdateConfig(CoordinatorConfig());
            coordinator.StartSession();
            var partials = new List<SubtitleDisplay>();
            coordinator.SubtitlePartialReady += d => partials.Add(d);

            coordinator.SubmitPartial(new SpeechSegmentResult { Text = "hello wonderful", SegmentId = 1200, IsPartial = true });

            Assert.AreEqual(1, partials.Count);
            Assert.IsTrue(partials[0].IsPreview);
            Assert.AreEqual(1200, partials[0].SegmentId);
            Assert.AreEqual("hello wonderful", partials[0].OriginalText);
            coordinator.StopSession();
        }

        [TestMethod]
        public async Task Coordinator_FinalCardCarriesSegmentIdAndDropsLatePartials()
        {
            var fake = new FakeTextService((req, p) => TranslationResult.Ok("你好世界。", p.Id, p.Name, 2));
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => fake);
            var coordinator = new RealtimeSubtitleCoordinator(router);
            var cfg = CoordinatorConfig();
            cfg.BatchWindowMs = 0;
            coordinator.UpdateConfig(cfg);
            coordinator.StartSession();
            var tcs = new TaskCompletionSource<SubtitleDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
            coordinator.SubtitleReady += d => tcs.TrySetResult(d);
            var latePartials = 0;
            coordinator.SubtitlePartialReady += _ => latePartials++;

            coordinator.Submit(new SpeechSegmentResult { Text = "Hello world.", DetectedLanguage = "en", SegmentId = 42 });
            var card = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(42, card.SegmentId);

            coordinator.SubmitPartial(new SpeechSegmentResult { Text = "Hello", SegmentId = 42, IsPartial = true });
            Assert.AreEqual(0, latePartials, "A partial older than the finalized segment must be ignored.");
            coordinator.StopSession();
        }

        private sealed class FakeTextService : ITranslationService
        {
            private readonly Func<TranslationRequest, TranslationProviderConfig, TranslationResult> _handler;
            private readonly Func<TranslationRequest, TranslationProviderConfig, Func<string, Task>, Task<TranslationResult>>? _streamHandler;
            public FakeTextService(
                Func<TranslationRequest, TranslationProviderConfig, TranslationResult> handler,
                Func<TranslationRequest, TranslationProviderConfig, Func<string, Task>, Task<TranslationResult>>? streamHandler = null)
            {
                _handler = handler;
                _streamHandler = streamHandler;
            }
            public Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult(_handler(request, config));
            public Task<TranslationResult> TranslateStreamAsync(TranslationRequest request, TranslationProviderConfig config, Func<string, Task> onChunk, CancellationToken cancellationToken)
                => _streamHandler != null
                    ? _streamHandler(request, config, onChunk)
                    : TranslateAsync(request, config, cancellationToken);
            public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        private static RealtimeTranslationConfig CoordinatorConfig()
        {
            var cfg = new RealtimeTranslationConfig
            {
                SourceLanguage = "auto",
                TargetLanguage = "zh-Hans",
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "p1", Name = "Fake", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "http://x", Model = "m" }
                }
            };
            cfg.Normalize();
            return cfg;
        }
    }

    [TestClass]
    public class VadPauseSplitTests
    {
        private static short[] Signal(int toneMs, int silenceMs)
        {
            var toneSamples = toneMs * VadSegmenter.SampleRate / 1000;
            var silenceSamples = silenceMs * VadSegmenter.SampleRate / 1000;
            var data = new short[toneSamples + silenceSamples];
            for (var i = 0; i < toneSamples; i++)
                data[i] = (short)((i % 2 == 0) ? 3000 : -3000);
            return data;
        }

        [TestMethod]
        public void MaxLength_SplitsAtQuietPauseAndKeepsAllAudio()
        {
            var vad = new VadSegmenter { MaxSeconds = 2, SilenceMs = 2000 };
            var output = new List<short[]>();
            var first = Signal(1200, 0);
            var pause = new short[VadSegmenter.SampleRate * 140 / 1000];
            var second = Signal(1200, 0);
            var all = first.Concat(pause).Concat(second).ToArray();

            // Feed in 40 ms chunks like the capture callback.
            var chunk = VadSegmenter.SampleRate * 40 / 1000;
            for (var offset = 0; offset < all.Length; offset += chunk)
            {
                var count = Math.Min(chunk, all.Length - offset);
                var part = new short[count];
                Array.Copy(all, offset, part, 0, count);
                vad.Push(part, output);
            }
            vad.Flush(output);

            Assert.AreEqual(2, output.Count);
            var firstMs = output[0].Length * 1000.0 / VadSegmenter.SampleRate;
            Assert.IsTrue(firstMs >= 1000 && firstMs <= 1500, $"First segment should end at the pause, got {firstMs:0} ms.");
            var totalMs = output.Sum(s => s.Length) * 1000.0 / VadSegmenter.SampleRate;
            Assert.IsTrue(totalMs >= 2400 && totalMs <= 2620, $"Audio was lost across split: {totalMs:0} ms.");
            Assert.IsTrue(output.All(s => s.Length <= VadSegmenter.SampleRate * 2));
        }
    }

    [TestClass]
    public class SubtitleLineBreakerTests
    {
        private static double Measure(string text) => text.Length * 10.0;

        [TestMethod]
        public void Wrap_KeepsLatinWordsIntactAndBalanced()
        {
            var lines = SubtitleLineBreaker.WrapAll("hello wonderful world", 150, Measure);
            Assert.AreEqual(2, lines.Count);
            Assert.IsTrue(lines.All(l => Measure(l) <= 150));
            Assert.AreEqual("hello wonderful world", string.Join(" ", lines));
            Assert.IsTrue(lines.Any(l => l.Contains("wonderful")), "A word must never be split.");
        }

        [TestMethod]
        public void Wrap_NeverStartsWithCjkClosingPunctuation()
        {
            var lines = SubtitleLineBreaker.WrapAll("你好，世界。今天天气不错！", 60, Measure);
            Assert.IsTrue(lines.Count >= 1);
            foreach (var line in lines)
                Assert.IsFalse(line.StartsWith("，") || line.StartsWith("。") || line.StartsWith("！"), line);
        }

        [TestMethod]
        public void Wrap_KeepsEveryCharacterWithoutEllipsis()
        {
            var lines = SubtitleLineBreaker.WrapAll("one two three four five six seven", 60, Measure);
            Assert.IsTrue(lines.Count > 2, "Long text must wrap to as many lines as needed.");
            Assert.IsTrue(lines.All(l => Measure(l) <= 60));
            Assert.IsFalse(lines.Any(l => l.EndsWith("…")), "Wrapping must not trim text.");
            Assert.AreEqual("one two three four five six seven", string.Join(" ", lines));
        }

        [TestMethod]
        public void Paginate_SplitsLinesIntoPagesOfMaxLines()
        {
            var lines = new[] { "l1", "l2", "l3", "l4", "l5" };
            var pages = SubtitleLineBreaker.Paginate(lines, 2);
            Assert.AreEqual(3, pages.Count);
            Assert.AreEqual(2, pages[0].Count);
            Assert.AreEqual(2, pages[1].Count);
            Assert.AreEqual(1, pages[2].Count);
            Assert.AreEqual("l5", pages[2][0]);
            Assert.AreEqual(0, SubtitleLineBreaker.Paginate(Array.Empty<string>(), 2).Count);
        }
    }

    [TestClass]
    public class SettingsRealtimeModelDiscoveryTests
    {
        private sealed class FakeModelService : ITranslationService
        {
            public IReadOnlyList<string> Models { get; set; } = Array.Empty<string>();
            public Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult(TranslationResult.Ok("ok", config.Id, config.Name, 1));
            public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult(Models);
        }

        [TestMethod]
        public void SelectedModel_RoundTripsThroughSaveAndReload()
        {
            var cfg = new RealtimeTranslationConfig
            {
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "d1", PresetId = "deepseek", Name = "DeepSeek", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "https://api.deepseek.com", Model = "deepseek-flash" }
                }
            };
            cfg.Normalize();
            var vm = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel();
            vm.LoadFrom(cfg);
            vm.SelectedProvider!.Model = "deepseek-chat";

            var saved = vm.BuildSaveConfig();
            Assert.AreEqual("deepseek-chat", saved.Providers[0].Model);

            var reloaded = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel();
            reloaded.LoadFrom(saved);
            Assert.AreEqual("deepseek-chat", reloaded.SelectedProvider!.Model);
        }

        [TestMethod]
        public async Task ModelCache_PersistsAcrossRestartAndSurvivesFetchFailure()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srcbox-models-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            var cachePath = System.IO.Path.Combine(dir, TranslationModelCacheStore.FileName);
            try
            {
                var service = new MutableModelService { Models = new[] { "model-a", "model-b" } };
                var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false), factory: _ => service);
                var cfg = new RealtimeTranslationConfig
                {
                    Providers = new List<TranslationProviderConfig>
                    {
                        new() { Id = "p1", Name = "P", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "https://example.test/v1", Model = "model-a" }
                    }
                };
                cfg.Normalize();
                var first = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel(router, new TranslationModelCacheStore(cachePath));
                first.LoadFrom(cfg);
                await first.DiscoverModelsAsync();
                Assert.AreEqual(1, service.ListCalls);
                CollectionAssert.AreEquivalent(new[] { "model-a", "model-b" }, first.Models.ToList());
                Assert.IsTrue(System.IO.File.Exists(cachePath));

                // Simulated app restart: fresh VM/store loads the saved list without calling the API.
                var restarted = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel(router, new TranslationModelCacheStore(cachePath));
                restarted.LoadFrom(cfg);
                CollectionAssert.AreEquivalent(new[] { "model-a", "model-b" }, restarted.Models.ToList());
                Assert.AreEqual(1, service.ListCalls, "Opening the settings page must not request the API again.");

                // Explicit refresh overwrites the saved list.
                service.Models = new[] { "model-c" };
                await restarted.DiscoverModelsAsync();
                Assert.AreEqual(2, service.ListCalls);
                CollectionAssert.AreEqual(new[] { "model-c" }, restarted.Models.ToList());
                Assert.AreEqual("model-c", new TranslationModelCacheStore(cachePath).Get(
                    TranslationModelCacheStore.BuildKey("p1", "https://example.test/v1", AiApiFormat.OpenAiChat, TranslationProviderKind.OpenAiCompatible)).Single());

                // Failed refresh keeps the cached list intact.
                service.Fail = true;
                await restarted.DiscoverModelsAsync();
                Assert.AreEqual(3, service.ListCalls);
                CollectionAssert.AreEqual(new[] { "model-c" }, restarted.Models.ToList());
                var reloaded = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel(router, new TranslationModelCacheStore(cachePath));
                reloaded.LoadFrom(cfg);
                CollectionAssert.AreEqual(new[] { "model-c" }, reloaded.Models.ToList());
            }
            finally
            {
                try { System.IO.Directory.Delete(dir, true); } catch { }
            }
        }

        private sealed class MutableModelService : ITranslationService
        {
            public IReadOnlyList<string> Models { get; set; } = Array.Empty<string>();
            public bool Fail { get; set; }
            public int ListCalls { get; private set; }
            public Task<TranslationResult> TranslateAsync(TranslationRequest request, TranslationProviderConfig config, CancellationToken cancellationToken)
                => Task.FromResult(TranslationResult.Ok("ok", config.Id, config.Name, 1));
            public Task<IReadOnlyList<string>> ListModelsAsync(TranslationProviderConfig config, CancellationToken cancellationToken)
            {
                ListCalls++;
                if (Fail) throw new InvalidOperationException("network down");
                return Task.FromResult(Models);
            }
        }

        [TestMethod]
        public async Task DiscoverModels_OnlyFreeFilterHidesNonFreeModels()
        {
            var fake = new FakeModelService { Models = new[] { "glm-4-plus", "glm-4.7-flash-free", "openrouter/free", "model:0" } };
            var usage = new TranslationUsageStore(persist: false);
            var router = new TranslationRouter(usage: usage, factory: _ => fake);
            var vm = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel(router);
            var cfg = new RealtimeTranslationConfig
            {
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "p1", Name = "Zhipu", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "https://open.bigmodel.cn/api/paas/v4", Model = "glm-4-plus" }
                }
            };
            cfg.Normalize();
            vm.LoadFrom(cfg);

            Assert.IsFalse(vm.OnlyFreeModels);
            await vm.DiscoverModelsAsync();
            Assert.AreEqual(4, vm.Models.Count);
            Assert.IsTrue(vm.Models.Contains("glm-4-plus"));

            vm.OnlyFreeModels = true;
            CollectionAssert.AreEquivalent(
                new[] { "glm-4.7-flash-free", "openrouter/free", "model:0" },
                vm.Models.ToList());
            Assert.AreEqual("glm-4-plus", vm.SelectedProvider!.Model);
        }

        [TestMethod]
        public async Task DiscoverModels_OnlyFreeFilterShowsEmptyStateWhenNoFreeModels()
        {
            var fake = new FakeModelService { Models = new[] { "glm-4-plus", "qwen-max" } };
            var usage = new TranslationUsageStore(persist: false);
            var router = new TranslationRouter(usage: usage, factory: _ => fake);
            var vm = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel(router);
            var cfg = new RealtimeTranslationConfig
            {
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "p1", Name = "Zhipu", Kind = TranslationProviderKind.OpenAiCompatible, Enabled = true, BaseUrl = "https://open.bigmodel.cn/api/paas/v4", Model = "glm-4-plus" }
                }
            };
            cfg.Normalize();
            vm.LoadFrom(cfg);

            vm.OnlyFreeModels = true;
            await vm.DiscoverModelsAsync();
            Assert.AreEqual(0, vm.Models.Count);
            Assert.IsFalse(string.IsNullOrWhiteSpace(vm.ModelStatus));
            Assert.AreEqual("glm-4-plus", vm.SelectedProvider!.Model);
        }

        [TestMethod]
        public void SettingsViewModel_RoundTripsIndependentOriginalStyle()
        {
            var router = new TranslationRouter(usage: new TranslationUsageStore(persist: false));
            var vm = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel(router);
            var cfg = new RealtimeTranslationConfig
            {
                Style = new SubtitleStyleConfig
                {
                    OriginalFontFamily = "Arial",
                    OriginalFontWeight = "Bold",
                    OriginalItalic = true,
                    OriginalOutlineColor = "#112233",
                    OriginalOutlineThickness = 1.5,
                    OriginalBackgroundEnabled = true,
                    OriginalBackgroundColor = "#445566",
                    OriginalBackgroundOpacity = 0.5,
                    OriginalBackgroundCornerRadius = 8,
                    OriginalBackgroundPaddingHorizontal = 10,
                    OriginalBackgroundPaddingVertical = 4,
                    OriginalGap = 12,
                    LineSpacing = 1.4,
                    OriginalLineSpacing = 1.2
                }
            };
            cfg.Normalize();
            vm.LoadFrom(cfg);

            Assert.AreEqual("Arial", vm.OriginalFontFamilyName);
            Assert.AreEqual(2, vm.OriginalFontWeightIndex);
            Assert.IsTrue(vm.OriginalItalic);
            Assert.IsTrue(vm.OriginalBackgroundEnabled);
            Assert.AreEqual(12, vm.OriginalGap);
            Assert.AreEqual(1.4, vm.LineSpacing);

            var saved = vm.BuildSaveConfig().Style;
            Assert.AreEqual("Arial", saved.OriginalFontFamily);
            Assert.AreEqual("Bold", saved.OriginalFontWeight);
            Assert.IsTrue(saved.OriginalItalic);
            Assert.AreEqual("#112233", saved.OriginalOutlineColor);
            Assert.AreEqual(1.5, saved.OriginalOutlineThickness);
            Assert.IsTrue(saved.OriginalBackgroundEnabled);
            Assert.AreEqual("#445566", saved.OriginalBackgroundColor);
            Assert.AreEqual(0.5, saved.OriginalBackgroundOpacity);
            Assert.AreEqual(8, saved.OriginalBackgroundCornerRadius);
            Assert.AreEqual(10, saved.OriginalBackgroundPaddingHorizontal);
            Assert.AreEqual(4, saved.OriginalBackgroundPaddingVertical);
            Assert.AreEqual(12, saved.OriginalGap);
            Assert.AreEqual(1.4, saved.LineSpacing);
            Assert.AreEqual(1.2, saved.OriginalLineSpacing);
        }
    }

    [TestClass]
    public class RealtimeSubtitleTimingTests
    {
        [TestMethod]
        public void IsStale_UsesAudioEndAndThreshold()
        {
            var now = new DateTime(2026, 12, 29, 0, 0, 10, DateTimeKind.Utc);
            Assert.IsFalse(RealtimeSubtitleTiming.IsStale(default(DateTime), now), "Cards without audio timestamps are never stale.");
            Assert.IsFalse(RealtimeSubtitleTiming.IsStale(now.AddSeconds(-3), now));
            Assert.IsTrue(RealtimeSubtitleTiming.IsStale(now.AddSeconds(-5), now));
            Assert.IsFalse(RealtimeSubtitleTiming.IsStale(now.AddSeconds(-5), now, staleThresholdMs: 6000));
        }

        [TestMethod]
        public void LatencyTracker_ComputesPercentilesAndCapsSamples()
        {
            var tracker = new RealtimeSubtitleLatencyTracker();
            var empty = tracker.Snapshot();
            Assert.AreEqual(0, empty.PreviewSamples);
            Assert.AreEqual(0, empty.PreviewP95Ms);

            for (var i = 0; i < 10; i++) tracker.RecordPreview(i * 10);
            var snapshot = tracker.Snapshot();
            Assert.AreEqual(10, snapshot.PreviewSamples);
            Assert.AreEqual(45, snapshot.PreviewP50Ms, 1e-6);
            Assert.AreEqual(85.5, snapshot.PreviewP95Ms, 1e-6);

            for (var i = 0; i < 250; i++) tracker.RecordFinal(100 + i, i);
            snapshot = tracker.Snapshot();
            Assert.AreEqual(RealtimeSubtitleLatencyTracker.MaxSamples, snapshot.FinalSamples);
            Assert.AreEqual(RealtimeSubtitleLatencyTracker.MaxSamples, snapshot.TranslationSamples);
        }

        [TestMethod]
        public void LatencyTracker_IgnoresInvalidValuesAndResets()
        {
            var tracker = new RealtimeSubtitleLatencyTracker();
            tracker.RecordPreview(double.NaN);
            tracker.RecordPreview(double.PositiveInfinity);
            tracker.RecordPreview(-50);
            tracker.RecordFinal(10, -5);

            var snapshot = tracker.Snapshot();
            Assert.AreEqual(1, snapshot.PreviewSamples);
            Assert.AreEqual(0, snapshot.PreviewP50Ms);
            Assert.AreEqual(1, snapshot.FinalSamples);
            Assert.AreEqual(0, snapshot.TranslationP50Ms);

            tracker.Reset();
            snapshot = tracker.Snapshot();
            Assert.AreEqual(0, snapshot.PreviewSamples);
            Assert.AreEqual(0, snapshot.FinalSamples);
        }

        [TestMethod]
        public void ReadingHoldMs_ScalesWithTextAndStaysWithinBounds()
        {
            Assert.AreEqual(RealtimeSubtitleTiming.MinReadingHoldMs, RealtimeSubtitleTiming.ReadingHoldMs(""));
            Assert.AreEqual(1200 + 2 * 45, RealtimeSubtitleTiming.ReadingHoldMs("Hi."));

            var shortHold = RealtimeSubtitleTiming.ReadingHoldMs("Hello world.");
            var longHold = RealtimeSubtitleTiming.ReadingHoldMs(new string('a', 100));
            Assert.IsTrue(longHold > shortHold);
            Assert.IsTrue(shortHold >= RealtimeSubtitleTiming.MinReadingHoldMs
                && shortHold <= RealtimeSubtitleTiming.MaxReadingHoldMs);
            Assert.AreEqual(
                RealtimeSubtitleTiming.MaxReadingHoldMs,
                RealtimeSubtitleTiming.ReadingHoldMs(new string('a', 500)));
            Assert.AreEqual(1200 + 8 * 45, RealtimeSubtitleTiming.ReadingHoldMs("你好世界"));
        }

        [TestMethod]
        public void AllocateSentenceTimes_SplitsContiguouslyByWeight()
        {
            var start = new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);
            var end = start.AddSeconds(6);
            var times = RealtimeSubtitleTiming.AllocateSentenceTimes(new[] { "Hello world.", "你好世界。" }, start, end);

            Assert.AreEqual(2, times.Length);
            Assert.AreEqual(start, times[0].Start);
            Assert.AreEqual(times[0].End, times[1].Start);
            Assert.AreEqual(end, times[1].End);
            Assert.IsTrue(times[0].End > start && times[0].End < end);

            var equal = RealtimeSubtitleTiming.AllocateSentenceTimes(new[] { "aa", "bb" }, start, end);
            Assert.AreEqual(start.AddSeconds(3), equal[0].End);
            Assert.AreEqual(equal[0].End, equal[1].Start);

            var unknown = RealtimeSubtitleTiming.AllocateSentenceTimes(new[] { "aa", "bb" }, default, end);
            Assert.AreEqual(default, unknown[0].Start);
            Assert.AreEqual(default, unknown[1].End);
            Assert.AreEqual(0, RealtimeSubtitleTiming.AllocateSentenceTimes(Array.Empty<string>(), start, end).Length);
        }
    }
}
