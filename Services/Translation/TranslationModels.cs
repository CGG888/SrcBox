using System;
using System.Collections.Generic;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>
    /// Protocol family of a translation provider. Values are persisted as numbers, so existing
    /// numbers must never be renumbered; reserved values leave room for dedicated signing adapters.
    /// </summary>
    public enum TranslationProviderKind
    {
        OpenAiCompatible = 0,
        AzureTranslator = 1,
        MyMemory = 2,
        BaiduTranslate = 10,
        YoudaoTranslate = 11,
        TencentTmt = 12,
        AliyunMt = 13,
        DeepL = 14,
        LibreTranslate = 15
    }

    public enum TranslationErrorKind
    {
        None = 0,
        Configuration,
        Auth,
        RateLimited,
        Quota,
        ModelNotFound,
        Timeout,
        Network,
        Server,
        Unsupported,
        InvalidResponse,
        Cancelled,
        Untranslated
    }

    public sealed class TranslationRequest
    {
        public string Text { get; set; } = "";
        public string SourceLanguage { get; set; } = "auto";
        public string TargetLanguage { get; set; } = "zh-Hans";
        public string SystemPrompt { get; set; } = "";
        /// <summary>Optional glossary text injected into the system prompt for term consistency.</summary>
        public string Glossary { get; set; } = "";
        /// <summary>Recent finalized sentence pairs for pronoun/term continuity.</summary>
        public string Context { get; set; } = "";
        /// <summary>When true and the provider supports it, the service streams partial translations.</summary>
        public bool AllowStreaming { get; set; }
        /// <summary>Receives the cumulative translated text while a streaming request is in flight.</summary>
        public Action<string>? OnDelta { get; set; }
    }

    public sealed class TranslationResult
    {
        public bool Success { get; set; }
        public string Text { get; set; } = "";
        public string ProviderId { get; set; } = "";
        public string ProviderName { get; set; } = "";
        public string DetectedLanguage { get; set; } = "";
        public TranslationErrorKind ErrorKind { get; set; }
        public string ErrorMessage { get; set; } = "";
        public int LatencyMs { get; set; }
        public int RetryAfterSeconds { get; set; }

        public static TranslationResult Ok(string text, string providerId, string providerName, int latencyMs, string detectedLanguage = "")
            => new TranslationResult
            {
                Success = true,
                Text = (text ?? "").Trim(),
                ProviderId = providerId,
                ProviderName = providerName,
                LatencyMs = latencyMs,
                DetectedLanguage = detectedLanguage ?? ""
            };

        public static TranslationResult Fail(TranslationErrorKind kind, string message, string providerId = "", string providerName = "")
            => new TranslationResult
            {
                Success = false,
                ErrorKind = kind,
                ErrorMessage = message ?? "",
                ProviderId = providerId,
                ProviderName = providerName
            };
    }

    public sealed class TranslationProviderPreset
    {
        public string PresetId { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public TranslationProviderKind Kind { get; init; }
        public AiApiFormat ApiFormat { get; init; } = AiApiFormat.OpenAiChat;
        public string Group { get; init; } = "free"; // free / domestic / global / reserved / local / custom
        public string BaseUrl { get; init; } = "";
        /// <summary>OpenAI Chat/Responses endpoint of this preset (empty = same as BaseUrl).</summary>
        public string BaseUrlOpenAI { get; init; } = "";
        /// <summary>Anthropic Messages endpoint of this preset when the provider offers one.</summary>
        public string BaseUrlAnthropic { get; init; } = "";
        /// <summary>
        /// Aggregator/local presets keep their own endpoint for every model id: selecting a model
        /// never rewrites the URL or wire format to some vendor's public API.
        /// </summary>
        public bool PinEndpoint { get; init; }
        public string DefaultModel { get; init; } = "";
        public bool RequiresKey { get; init; }
        public bool IsReserved { get; init; }
        public string QuotaHint { get; init; } = "";
    }

    public static class TranslationLanguageMap
    {
        public static readonly (string Code, string DisplayKey)[] TargetLanguages =
        {
            ("zh-Hans", "RealtimeTranslation_Lang_zh_Hans"),
            ("zh-Hant", "RealtimeTranslation_Lang_zh_Hant"),
            ("en", "RealtimeTranslation_Lang_en"),
            ("ja", "RealtimeTranslation_Lang_ja"),
            ("ko", "RealtimeTranslation_Lang_ko"),
            ("ru", "RealtimeTranslation_Lang_ru"),
            ("fr", "RealtimeTranslation_Lang_fr"),
            ("de", "RealtimeTranslation_Lang_de"),
            ("es", "RealtimeTranslation_Lang_es"),
            ("pt", "RealtimeTranslation_Lang_pt"),
            ("it", "RealtimeTranslation_Lang_it"),
            ("ar", "RealtimeTranslation_Lang_ar"),
            ("th", "RealtimeTranslation_Lang_th"),
            ("vi", "RealtimeTranslation_Lang_vi")
        };

        /// <summary>
        /// Source languages offered by the local SenseVoice model only. Other languages stay in
        /// <see cref="TargetLanguages"/> because any source can be translated into them.
        /// </summary>
        public static readonly (string Code, string DisplayKey)[] SourceLanguages =
        {
            ("auto", "RealtimeTranslation_Lang_auto"),
            ("zh", "RealtimeTranslation_Lang_zh_Hans"),
            ("yue", "RealtimeTranslation_Lang_yue"),
            ("en", "RealtimeTranslation_Lang_en"),
            ("ja", "RealtimeTranslation_Lang_ja"),
            ("ko", "RealtimeTranslation_Lang_ko")
        };

        /// <summary>True when the code is a source language the local speech model can recognize.</summary>
        public static bool IsSupportedSource(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return false;
            foreach (var item in SourceLanguages)
            {
                if (string.Equals(item.Code, code.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static string TargetDisplayName(string code)
        {
            foreach (var item in TargetLanguages)
            {
                if (string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase))
                    return Helpers.Localizer.S(item.DisplayKey, FallbackName(item.Code));
            }
            return code ?? "";
        }

        public static string SourceDisplayName(string code)
        {
            foreach (var item in SourceLanguages)
            {
                if (string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase))
                    return Helpers.Localizer.S(item.DisplayKey, FallbackName(item.Code));
            }
            return code ?? "";
        }

        public static string FallbackName(string code) => code switch
        {
            "zh-Hans" => "简体中文",
            "zh-Hant" => "繁體中文",
            "zh" => "中文",
            "yue" => "粤语",
            "auto" => "自动检测",
            "en" => "English",
            "ja" => "日本語",
            "ko" => "한국어",
            "ru" => "Русский",
            _ => code ?? ""
        };

        /// <summary>Language name used in LLM system prompts.</summary>
        public static string PromptName(string code) => code switch
        {
            "zh-Hans" => "Simplified Chinese (zh-Hans)",
            "zh-Hant" => "Traditional Chinese (zh-Hant)",
            "zh" => "Chinese",
            "yue" => "Cantonese",
            "en" => "English",
            "ja" => "Japanese",
            "ko" => "Korean",
            "ru" => "Russian",
            "fr" => "French",
            "de" => "German",
            "es" => "Spanish",
            "pt" => "Portuguese",
            "it" => "Italian",
            "ar" => "Arabic",
            "th" => "Thai",
            "vi" => "Vietnamese",
            _ => code ?? ""
        };

        /// <summary>Azure Translator language code.</summary>
        public static string ToAzure(string code) => code switch
        {
            "zh-Hans" => "zh-Hans",
            "zh-Hant" => "zh-Hant",
            "zh" => "zh-Hans",
            "yue" => "yue",
            "auto" => "",
            _ => code ?? ""
        };

        /// <summary>MyMemory / LibreTranslate style ISO code (requires an explicit source language).</summary>
        public static string ToMyMemory(string code) => code switch
        {
            "zh-Hans" => "zh-CN",
            "zh-Hant" => "zh-TW",
            "zh" => "zh-CN",
            "yue" => "zh-TW",
            "auto" => "Autodetect",
            _ => code ?? ""
        };

        /// <summary>DeepL code.</summary>
        public static string ToDeepL(string code) => code switch
        {
            "zh-Hans" => "ZH-HANS",
            "zh-Hant" => "ZH-HANT",
            "zh" => "ZH",
            "en" => "EN",
            "ja" => "JA",
            "ko" => "KO",
            "ru" => "RU",
            "fr" => "FR",
            "de" => "DE",
            "es" => "ES",
            "pt" => "PT",
            "it" => "IT",
            "ar" => "AR",
            _ => (code ?? "").ToUpperInvariant()
        };

        public static string NormalizeSourceFromAsr(string? language)
        {
            if (string.IsNullOrWhiteSpace(language)) return "auto";
            var l = language.Trim().ToLowerInvariant().Replace('_', '-');
            if (l == "auto" || l == "autodetect" || l == "und") return "auto";
            if (l.StartsWith("zh"))
            {
                if (l.Contains("hant") || l.Contains("-tw") || l.Contains("-hk") || l.Contains("-mo") || l == "cht")
                    return "zh-Hant";
                return "zh";
            }
            if (l == "yue" || l.StartsWith("yue-") || l.Contains("cantonese")) return "yue";

            var separator = l.IndexOfAny(new[] { '-', ' ' });
            var baseCode = separator > 0 ? l.Substring(0, separator) : l;
            return baseCode switch
            {
                "cmn" or "zho" or "chi" or "chs" => "zh",
                "eng" => "en",
                "jpn" => "ja",
                "kor" => "ko",
                "rus" => "ru",
                "fra" or "fre" => "fr",
                "deu" or "ger" => "de",
                "spa" => "es",
                "por" => "pt",
                "ita" => "it",
                "ara" or "arb" => "ar",
                "tha" => "th",
                "vie" => "vi",
                "en" or "ja" or "ko" or "ru" or "fr" or "de" or "es" or "pt" or "it" or "ar" or "th" or "vi" => baseCode,
                _ => "auto"
            };
        }
    }
}
