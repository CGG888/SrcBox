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
                Group = "free", BaseUrl = "https://opencode.ai/inference/openai/v1", DefaultModel = "deepseek-v4.1-flash-free",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_OpenCodeZen"
            },
            new()
            {
                PresetId = "zhipu-flash", DisplayName = "智谱 BigModel (Flash)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://open.bigmodel.cn/api/paas/v4", DefaultModel = "glm-4.5-flash",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Zhipu"
            },
            new()
            {
                PresetId = "siliconflow", DisplayName = "硅基流动 SiliconFlow", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://api.siliconflow.cn/v1", DefaultModel = "Tencent/Hunyuan-MT-7B",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_SiliconFlow"
            },
            new()
            {
                PresetId = "modelscope", DisplayName = "魔搭 ModelScope", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://api-inference.modelscope.cn/v1", DefaultModel = "",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_ModelScope"
            },
            new()
            {
                PresetId = "openrouter-free", DisplayName = "OpenRouter (:free)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://openrouter.ai/api/v1", DefaultModel = "openrouter/free",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_OpenRouter"
            },
            new()
            {
                PresetId = "groq-free", DisplayName = "Groq Free", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://api.groq.com/openai/v1", DefaultModel = "openai/gpt-oss-20b",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Groq"
            },
            new()
            {
                PresetId = "gemini-free", DisplayName = "Google Gemini Free", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai", DefaultModel = "gemini-3.5-flash-lite",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Gemini"
            },
            new()
            {
                PresetId = "cloudflare-workers-ai", DisplayName = "Cloudflare Workers AI", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "free", BaseUrl = "https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1", DefaultModel = "",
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
                Group = "local", BaseUrl = "http://localhost:11434/v1", DefaultModel = "",
                RequiresKey = false, QuotaHint = "RealtimeTranslation_PresetHint_Local"
            },
            new()
            {
                PresetId = "lmstudio-local", DisplayName = "LM Studio (Local)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "local", BaseUrl = "http://localhost:1234/v1", DefaultModel = "",
                RequiresKey = false, QuotaHint = "RealtimeTranslation_PresetHint_Local"
            },

            // ---- Domestic paid (OpenAI-compatible templates) ----
            new()
            {
                PresetId = "aliyun-bailian", DisplayName = "阿里云百炼 (Qwen-MT)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1", DefaultModel = "qwen-mt-turbo",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "baidu-qianfan", DisplayName = "百度千帆 ModelBuilder", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://qianfan.baidubce.com/v2", DefaultModel = "",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "tencent-hunyuan", DisplayName = "腾讯云 TokenHub / 混元", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://api.hunyuan.cloud.tencent.com/v1", DefaultModel = "hunyuan-turbos-latest",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "volcengine-ark", DisplayName = "火山引擎方舟 (豆包)", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://ark.cn-beijing.volces.com/api/v3", DefaultModel = "",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "xunfei-spark", DisplayName = "讯飞星火", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://spark-api-open.xf-yun.com/v1", DefaultModel = "generalv3.5",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "deepseek", DisplayName = "DeepSeek", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://api.deepseek.com/v1", DefaultModel = "deepseek-chat",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },
            new()
            {
                PresetId = "moonshot", DisplayName = "月之暗面 Kimi", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "domestic", BaseUrl = "https://api.moonshot.cn/v1", DefaultModel = "moonshot-v1-8k",
                RequiresKey = true, QuotaHint = "RealtimeTranslation_PresetHint_Paid"
            },

            // ---- Dedicated signing protocols reserved for later ----
            new()
            {
                PresetId = "baidu-fanyi", DisplayName = "百度翻译开放平台", Kind = TranslationProviderKind.BaiduTranslate,
                Group = "reserved", BaseUrl = "https://fanyi-api.baidu.com/api/trans/vip/translate", DefaultModel = "",
                RequiresKey = true, IsReserved = true, QuotaHint = "RealtimeTranslation_PresetHint_Reserved"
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
                PresetId = CustomOpenAiPresetId, DisplayName = "Custom OpenAI-compatible", Kind = TranslationProviderKind.OpenAiCompatible,
                Group = "custom", BaseUrl = "", DefaultModel = "",
                RequiresKey = false, QuotaHint = "RealtimeTranslation_PresetHint_Custom"
            }
        };

        public static bool IsKindSupported(TranslationProviderKind kind)
            => kind is TranslationProviderKind.OpenAiCompatible
                or TranslationProviderKind.AzureTranslator
                or TranslationProviderKind.MyMemory;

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
            if (string.Equals(provider.PresetId, "opencode-zen", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(baseUrl, "https://opencode.ai/zen/v1", StringComparison.OrdinalIgnoreCase))
                    provider.BaseUrl = preset.BaseUrl;
                var model = (provider.Model ?? "").Trim();
                if (model.Length == 0 || string.Equals(model, "hy4-flash-free", StringComparison.OrdinalIgnoreCase))
                    provider.Model = preset.DefaultModel;
            }
            else if (string.Equals(provider.PresetId, "zhipu-flash", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals((provider.Model ?? "").Trim(), "glm-4-flash", StringComparison.OrdinalIgnoreCase))
                    provider.Model = preset.DefaultModel;
            }
            else if (string.Equals(provider.PresetId, "gemini-free", StringComparison.OrdinalIgnoreCase))
            {
                var model = (provider.Model ?? "").Trim();
                if (model.Equals("gemini-2.0-flash-lite", StringComparison.OrdinalIgnoreCase)
                    || model.Equals("gemini-2.0-flash", StringComparison.OrdinalIgnoreCase)
                    || model.Equals("gemini-2.5-flash-lite", StringComparison.OrdinalIgnoreCase)
                    || model.Equals("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase))
                {
                    provider.Model = preset.DefaultModel;
                }
            }
        }

        public static TranslationProviderConfig CreateConfig(string presetId)
        {
            var preset = Find(presetId) ?? Find(CustomOpenAiPresetId)!;
            return new TranslationProviderConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                PresetId = preset.PresetId,
                Name = preset.DisplayName,
                Kind = preset.Kind,
                Enabled = !preset.IsReserved,
                BaseUrl = preset.BaseUrl,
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
