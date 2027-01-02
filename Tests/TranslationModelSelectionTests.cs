using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Services.Translation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class TranslationModelSelectionTests
    {
        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-model-select-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [TestMethod]
        public void SavedOpenRouterProvider_SelectingOpenAiModelKeepsPresetEndpointAndList()
        {
            var dir = NewDir();
            try
            {
                var cache = new TranslationModelCacheStore(Path.Combine(dir, TranslationModelCacheStore.FileName));
                var cfg = new RealtimeTranslationConfig
                {
                    Providers = new List<TranslationProviderConfig>
                    {
                        new()
                        {
                            Id = "or1", PresetId = "openrouter-free", Name = "OpenRouter", Kind = TranslationProviderKind.OpenAiCompatible,
                            ApiFormat = AiApiFormat.OpenAiChat, Enabled = true,
                            BaseUrl = "https://openrouter.ai/api/v1", Model = "openrouter/free"
                        }
                    }
                };
                cfg.Normalize();
                cache.Set(TranslationModelCacheStore.BuildKey("or1", "https://openrouter.ai/api/v1", AiApiFormat.OpenAiChat, TranslationProviderKind.OpenAiCompatible),
                    new[] { "openrouter/free", "openai/gpt-oss-20b:free", "anthropic/claude-sonnet-4-5" });

                var vm = new SettingsRealtimeTranslationViewModel(null, cache);
                vm.LoadFrom(cfg);
                var row = vm.SelectedProvider!;
                Assert.AreEqual(3, vm.Models.Count);

                // Selecting an "openai/..." model must not rewrite the aggregator endpoint to api.openai.com,
                // must not clear the loaded model list, and must stay visible as the selected model.
                row.Model = "openai/gpt-oss-20b:free";

                Assert.AreEqual("openai/gpt-oss-20b:free", row.Model);
                Assert.AreEqual("https://openrouter.ai/api/v1", row.BaseUrlOpenAI);
                Assert.AreEqual("https://openrouter.ai/api/v1", row.BaseUrl);
                Assert.AreEqual(AiApiFormat.OpenAiChat, row.ApiFormat);
                CollectionAssert.AreEquivalent(
                    new[] { "openrouter/free", "openai/gpt-oss-20b:free", "anthropic/claude-sonnet-4-5" },
                    vm.Models.ToList(),
                    "selecting a model must not clear the loaded model list");

                var saved = vm.BuildSaveConfig();
                var reloaded = new SettingsRealtimeTranslationViewModel(null, cache);
                reloaded.LoadFrom(saved);
                Assert.AreEqual("openai/gpt-oss-20b:free", reloaded.SelectedProvider!.Model);
                Assert.AreEqual(3, reloaded.Models.Count, "the cached list still matches the unchanged cache key");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [TestMethod]
        public void SavedDeepSeekAnthropicProvider_SwitchingModelKeepsAnthropicFormatAndList()
        {
            var dir = NewDir();
            try
            {
                var cache = new TranslationModelCacheStore(Path.Combine(dir, TranslationModelCacheStore.FileName));
                var cfg = new RealtimeTranslationConfig
                {
                    Providers = new List<TranslationProviderConfig>
                    {
                        new()
                        {
                            Id = "d1", PresetId = "deepseek", Name = "DeepSeek", Kind = TranslationProviderKind.OpenAiCompatible,
                            ApiFormat = AiApiFormat.AnthropicMessages, Enabled = true,
                            BaseUrl = "https://api.deepseek.com/anthropic",
                            BaseUrlAnthropic = "https://api.deepseek.com/anthropic",
                            BaseUrlOpenAI = "https://api.deepseek.com",
                            Model = "deepseek-flash"
                        }
                    }
                };
                cfg.Normalize();
                cache.Set(TranslationModelCacheStore.BuildKey("d1", "https://api.deepseek.com/anthropic", AiApiFormat.AnthropicMessages, TranslationProviderKind.OpenAiCompatible),
                    new[] { "deepseek-flash", "deepseek-chat" });

                var vm = new SettingsRealtimeTranslationViewModel(null, cache);
                vm.LoadFrom(cfg);
                var row = vm.SelectedProvider!;
                Assert.AreEqual(2, vm.Models.Count);
                Assert.AreEqual(AiApiFormat.AnthropicMessages, row.ApiFormat);

                row.Model = "deepseek-chat";

                Assert.AreEqual("deepseek-chat", row.Model);
                Assert.AreEqual(AiApiFormat.AnthropicMessages, row.ApiFormat,
                    "a saved Anthropic-format provider must keep its format when switching within the same family");
                Assert.AreEqual("https://api.deepseek.com/anthropic", row.BaseUrl);
                Assert.AreEqual(2, vm.Models.Count, "the loaded model list survives the model-driven linkage");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [TestMethod]
        public void SavedProvider_ModelListIsNotClearedWhenModelChangeSwitchesEndpoint()
        {
            var dir = NewDir();
            try
            {
                var cache = new TranslationModelCacheStore(Path.Combine(dir, TranslationModelCacheStore.FileName));
                var cfg = new RealtimeTranslationConfig
                {
                    Providers = new List<TranslationProviderConfig>
                    {
                        new()
                        {
                            Id = "d2", PresetId = "deepseek", Name = "DeepSeek", Kind = TranslationProviderKind.OpenAiCompatible,
                            ApiFormat = AiApiFormat.OpenAiChat, Enabled = true,
                            BaseUrl = "https://api.deepseek.com", BaseUrlOpenAI = "https://api.deepseek.com",
                            BaseUrlAnthropic = "https://api.deepseek.com/anthropic", Model = "deepseek-flash"
                        }
                    }
                };
                cfg.Normalize();
                cache.Set(TranslationModelCacheStore.BuildKey("d2", "https://api.deepseek.com", AiApiFormat.OpenAiChat, TranslationProviderKind.OpenAiCompatible),
                    new[] { "deepseek-flash", "claude-sonnet-4-5" });

                var vm = new SettingsRealtimeTranslationViewModel(null, cache);
                vm.LoadFrom(cfg);
                Assert.AreEqual(2, vm.Models.Count);

                // Even when a model family changes the endpoint/format, the loaded list stays so the
                // editable combo box does not reset its text to empty.
                vm.SelectedProvider!.Model = "claude-sonnet-4-5";

                Assert.AreEqual("claude-sonnet-4-5", vm.SelectedProvider.Model);
                Assert.AreEqual(AiApiFormat.AnthropicMessages, vm.SelectedProvider.ApiFormat);
                Assert.AreEqual(2, vm.Models.Count, "model-driven endpoint linkage must not clear the model list");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [TestMethod]
        public void AllPresets_HaveCompleteEndpointsAndPinnedPresetsKeepThemForAnyModel()
        {
            foreach (var preset in TranslationProviderPresets.All)
            {
                if (preset.Kind != TranslationProviderKind.OpenAiCompatible) continue;
                if (preset.PresetId == TranslationProviderPresets.CustomOpenAiPresetId) continue;
                var config = TranslationProviderPresets.CreateConfig(preset.PresetId);
                var row = TranslationProviderRow.FromConfig(config);

                Assert.IsTrue(row.ShowsModel, $"{preset.PresetId} must expose the model selector");
                Assert.IsFalse(string.IsNullOrWhiteSpace(row.BaseUrlOpenAI), $"{preset.PresetId} needs an OpenAI endpoint");
                Assert.IsFalse(string.IsNullOrWhiteSpace(row.BaseUrlAnthropic), $"{preset.PresetId} needs an Anthropic endpoint");
                if (!string.IsNullOrWhiteSpace(preset.DefaultModel))
                    Assert.AreEqual(preset.DefaultModel, row.Model, $"{preset.PresetId} default model");

                if (!preset.PinEndpoint) continue;
                var openAi = row.BaseUrlOpenAI;
                var anthropic = row.BaseUrlAnthropic;
                var format = row.ApiFormat;
                row.Model = "openai/gpt-oss-20b:free";
                Assert.AreEqual(openAi, row.BaseUrlOpenAI, $"{preset.PresetId} must keep its OpenAI endpoint for any model");
                Assert.AreEqual(anthropic, row.BaseUrlAnthropic, $"{preset.PresetId} must keep its Anthropic endpoint for any model");
                Assert.AreEqual(format, row.ApiFormat, $"{preset.PresetId} must keep its format for any model");
            }
        }

        [TestMethod]
        public void SettingsView_SelectingModelShowsInComboAndKeepsPresetEndpoint()
        {
            WpfTestHost.EnsureAppResources();
            WpfTestHost.Invoke(() =>
            {
                if (System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.Resources.MergedDictionaries.Add(
                        new ModernWpf.Controls.XamlControlsResources());
                }
                var view = new LibmpvIptvClient.Controls.RealtimeTranslationSettingsView();
                var cfg = new RealtimeTranslationConfig
                {
                    Providers = new List<TranslationProviderConfig>
                    {
                        new()
                        {
                            Id = "or-ui", PresetId = "openrouter-free", Name = "OpenRouter", Kind = TranslationProviderKind.OpenAiCompatible,
                            ApiFormat = AiApiFormat.OpenAiChat, Enabled = true,
                            BaseUrl = "https://openrouter.ai/api/v1", Model = "openrouter/free"
                        }
                    }
                };
                cfg.Normalize();
                view.LoadSettings(cfg);
                var vm = view.ViewModel;
                vm.Models.Add("openrouter/free");
                vm.Models.Add("openai/gpt-oss-20b:free");
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                var combo = (System.Windows.Controls.ComboBox)view.FindName("CbModel");
                Assert.IsNotNull(combo, "the model combo box must exist in the view XAML");
                Assert.AreEqual("openrouter/free", combo.Text);

                combo.SelectedItem = "openai/gpt-oss-20b:free";
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.AreEqual("openai/gpt-oss-20b:free", vm.SelectedProvider!.Model,
                    "picking a model in the combo box must update the provider row");
                Assert.AreEqual("openai/gpt-oss-20b:free", combo.Text,
                    "the picked model must stay displayed in the combo box");
                Assert.AreEqual("https://openrouter.ai/api/v1", vm.SelectedProvider.BaseUrlOpenAI,
                    "picking a model must keep the saved preset endpoint");
                Assert.AreEqual(2, vm.Models.Count, "the loaded model list must remain available for further switching");
            });
        }

        [TestMethod]
        public void AiApiPreset_KeepsItsOwnEndpointsForGlmModels()
        {
            var row = TranslationProviderRow.FromConfig(TranslationProviderPresets.CreateConfig("aiapi-network"));
            Assert.AreEqual("glm-5.3-flash", row.Model);
            Assert.AreEqual("https://api.aiapi.network/v1", row.BaseUrl);

            row.Model = "deepseek-v4.1-flash";
            row.Model = "glm-5.3-flash";

            Assert.AreEqual("glm-5.3-flash", row.Model);
            Assert.AreEqual(AiApiFormat.OpenAiChat, row.ApiFormat);
            Assert.AreEqual("https://api.aiapi.network/v1", row.BaseUrl,
                "a glm model must not redirect this preset to open.bigmodel.cn");

            row.ApiFormat = AiApiFormat.AnthropicMessages;
            Assert.AreEqual("https://api.aiapi.network", row.BaseUrl,
                "the Anthropic format must not redirect this preset to api.anthropic.com");
        }

        [TestMethod]
        public void PresetAddresses_IncludeProviderSpecificAnthropicEndpoints()
        {
            var zhipu = TranslationProviderRow.FromConfig(TranslationProviderPresets.CreateConfig("zhipu-flash"));
            Assert.AreEqual("https://open.bigmodel.cn/api/paas/v4", zhipu.BaseUrlOpenAI);
            Assert.AreEqual("https://open.bigmodel.cn/api/anthropic", zhipu.BaseUrlAnthropic);

            var kimi = TranslationProviderRow.FromConfig(TranslationProviderPresets.CreateConfig("moonshot"));
            Assert.AreEqual("https://api.moonshot.cn/v1", kimi.BaseUrlOpenAI);
            Assert.AreEqual("https://api.moonshot.cn/anthropic", kimi.BaseUrlAnthropic);

            var deepseek = TranslationProviderRow.FromConfig(TranslationProviderPresets.CreateConfig("deepseek"));
            Assert.AreEqual("https://api.deepseek.com", deepseek.BaseUrlOpenAI);
            Assert.AreEqual("https://api.deepseek.com/anthropic", deepseek.BaseUrlAnthropic);

            var bailian = TranslationProviderRow.FromConfig(TranslationProviderPresets.CreateConfig("aliyun-bailian"));
            Assert.IsTrue(bailian.IsBaseUrlEditable == false);
            bailian.Model = "deepseek-v3";
            Assert.AreEqual("https://dashscope.aliyuncs.com/compatible-mode/v1", bailian.BaseUrlOpenAI,
                "multi-vendor domestic platforms keep their own gateway endpoint");
        }
    }
}
