using System;
using System.Collections.Generic;
using System.Linq;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>
    /// Built-in provider templates. A preset only fills defaults: every field stays editable in the
    /// settings page, because free quotas and model ids change frequently.
    /// </summary>
    public static class TranslationProviderPresets
    {
        public const string CustomOpenAiPresetId = "custom-openai";
        public const string MyMemoryPresetId = "mymemory";

        public static readonly IReadOnlyList<TranslationProviderPreset> All = new List<TranslationProviderPreset>
        {
            // ---- Free / trial OpenAI-compatible ----
            new()
            {
                PresetId = "opencode-zen", DisplayName = "OpenCode Zen", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://opencode.ai/inference/openai/v1",
                BaseUrlOpenAI = "https://opencode.ai/inference/openai/v1", PinEndpoint = true,
                DefaultModel = "deepseek-v4.1-flash",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_OpenCodeZen"
            },
            new()
            {
                PresetId = "zhipu-flash", DisplayName = "智谱 BigModel (Flash)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://open.bigmodel.cn/api/paas/v4",
                BaseUrlOpenAI = "https://open.bigmodel.cn/api/paas/v4",
                BaseUrlAnthropic = "https://open.bigmodel.cn/api/anthropic",
                DefaultModel = "glm-4.7-flash",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Zhipu"
            },
            new()
            {
                PresetId = "siliconflow", DisplayName = "硅基流动 SiliconFlow", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://api.siliconflow.cn/v1",
                BaseUrlOpenAI = "https://api.siliconflow.cn/v1", PinEndpoint = true,
                DefaultModel = "tencent/Hunyuan-MT-7B",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_SiliconFlow"
            },
            new()
            {
                PresetId = "modelscope", DisplayName = "魔搭 ModelScope", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://api-inference.modelscope.cn/v1",
                BaseUrlOpenAI = "https://api-inference.modelscope.cn/v1", PinEndpoint = true,
                DefaultModel = "deepseek-ai/DeepSeek-V4.1-Flash",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_ModelScope"
            },
            new()
            {
                PresetId = "openrouter-free", DisplayName = "OpenRouter (:free)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://openrouter.ai/api/v1",
                BaseUrlOpenAI = "https://openrouter.ai/api/v1", PinEndpoint = true,
                DefaultModel = "openrouter/free",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_OpenRouter"
            },
            new()
            {
                PresetId = "groq-free", DisplayName = "Groq Free", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://api.groq.com/openai/v1",
                BaseUrlOpenAI = "https://api.groq.com/openai/v1", PinEndpoint = true,
                DefaultModel = "openai/gpt-oss-20b",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Groq"
            },
            new()
            {
                PresetId = "gemini-free", DisplayName = "Google Gemini Free", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
                BaseUrlOpenAI = "https://generativelanguage.googleapis.com/v1beta/openai", PinEndpoint = true,
                DefaultModel = "gemini-3.5-flash-lite",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Gemini"
            },
            new()
            {
                PresetId = "cloudflare-workers-ai", DisplayName = "Cloudflare Workers AI", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1",
                BaseUrlOpenAI = "https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1", PinEndpoint = true,
                DefaultModel = "",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Cloudflare"
            },
            new()
            {
                PresetId = "azure-translator-f0", DisplayName = "Azure AI Translator (F0)", Kind = TranslationProviderKind.AzureTranslator,
                Group = "free", BaseUrl = "https://api.cognitive.microsofttranslator.com", DefaultModel = "",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Azure"
            },
            new()
            {
                PresetId = MyMemoryPresetId, DisplayName = "MyMemory", Kind = TranslationProviderKind.MyMemory,
                Group = "free", BaseUrl = "https://api.mymemory.translated.net/get", DefaultModel = "",
                RequiresKey = false, QuotaHint = "RealtimeTranslation_PresetHint_MyMemory"
            },

            // ---- Local OpenAI-compatible ----
            new()
            {
                PresetId = "ollama-local", DisplayName = "Ollama (Local)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "local", BaseUrl = "http://localhost:11434/v1",
                BaseUrlOpenAI = "http://localhost:11434/v1", PinEndpoint = true,
                DefaultModel = "",
                RequiresKey = false, QuotaHint = "RealtimeTranslation_PresetHint_Local"
            },
            new()
            {
                PresetId = "lmstudio-local", DisplayName = "LM Studio (Local)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "local", BaseUrl = "http://localhost:1234/v1",
                BaseUrlOpenAI = "http://localhost:1234/v1", PinEndpoint = true,
                DefaultModel = "",
                RequiresKey = false, QuotaHint = "RealtimeTranslation_PresetHint_Local"
            },

            // ---- Domestic paid (OpenAI-compatible templates) ----
            new()
            {
                PresetId = "aliyun-bailian", DisplayName = "阿里云百炼 (Qwen-MT)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1",
                BaseUrlOpenAI = "https://dashscope.aliyuncs.com/compatible-mode/v1", PinEndpoint = true,
                DefaultModel = "qwen-mt-turbo",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "baidu-qianfan", DisplayName = "百度千帆 ModelBuilder", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://qianfan.baidubce.com/v2",
                BaseUrlOpenAI = "https://qianfan.baidubce.com/v2", PinEndpoint = true,
                DefaultModel = "",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "tencent-hunyuan", DisplayName = "腾讯云 TokenHub / 混元", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://api.hunyuan.cloud.tencent.com/v1",
                BaseUrlOpenAI = "https://api.hunyuan.cloud.tencent.com/v1", PinEndpoint = true,
                DefaultModel = "hy4-flash",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "volcengine-ark", DisplayName = "火山引擎方舟 (豆包)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://ark.cn-beijing.volces.com/api/v3",
                BaseUrlOpenAI = "https://ark.cn-beijing.volces.com/api/v3", PinEndpoint = true,
                DefaultModel = "",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "xunfei-spark", DisplayName = "讯飞星火 MaaS", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://maas-api.cn-huabei-1.xf-yun.com/v2",
                BaseUrlOpenAI = "https://maas-api.cn-huabei-1.xf-yun.com/v2", PinEndpoint = true,
                DefaultModel = "spark-x2.6-4b",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "deepseek", DisplayName = "DeepSeek", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://api.deepseek.com",
                BaseUrlOpenAI = "https://api.deepseek.com",
                BaseUrlAnthropic = "https://api.deepseek.com/anthropic",
                DefaultModel = "deepseek-flash",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "moonshot", DisplayName = "月之暗面 Kimi", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://api.moonshot.cn/v1",
                BaseUrlOpenAI = "https://api.moonshot.cn/v1",
                BaseUrlAnthropic = "https://api.moonshot.cn/anthropic",
                DefaultModel = "kimi-k3.2-flash",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },

            // ---- Dedicated signing protocols reserved for later ----
            new()
            {
                PresetId = "baidu-fanyi", DisplayName = "百度翻译开放平台", Kind = TranslationProviderKind.BaiduTranslate,
                Group = "domestic", BaseUrl = "https://fanyi-api.baidu.com/api/trans/vip/translate", DefaultModel = "",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Baidu"
            },
            new()
            {
                PresetId = "youdao", DisplayName = "有道智云翻译", Kind = TranslationProviderKind.YoudaoTranslate,
                Group = "reserved", BaseUrl = "https://openapi.youdao.com/api", DefaultModel = "",
                RequiresKey = true, IsReserved = true, QuotaHint = "RealtimeTranslation_PresetHint_Reserved"
            },
            new()
            {
                PresetId = "tencent-tmt", DisplayName = "腾讯云机器翻译 TMT", Kind = TranslationProviderKind.TencentTmt,
                Group = "reserved", BaseUrl = "https://tmt.tencentcloudapi.com", DefaultModel = "",
                RequiresKey = true, IsReserved = true, QuotaHint = "RealtimeTranslation_PresetHint_Reserved"
            },
            new()
            {
                PresetId = "aliyun-mt", DisplayName = "阿里云机器翻译", Kind = TranslationProviderKind.AliyunMt,
                Group = "reserved", BaseUrl = "https://mt.cn-hangzhou.aliyuncs.com", DefaultModel = "",
                RequiresKey = true, IsReserved = true, QuotaHint = "RealtimeTranslation_PresetHint_Reserved"
            },
            new()
            {
                PresetId = "deepl", DisplayName = "DeepL API", Kind = TranslationProviderKind.DeepL,
                Group = "reserved", BaseUrl = "https://api-free.deepl.com/v2", DefaultModel = "",
                RequiresKey = true, IsReserved = true, QuotaHint = "RealtimeTranslation_PresetHint_DeepL"
            },
            new()
            {
                PresetId = "libre-translate", DisplayName = "LibreTranslate (Self-hosted)", Kind = TranslationProviderKind.LibreTranslate,
                Group = "reserved", BaseUrl = "http://localhost:5000", DefaultModel = "",
                RequiresKey = false, IsReserved = true, QuotaHint = "RealtimeTranslation_PresetHint_Reserved"
            },

            // ---- Custom ----
            new()
            {
                PresetId = "anthropic-claude", DisplayName = "Anthropic Claude (Messages API)", Kind = TranslationProviderKind.OpenAiCompatible,
                ApiFormat = AiApiFormat.AnthropicMessages,
                Group = "global", BaseUrl = "https://api.anthropic.com",
                BaseUrlAnthropic = "https://api.anthropic.com",
                BaseUrlOpenAI = "https://api.anthropic.com/v1",
                DefaultModel = "claude-sonnet-4-5",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "openai-responses", DisplayName = "OpenAI Responses API", Kind = TranslationProviderKind.OpenAiCompatible,
                ApiFormat = AiApiFormat.OpenAiResponses,
                Group = "global", BaseUrl = "https://api.openai.com/v1",
                BaseUrlOpenAI = "https://api.openai.com/v1",
                DefaultModel = "gpt-5-mini",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "aiapi-network", DisplayName = "AI API (aiapi.network)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "global", BaseUrl = "https://api.aiapi.network/v1",
                BaseUrlOpenAI = "https://api.aiapi.network/v1",
                BaseUrlAnthropic = "https://api.aiapi.network", PinEndpoint = true,
                DefaultModel = "glm-5.3-flash",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = CustomOpenAiPresetId, DisplayName = "Custom OpenAI-compatible", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "custom", BaseUrl = "", DefaultModel = "",
                RequiresKey = false, QuotaHint = "RealtimeTranslation_PresetHint_Custom"
            }
        };

        public static bool IsKindSupported(TranslationProviderKind kind)
            => kind is TranslationProviderKind.OpenAiCompatible
                or TranslationProviderKind.AzureTranslator
                or TranslationProviderKind.MyMemory
                or TranslationProviderKind.BaiduTranslate;

        public static TranslationProviderPreset? Find(string? presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return null;
            return All.FirstOrDefault(p => string.Equals(p.PresetId, presetId, StringComparison.OrdinalIgnoreCase));
        }

        public static IEnumerable<TranslationProviderPreset> ByGroup(string group)
            => All.Where(p => string.Equals(p.Group, group, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Migrates known-outdated preset defaults saved by earlier versions while leaving any
        /// user-customised BaseUrl / model untouched.
        /// </summary>
        public static void MigrateLegacy(TranslationProviderConfig provider)
        {
            if (provider == null || string.IsNullOrWhiteSpace(provider.PresetId)) return;
            var preset = Find(provider.PresetId);
            if (preset == null) return;

            var baseUrl = (provider.BaseUrl ?? "").Trim().TrimEnd('/');
            var model = (provider.Model ?? "").Trim();

            switch (provider.PresetId.ToLowerInvariant())
            {
                case "opencode-zen":
                    if (baseUrl.Equals("https://opencode.ai/zen/v1", StringComparison.OrdinalIgnoreCase))
                        provider.BaseUrl = preset.BaseUrl;
                    if (model.Length == 0 || IsOneOf(model, "hy4-flash-free", "deepseek-v4.1-flash-free"))
                        provider.Model = preset.DefaultModel;
                    break;
                case "zhipu-flash":
                    if (IsOneOf(model, "glm-4-flash", "glm-4-flash-250414", "glm-4.5-flash"))
                        provider.Model = preset.DefaultModel;
                    break;
                case "gemini-free":
                    if (IsOneOf(model,
                            "gemini-2.0-flash-lite", "gemini-2.0-flash",
                            "gemini-2.5-flash-lite", "gemini-2.5-flash", "gemini-2.5-pro",
                            "gemini-3.1-flash-lite-preview"))
                    {
                        provider.Model = preset.DefaultModel;
                    }
                    break;
                case "siliconflow":
                    if (model.Equals("Tencent/Hunyuan-MT-7B", StringComparison.OrdinalIgnoreCase))
                        provider.Model = preset.DefaultModel;
                    break;
                case "modelscope":
                    if (model.Length == 0 && baseUrl.Equals("https://api-inference.modelscope.cn/v1", StringComparison.OrdinalIgnoreCase))
                        provider.Model = preset.DefaultModel;
                    break;
                case "tencent-hunyuan":
                    if (IsOneOf(model, "hunyuan-turbos-latest", "hunyuan-turbo", "hunyuan-turbo-latest", "hunyuan-lite"))
                        provider.Model = preset.DefaultModel;
                    break;
                case "xunfei-spark":
                    if (baseUrl.Equals("https://spark-api-open.xf-yun.com/v1", StringComparison.OrdinalIgnoreCase))
                        provider.BaseUrl = preset.BaseUrl;
                    if (IsOneOf(model, "generalv3.5", "generalv3", "generalv2", "general", "4.0Ultra"))
                        provider.Model = preset.DefaultModel;
                    break;
                case "deepseek":
                    if (baseUrl.Equals("https://api.deepseek.com/v1", StringComparison.OrdinalIgnoreCase))
                        provider.BaseUrl = preset.BaseUrl;
                    if (model.Equals("deepseek-chat", StringComparison.OrdinalIgnoreCase))
                        provider.Model = preset.DefaultModel;
                    else if (model.Equals("deepseek-reasoner", StringComparison.OrdinalIgnoreCase))
                        provider.Model = "deepseek-v4-pro";
                    break;
                case "moonshot":
                    if (IsOneOf(model, "moonshot-v1-8k", "moonshot-v1-32k", "moonshot-v1-128k", "moonshot-v1-auto", "kimi-k2.5"))
                        provider.Model = preset.DefaultModel;
                    break;
            }
        }

        private static bool IsOneOf(string value, params string[] candidates)
            => candidates.Any(c => string.Equals(value, c, StringComparison.OrdinalIgnoreCase));

        public static TranslationProviderConfig CreateConfig(string presetId)
        {
            var preset = Find(presetId) ?? Find(CustomOpenAiPresetId)!;
            var isLlm = preset.Kind == TranslationProviderKind.OpenAiCompatible;
            return new TranslationProviderConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                PresetId = preset.PresetId,
                Name = preset.DisplayName,
                Kind = preset.Kind,
                ApiFormat = preset.ApiFormat,
                Enabled = !preset.IsReserved,
                BaseUrl = preset.BaseUrl,
                BaseUrlOpenAI = isLlm && !string.IsNullOrWhiteSpace(preset.BaseUrlOpenAI) ? preset.BaseUrlOpenAI : "",
                BaseUrlAnthropic = isLlm && !string.IsNullOrWhiteSpace(preset.BaseUrlAnthropic) ? preset.BaseUrlAnthropic : "",
                Model = preset.DefaultModel
            };
        }

        public static IReadOnlyList<TranslationProviderConfig> CreateDefaultProviders()
        {
            var myMemory = CreateConfig(MyMemoryPresetId);
            myMemory.Enabled = true;
            return new List<TranslationProviderConfig> { myMemory };
        }
    }
}
