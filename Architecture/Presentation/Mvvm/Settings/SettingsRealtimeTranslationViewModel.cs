using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services;
using LibmpvIptvClient.Services.Translation;
using LibmpvIptvClient.Services.WebRemote.Voice;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

/// <summary>Editable row for one translation provider. API keys are edited as plaintext and encrypted only on save.</summary>
public sealed class TranslationProviderRow : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _presetId = "";
    private string _name = "";
    private TranslationProviderKind _kind = TranslationProviderKind.OpenAiCompatible;
    private AiApiFormat _apiFormat = AiApiFormat.OpenAiChat;
    private bool _enabled = true;
    private string _baseUrlAnthropic = "";
    private string _baseUrlOpenAI = "";
    private string _model = "";
    private string _region = "";
    private string _accountId = "";
    private string _appId = "";
    private string _email = "";
    private string _apiKey = "";
    private string _secondarySecret = "";
    private string _systemPrompt = "";
    private bool _streaming;
    private string _extraHeadersText = "";
    private int _timeoutMs;
    private int _rpm;
    private int _rpd;
    private long _monthlyCharLimit;
    private string _originalApiKey = "";
    private string _originalSecondarySecret = "";
    private string _originalEncryptedApiKey = "";
    private string _originalEncryptedSecondarySecret = "";

    public string Id { get => _id; set => SetProperty(ref _id, value ?? ""); }
    public string PresetId
    {
        get => _presetId;
        set
        {
            if (!SetProperty(ref _presetId, value ?? "")) return;
            OnPropertyChanged(nameof(IsCustomProvider));
            OnPropertyChanged(nameof(CanChangeKind));
            OnPropertyChanged(nameof(ShowsBaseUrlHint));
            OnPropertyChanged(nameof(IsBaseUrlEditable));
            OnPropertyChanged(nameof(BaseUrlHint));
            OnPropertyChanged(nameof(KindLabel));
        }
    }
    public string Name { get => _name; set => SetProperty(ref _name, value ?? ""); }
    public TranslationProviderKind Kind
    {
        get => _kind;
        set
        {
            if (!SetProperty(ref _kind, value)) return;
            // Switching to a dedicated protocol (Azure/MyMemory/reserved) clears OpenAI-only state.
            if (value != TranslationProviderKind.OpenAiCompatible)
            {
                if (SetProperty(ref _apiFormat, AiApiFormat.OpenAiChat, nameof(ApiFormat)))
                {
                    OnPropertyChanged(nameof(KindLabel));
                    OnPropertyChanged(nameof(ShowsAccountId));
                }
                if (!string.IsNullOrEmpty(_model)) Model = "";
            }
            if (value == TranslationProviderKind.OpenAiCompatible && !IsCustomProvider && !_suppressLinkage)
                ApplyModelProfile(updateFormat: false);
            else
                ApplyLinkedBaseUrl(value, _apiFormat);
            foreach (var name in ProviderVisibilityProperties) OnPropertyChanged(name);
            OnPropertyChanged(nameof(BaseUrlHint));
        }
    }
    public AiApiFormat ApiFormat
    {
        get => _apiFormat;
        set
        {
            var previous = _apiFormat;
            var next = AiApiFormatAdapter.Normalize(value);
            if (!SetProperty(ref _apiFormat, next)) return;
            OnPropertyChanged(nameof(KindLabel));
            OnPropertyChanged(nameof(ShowsAccountId));
            OnPropertyChanged(nameof(BaseUrl));
            OnPropertyChanged(nameof(BaseUrlHint));
            if (_kind != TranslationProviderKind.OpenAiCompatible || IsCustomProvider || _suppressLinkage) return;
            // Preset rows auto-fill the endpoint of the selected format when it is missing;
            // legacy rows without a preset fall back to the format default.
            if (!string.IsNullOrWhiteSpace(PresetId))
                EnsureEndpointForFormat(next);
            else if (string.IsNullOrWhiteSpace(ActiveBaseUrl))
                BaseUrl = DefaultBaseUrl(_kind, next);
        }
    }

    private void EnsureEndpointForFormat(AiApiFormat format)
    {
        var profile = ResolveModelProfile(_model);
        var preset = TranslationProviderPresets.Find(PresetId);
        var endpoints = ResolvePresetBaseUrls(preset);
        if (AiApiFormatAdapter.Normalize(format) == AiApiFormat.AnthropicMessages)
        {
            if (!string.IsNullOrWhiteSpace(_baseUrlAnthropic)) return;
            var fallback = profile.AnthropicUrl.Length > 0
                ? profile.AnthropicUrl
                : (endpoints.Anthropic.Length > 0
                    ? endpoints.Anthropic
                    : (preset != null && preset.ApiFormat == AiApiFormat.AnthropicMessages && endpoints.OpenAi.Length > 0
                        ? endpoints.OpenAi
                        : DefaultBaseUrl(TranslationProviderKind.OpenAiCompatible, AiApiFormat.AnthropicMessages)));
            BaseUrlAnthropic = fallback;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(_baseUrlOpenAI)) return;
            var fallback = profile.OpenAiUrl.Length > 0
                ? profile.OpenAiUrl
                : (endpoints.OpenAi.Length > 0
                    ? endpoints.OpenAi
                    : DefaultBaseUrl(TranslationProviderKind.OpenAiCompatible, format));
            BaseUrlOpenAI = fallback;
        }
    }

    private static (string OpenAi, string Anthropic) ResolvePresetBaseUrls(TranslationProviderPreset? preset)
    {
        if (preset == null) return ("", "");
        var openAi = !string.IsNullOrWhiteSpace(preset.BaseUrlOpenAI)
            ? preset.BaseUrlOpenAI.Trim()
            : (preset.BaseUrl ?? "").Trim();
        var anthropic = !string.IsNullOrWhiteSpace(preset.BaseUrlAnthropic)
            ? preset.BaseUrlAnthropic.Trim()
            : "";
        return (openAi, anthropic);
    }

    /// <summary>Custom OpenAI-compatible provider: endpoint must be entered by the user.</summary>
    public bool IsCustomProvider => string.Equals(PresetId, TranslationProviderPresets.CustomOpenAiPresetId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Presets and custom LLM rows keep the protocol category fixed; only legacy rows without a preset can change it.</summary>
    public bool CanChangeKind => string.IsNullOrWhiteSpace(PresetId);

    /// <summary>Hint shown under the URL fields for custom providers so the expected endpoint is clear.</summary>
    public bool ShowsBaseUrlHint => IsCustomProvider && IsOpenAiCompatible;

    /// <summary>Preset-linked endpoints are auto-filled and read-only; only custom/legacy rows are editable.</summary>
    public bool IsBaseUrlEditable => IsCustomProvider || string.IsNullOrWhiteSpace(PresetId);

    public string BaseUrlHint => ShowsBaseUrlHint
        ? string.Format(
            Localizer.S("RealtimeTranslation_BaseUrlFormatHint", "Custom endpoint: enter the URL matching the selected API format (e.g. {0})"),
            DefaultBaseUrl(TranslationProviderKind.OpenAiCompatible, ApiFormat))
        : "";

    private bool _suppressLinkage;
    private bool _modelDrivenLinkage;

    /// <summary>True while a Model change is updating linked endpoints/format; the settings VM must
    /// keep the loaded model list alive during this linkage so the combo box keeps its selection.</summary>
    public bool IsModelDrivenLinkage => _modelDrivenLinkage;

    private bool IsAnthropicFormat => Kind == TranslationProviderKind.OpenAiCompatible && _apiFormat == AiApiFormat.AnthropicMessages;

    private string ActiveBaseUrl => IsAnthropicFormat ? _baseUrlAnthropic : _baseUrlOpenAI;

    public string BaseUrlAnthropic
    {
        get => _baseUrlAnthropic;
        set
        {
            if (!SetProperty(ref _baseUrlAnthropic, value ?? "")) return;
            OnPropertyChanged(nameof(BaseUrl));
            OnPropertyChanged(nameof(BaseUrlHint));
        }
    }

    public string BaseUrlOpenAI
    {
        get => _baseUrlOpenAI;
        set
        {
            if (!SetProperty(ref _baseUrlOpenAI, value ?? "")) return;
            OnPropertyChanged(nameof(BaseUrl));
            OnPropertyChanged(nameof(BaseUrlHint));
        }
    }

    /// <summary>Effective endpoint of the currently selected format (legacy callers/tests).</summary>
    public string BaseUrl
    {
        get => ActiveBaseUrl;
        set
        {
            if (IsAnthropicFormat) BaseUrlAnthropic = value;
            else BaseUrlOpenAI = value;
        }
    }

    public bool ShowsSingleBaseUrl => !ShowsApiFormat;

    /// <summary>
    /// Model family profile with the two endpoint variants each model provides:
    /// base_url (Anthropic) for the Anthropic Messages format and base_url (OpenAI) for the
    /// OpenAI Chat Completions / Responses formats.
    /// </summary>
    public static (string AnthropicUrl, string OpenAiUrl, string Family) ResolveModelProfile(string? model)
    {
        var id = (model ?? "").Trim().ToLowerInvariant();
        if (id.Length == 0) return ("", "", "");
        // Namespaced proxy ids (e.g. openrouter "anthropic/claude-…") stay on the preset endpoint.
        if (id.Contains('/') && !id.StartsWith("openai/", StringComparison.Ordinal)) return ("", "", "");
        if (id.StartsWith("claude", StringComparison.Ordinal))
            return ("https://api.anthropic.com", "https://api.anthropic.com/v1", "anthropic");
        if (id.StartsWith("gpt-", StringComparison.Ordinal) || id.StartsWith("chatgpt-", StringComparison.Ordinal)
            || id.StartsWith("o1", StringComparison.Ordinal) || id.StartsWith("o3", StringComparison.Ordinal)
            || id.StartsWith("o4", StringComparison.Ordinal) || id.StartsWith("codex", StringComparison.Ordinal)
            || id.StartsWith("text-davinci", StringComparison.Ordinal) || id.StartsWith("openai/", StringComparison.Ordinal))
            return ("", "https://api.openai.com/v1", "openai");
        if (id.StartsWith("deepseek", StringComparison.Ordinal))
            return ("https://api.deepseek.com/anthropic", "https://api.deepseek.com", "openai-compatible");
        if (id.StartsWith("gemini", StringComparison.Ordinal))
            return ("", "https://generativelanguage.googleapis.com/v1beta/openai", "openai-compatible");
        if (id.StartsWith("glm", StringComparison.Ordinal))
            return ("https://open.bigmodel.cn/api/anthropic", "https://open.bigmodel.cn/api/paas/v4", "openai-compatible");
        if (id.StartsWith("qwen", StringComparison.Ordinal) || id.StartsWith("qwq", StringComparison.Ordinal) || id.StartsWith("qvq", StringComparison.Ordinal))
            return ("", "https://dashscope.aliyuncs.com/compatible-mode/v1", "openai-compatible");
        if (id.StartsWith("moonshot", StringComparison.Ordinal) || id.StartsWith("kimi", StringComparison.Ordinal))
            return ("https://api.moonshot.cn/anthropic", "https://api.moonshot.cn/v1", "openai-compatible");
        if (id.StartsWith("hunyuan", StringComparison.Ordinal))
            return ("", "https://api.hunyuan.cloud.tencent.com/v1", "openai-compatible");
        if (id.StartsWith("doubao", StringComparison.Ordinal) || id.StartsWith("ep-", StringComparison.Ordinal))
            return ("", "https://ark.cn-beijing.volces.com/api/v3", "openai-compatible");
        if (id.StartsWith("ernie", StringComparison.Ordinal) || id.StartsWith("wenxin", StringComparison.Ordinal))
            return ("", "https://qianfan.baidubce.com/v2", "openai-compatible");
        if (id.StartsWith("mistral", StringComparison.Ordinal))
            return ("", "https://api.mistral.ai/v1", "openai-compatible");
        if (id.StartsWith("grok", StringComparison.Ordinal))
            return ("", "https://api.x.ai/v1", "openai-compatible");
        return ("", "", "");
    }

    /// <summary>Backwards-compatible helper: returns the model's primary vendor address.</summary>
    public static string ResolveVendorBaseUrl(string? model)
    {
        var profile = ResolveModelProfile(model);
        return profile.OpenAiUrl.Length > 0 ? profile.OpenAiUrl : profile.AnthropicUrl;
    }

    /// <summary>
    /// Applies the selected model's two endpoint variants and (when requested) switches to the
    /// model's native wire format: Anthropic models use Anthropic Messages + base_url (Anthropic);
    /// OpenAI models use OpenAI formats + base_url (OpenAI). Custom rows are never overwritten.
    /// </summary>
    private void ApplyModelProfile(bool updateFormat)
    {
        if (IsCustomProvider || _suppressLinkage) return;
        var preset = TranslationProviderPresets.Find(PresetId);
        var model = (_model ?? "").Trim();
        var profile = ResolveModelProfile(model);
        var endpoints = ResolvePresetBaseUrls(preset);
        var pinned = preset != null && preset.PinEndpoint;
        string anthropicUrl;
        string openAiUrl;
        if (pinned)
        {
            // Aggregators and local servers keep their own endpoint for every model id; selecting
            // a model must never redirect the request to a vendor's public API.
            openAiUrl = endpoints.OpenAi;
            anthropicUrl = endpoints.Anthropic;
        }
        else if (preset != null && !string.IsNullOrWhiteSpace(preset.BaseUrl)
            && (model.Length == 0 || string.Equals(model, preset.DefaultModel, StringComparison.OrdinalIgnoreCase)))
        {
            if (preset.ApiFormat == AiApiFormat.AnthropicMessages)
            {
                anthropicUrl = endpoints.Anthropic.Length > 0 ? endpoints.Anthropic : endpoints.OpenAi;
                openAiUrl = profile.OpenAiUrl.Length > 0 ? profile.OpenAiUrl : endpoints.OpenAi;
            }
            else
            {
                openAiUrl = endpoints.OpenAi;
                anthropicUrl = endpoints.Anthropic.Length > 0 ? endpoints.Anthropic : profile.AnthropicUrl;
            }
        }
        else if (preset != null)
        {
            openAiUrl = profile.OpenAiUrl.Length > 0 ? profile.OpenAiUrl : endpoints.OpenAi;
            anthropicUrl = profile.AnthropicUrl.Length > 0
                ? profile.AnthropicUrl
                : (preset.ApiFormat == AiApiFormat.AnthropicMessages ? endpoints.OpenAi : "");
        }
        else
        {
            openAiUrl = profile.OpenAiUrl;
            anthropicUrl = profile.AnthropicUrl;
        }
        if (preset != null)
        {
            // Preset rows always expose both endpoint variants so switching format never leaves an empty URL.
            if (anthropicUrl.Length == 0)
                anthropicUrl = DefaultBaseUrl(TranslationProviderKind.OpenAiCompatible, AiApiFormat.AnthropicMessages);
            if (openAiUrl.Length == 0)
                openAiUrl = endpoints.OpenAi.Length > 0
                    ? endpoints.OpenAi
                    : DefaultBaseUrl(TranslationProviderKind.OpenAiCompatible, AiApiFormat.OpenAiChat);
        }

        _suppressLinkage = true;
        try
        {
            if (!string.Equals(_baseUrlAnthropic, anthropicUrl, StringComparison.Ordinal))
                BaseUrlAnthropic = anthropicUrl;
            if (!string.Equals(_baseUrlOpenAI, openAiUrl, StringComparison.Ordinal))
                BaseUrlOpenAI = openAiUrl;
            if (updateFormat && preset != null && !pinned)
            {
                var targetFormat = profile.Family switch
                {
                    "anthropic" => AiApiFormat.AnthropicMessages,
                    "openai" => _apiFormat == AiApiFormat.OpenAiResponses ? AiApiFormat.OpenAiResponses : AiApiFormat.OpenAiChat,
                    "openai-compatible" => _apiFormat == AiApiFormat.AnthropicMessages && profile.AnthropicUrl.Length > 0
                        ? AiApiFormat.AnthropicMessages
                        : AiApiFormat.OpenAiChat,
                    _ => _apiFormat
                };
                if (targetFormat != _apiFormat && SetProperty(ref _apiFormat, targetFormat, nameof(ApiFormat)))
                {
                    OnPropertyChanged(nameof(KindLabel));
                    OnPropertyChanged(nameof(ShowsAccountId));
                }
            }
            OnPropertyChanged(nameof(BaseUrl));
            OnPropertyChanged(nameof(BaseUrlHint));
        }
        finally
        {
            _suppressLinkage = false;
        }
    }

    /// <summary>Fills whichever endpoint variant is missing on load without overwriting saved URLs.</summary>
    private void FillMissingEndpointVariants()
    {
        if (IsCustomProvider || Kind != TranslationProviderKind.OpenAiCompatible) return;
        var preset = TranslationProviderPresets.Find(PresetId);
        var model = (_model ?? "").Trim();
        var profile = ResolveModelProfile(model);
        var endpoints = ResolvePresetBaseUrls(preset);
        var pinned = preset != null && preset.PinEndpoint;
        string anthropicUrl = "";
        string openAiUrl = "";
        if (pinned)
        {
            openAiUrl = endpoints.OpenAi;
            anthropicUrl = endpoints.Anthropic;
        }
        else if (preset != null && !string.IsNullOrWhiteSpace(preset.BaseUrl)
            && (model.Length == 0 || string.Equals(model, preset.DefaultModel, StringComparison.OrdinalIgnoreCase)))
        {
            if (preset.ApiFormat == AiApiFormat.AnthropicMessages)
            {
                anthropicUrl = endpoints.Anthropic.Length > 0 ? endpoints.Anthropic : endpoints.OpenAi;
                openAiUrl = profile.OpenAiUrl.Length > 0 ? profile.OpenAiUrl : endpoints.OpenAi;
            }
            else
            {
                openAiUrl = endpoints.OpenAi;
                anthropicUrl = endpoints.Anthropic.Length > 0 ? endpoints.Anthropic : profile.AnthropicUrl;
            }
        }
        else if (preset != null)
        {
            openAiUrl = profile.OpenAiUrl.Length > 0 ? profile.OpenAiUrl : endpoints.OpenAi;
            anthropicUrl = profile.AnthropicUrl.Length > 0
                ? profile.AnthropicUrl
                : (preset.ApiFormat == AiApiFormat.AnthropicMessages ? endpoints.OpenAi : "");
        }
        else
        {
            openAiUrl = profile.OpenAiUrl;
            anthropicUrl = profile.AnthropicUrl;
        }
        if (preset != null)
        {
            if (anthropicUrl.Length == 0)
                anthropicUrl = DefaultBaseUrl(TranslationProviderKind.OpenAiCompatible, AiApiFormat.AnthropicMessages);
            if (openAiUrl.Length == 0)
                openAiUrl = endpoints.OpenAi.Length > 0
                    ? endpoints.OpenAi
                    : DefaultBaseUrl(TranslationProviderKind.OpenAiCompatible, AiApiFormat.OpenAiChat);
        }
        _suppressLinkage = true;
        try
        {
            if (string.IsNullOrWhiteSpace(_baseUrlAnthropic) && anthropicUrl.Length > 0) BaseUrlAnthropic = anthropicUrl;
            if (string.IsNullOrWhiteSpace(_baseUrlOpenAI) && openAiUrl.Length > 0) BaseUrlOpenAI = openAiUrl;
            OnPropertyChanged(nameof(BaseUrl));
            OnPropertyChanged(nameof(BaseUrlHint));
        }
        finally
        {
            _suppressLinkage = false;
        }
    }

    public static string DefaultBaseUrl(TranslationProviderKind kind, AiApiFormat format)
    {
        switch (kind)
        {
            case TranslationProviderKind.AzureTranslator:
                return "https://api.cognitive.microsofttranslator.com";
            case TranslationProviderKind.MyMemory:
                return "https://api.mymemory.translated.net/get";
            case TranslationProviderKind.BaiduTranslate:
                return BaiduTranslateService.DefaultEndpoint;
            case TranslationProviderKind.OpenAiCompatible:
                return AiApiFormatAdapter.Normalize(format) switch
                {
                    AiApiFormat.AnthropicMessages => "https://api.anthropic.com",
                    AiApiFormat.OpenAiResponses => "https://api.openai.com/v1",
                    _ => "https://api.openai.com/v1"
                };
            default:
                return "";
        }
    }

    public static string DefaultModelFor(AiApiFormat format)
        => AiApiFormatAdapter.Normalize(format) switch
        {
            AiApiFormat.AnthropicMessages => "claude-sonnet-4-5",
            AiApiFormat.OpenAiResponses => "gpt-5-mini",
            _ => ""
        };

    private static readonly HashSet<string> KnownDefaultBaseUrls = BuildKnownDefaultBaseUrls();

    private static HashSet<string> BuildKnownDefaultBaseUrls()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "https://api.openai.com/v1",
            "https://api.openai.com",
            "https://api.anthropic.com",
            "https://api.anthropic.com/v1",
            "https://api.deepseek.com/anthropic",
            "https://api.deepseek.com",
            "https://api.cognitive.microsofttranslator.com",
            "https://api.mymemory.translated.net/get",
            "http://localhost:11434/v1",
            "http://localhost:1234/v1"
        };
        foreach (var preset in TranslationProviderPresets.All)
        {
            var url = (preset.BaseUrl ?? "").Trim().TrimEnd('/');
            if (url.Length > 0 && !url.Contains("{account_id}", StringComparison.OrdinalIgnoreCase))
                set.Add(url);
            foreach (var extra in new[] { preset.BaseUrlOpenAI, preset.BaseUrlAnthropic })
            {
                var e = (extra ?? "").Trim().TrimEnd('/');
                if (e.Length > 0 && !e.Contains("{account_id}", StringComparison.OrdinalIgnoreCase))
                    set.Add(e);
            }
        }
        return set;
    }

    private void ApplyLinkedBaseUrl(TranslationProviderKind kind, AiApiFormat format)
    {
        var target = DefaultBaseUrl(kind, format);
        if (target.Length == 0) return;
        var current = (ActiveBaseUrl ?? "").Trim().TrimEnd('/');
        if (current.Length == 0 || KnownDefaultBaseUrls.Contains(current))
        {
            if (!string.Equals(ActiveBaseUrl, target, StringComparison.Ordinal))
                BaseUrl = target;
        }
    }
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    public string Model
    {
        get => _model;
        set
        {
            if (!SetProperty(ref _model, value ?? "")) return;
            Diagnostics.Logger.Debug($"[Translation] 翻译提供方模型变更 provider={Name} providerId={Id} model={_model}");
            if (!_suppressLinkage && IsOpenAiCompatible && !IsCustomProvider)
            {
                _modelDrivenLinkage = true;
                try { ApplyModelProfile(updateFormat: true); }
                finally { _modelDrivenLinkage = false; }
            }
        }
    }
    public string Region { get => _region; set => SetProperty(ref _region, value ?? ""); }
    public string AccountId { get => _accountId; set => SetProperty(ref _accountId, value ?? ""); }
    public string AppId { get => _appId; set => SetProperty(ref _appId, value ?? ""); }
    public string Email { get => _email; set => SetProperty(ref _email, value ?? ""); }
    public string ApiKey { get => _apiKey; set => SetProperty(ref _apiKey, value ?? ""); }
    public string SecondarySecret { get => _secondarySecret; set => SetProperty(ref _secondarySecret, value ?? ""); }
    public string SystemPrompt { get => _systemPrompt; set => SetProperty(ref _systemPrompt, value ?? ""); }
    public bool Streaming { get => _streaming; set => SetProperty(ref _streaming, value); }
    public string ExtraHeadersText { get => _extraHeadersText; set => SetProperty(ref _extraHeadersText, value ?? ""); }
    public int TimeoutMs { get => _timeoutMs; set => SetProperty(ref _timeoutMs, value); }
    public int Rpm { get => _rpm; set => SetProperty(ref _rpm, value); }
    public int Rpd { get => _rpd; set => SetProperty(ref _rpd, value); }
    public long MonthlyCharLimit { get => _monthlyCharLimit; set => SetProperty(ref _monthlyCharLimit, value); }

    public bool IsReserved => TranslationProviderPresets.Find(PresetId)?.IsReserved == true
        || !TranslationProviderPresets.IsKindSupported(Kind);

    public string KindLabel => Kind switch
    {
        TranslationProviderKind.OpenAiCompatible =>
            Localizer.S("RealtimeTranslation_Kind_OpenAi", "大模型") + " · " + ApiFormat switch
            {
                AiApiFormat.AnthropicMessages => Localizer.S("RealtimeTranslation_ApiFormat_AnthropicMessages", "Anthropic Messages"),
                AiApiFormat.OpenAiResponses => Localizer.S("RealtimeTranslation_ApiFormat_OpenAiResponses", "OpenAI Responses"),
                _ => Localizer.S("RealtimeTranslation_ApiFormat_OpenAiChat", "OpenAI Chat Completions")
            },
        TranslationProviderKind.AzureTranslator => "Azure Translator",
        TranslationProviderKind.MyMemory => "MyMemory",
        TranslationProviderKind.BaiduTranslate => "Baidu Translate",
        _ => Kind.ToString() + " (reserved)"
    };

    private static readonly string[] ProviderVisibilityProperties =
    {
        nameof(IsReserved), nameof(IsOpenAiCompatible), nameof(IsAzureTranslator), nameof(IsMyMemory), nameof(IsBaiduTranslate),
        nameof(IsSupportedKind), nameof(ShowsApiFormat), nameof(ShowsModel), nameof(ShowsStreaming),
        nameof(ShowsSystemPrompt), nameof(ShowsAccountId), nameof(ShowsRegion), nameof(ShowsEmail),
        nameof(ShowsApiKey), nameof(ShowsSecondarySecret), nameof(ShowsAppId), nameof(ShowsExtraHeaders),
        nameof(ShowsBaseUrlHint), nameof(ShowsSingleBaseUrl), nameof(IsBaseUrlEditable), nameof(BaseUrlHint), nameof(KindLabel), nameof(AppIdLabel), nameof(ApiKeyLabel)
    };

    public bool IsOpenAiCompatible => Kind == TranslationProviderKind.OpenAiCompatible;
    public bool IsAzureTranslator => Kind == TranslationProviderKind.AzureTranslator;
    public bool IsMyMemory => Kind == TranslationProviderKind.MyMemory;
    public bool IsBaiduTranslate => Kind == TranslationProviderKind.BaiduTranslate;
    /// <summary>Baidu uses APPID + 密钥; other protocols keep the generic labels.</summary>
    public string AppIdLabel => IsBaiduTranslate
        ? Localizer.S("RealtimeTranslation_BaiduAppId", "APPID")
        : Localizer.S("RealtimeTranslation_AppId", "应用 ID");
    public string ApiKeyLabel => IsBaiduTranslate
        ? Localizer.S("RealtimeTranslation_BaiduSecretKey", "密钥")
        : Localizer.S("RealtimeTranslation_ApiKey", "API Key");
    public bool IsSupportedKind => IsOpenAiCompatible || IsAzureTranslator || IsMyMemory || IsBaiduTranslate;
    /// <summary>Wire format only applies to OpenAI-compatible endpoints; Azure/MyMemory use dedicated protocols.</summary>
    public bool ShowsApiFormat => IsOpenAiCompatible;
    /// <summary>Model selection applies to OpenAI-compatible endpoints only.</summary>
    public bool ShowsModel => IsOpenAiCompatible;
    /// <summary>Streaming output is supported by OpenAI-compatible formats only.</summary>
    public bool ShowsStreaming => IsOpenAiCompatible;
    public bool ShowsSystemPrompt => IsOpenAiCompatible;
    /// <summary>Cloudflare-style {account_id} placeholders only exist on Chat Completions endpoints.</summary>
    public bool ShowsAccountId => IsOpenAiCompatible && ApiFormat == AiApiFormat.OpenAiChat;
    public bool ShowsRegion => IsAzureTranslator;
    public bool ShowsEmail => IsMyMemory;
    /// <summary>MyMemory is keyless; OpenAI-compatible, Azure and Baidu providers require a key.</summary>
    public bool ShowsApiKey => IsOpenAiCompatible || IsAzureTranslator || IsBaiduTranslate;
    /// <summary>Reserved protocols may need a secondary secret; supported protocols do not.</summary>
    public bool ShowsSecondarySecret => IsReserved;
    /// <summary>Baidu Translate needs APPID; other reserved protocols may also use AppId.</summary>
    public bool ShowsAppId => IsBaiduTranslate || IsReserved;
    public bool ShowsExtraHeaders => IsSupportedKind;

    public string PresetHint
    {
        get
        {
            var preset = TranslationProviderPresets.Find(PresetId);
            if (preset == null || string.IsNullOrEmpty(preset.QuotaHint)) return "";
            return Localizer.S(preset.QuotaHint, "");
        }
    }

    public static TranslationProviderRow FromConfig(TranslationProviderConfig config)
    {
        var row = new TranslationProviderRow { _suppressLinkage = true };
        row.Id = string.IsNullOrWhiteSpace(config.Id) ? Guid.NewGuid().ToString("N") : config.Id;
        row.PresetId = config.PresetId ?? "";
        row.Name = config.Name ?? "";
        row.Kind = config.Kind;
        row.ApiFormat = config.Kind == TranslationProviderKind.OpenAiCompatible
            ? AiApiFormatAdapter.Normalize(config.ApiFormat)
            : AiApiFormat.OpenAiChat;
        row.Enabled = config.Enabled;
        var configuredFormat = row.ApiFormat;
        row.BaseUrlAnthropic = config.BaseUrlAnthropic ?? "";
        row.BaseUrlOpenAI = config.BaseUrlOpenAI ?? "";
        if (string.IsNullOrWhiteSpace(row.BaseUrlAnthropic) && string.IsNullOrWhiteSpace(row.BaseUrlOpenAI)
            && !string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            if (configuredFormat == AiApiFormat.AnthropicMessages) row.BaseUrlAnthropic = config.BaseUrl!;
            else row.BaseUrlOpenAI = config.BaseUrl!;
        }
        row.Model = config.Model ?? "";
        row.Region = config.Region ?? "";
        row.AccountId = config.AccountId ?? "";
        row.AppId = config.AppId ?? "";
        row.Email = config.Email ?? "";
        row.SystemPrompt = config.SystemPrompt ?? "";
        row.Streaming = config.Streaming;
        row.ExtraHeadersText = FormatHeaders(config.ExtraHeaders);
        row.TimeoutMs = config.TimeoutMs;
        row.Rpm = config.Rpm;
        row.Rpd = config.Rpd;
        row.MonthlyCharLimit = config.MonthlyCharLimit;
        row._originalEncryptedApiKey = config.EncryptedApiKey ?? "";
        row._originalEncryptedSecondarySecret = config.EncryptedSecondarySecret ?? "";
        row._originalApiKey = row._originalEncryptedApiKey.Length == 0
            ? config.ApiKey ?? ""
            : SafeUnprotect(row._originalEncryptedApiKey);
        row._originalSecondarySecret = row._originalEncryptedSecondarySecret.Length == 0
            ? config.SecondarySecret ?? ""
            : SafeUnprotect(row._originalEncryptedSecondarySecret);
        row.ApiKey = row._originalApiKey;
        row.SecondarySecret = row._originalSecondarySecret;
        row._suppressLinkage = false;
        row.FillMissingEndpointVariants();
        return row;
    }

    public TranslationProviderConfig BuildConfig()
    {
        var config = new TranslationProviderConfig
        {
            Id = Id,
            PresetId = PresetId,
            Name = (Name ?? "").Trim(),
            Kind = Kind,
            ApiFormat = AiApiFormatAdapter.Normalize(ApiFormat),
            Enabled = Enabled,
            BaseUrl = (ActiveBaseUrl ?? "").Trim(),
            BaseUrlAnthropic = (BaseUrlAnthropic ?? "").Trim(),
            BaseUrlOpenAI = (BaseUrlOpenAI ?? "").Trim(),
            Model = (Model ?? "").Trim(),
            Region = (Region ?? "").Trim(),
            AccountId = (AccountId ?? "").Trim(),
            AppId = (AppId ?? "").Trim(),
            Email = (Email ?? "").Trim(),
            SystemPrompt = (SystemPrompt ?? "").Trim(),
            Streaming = Streaming,
            ExtraHeaders = ParseHeaders(ExtraHeadersText),
            TimeoutMs = Math.Clamp(TimeoutMs, 0, 30000),
            Rpm = Math.Clamp(Rpm, 0, 100000),
            Rpd = Math.Clamp(Rpd, 0, 10000000),
            MonthlyCharLimit = Math.Max(0, MonthlyCharLimit)
        };

        if (string.Equals(ApiKey ?? "", _originalApiKey ?? "", StringComparison.Ordinal))
        {
            config.EncryptedApiKey = _originalEncryptedApiKey;
        }
        else
        {
            config.ApiKey = ApiKey ?? "";
        }

        if (string.Equals(SecondarySecret ?? "", _originalSecondarySecret ?? "", StringComparison.Ordinal))
        {
            config.EncryptedSecondarySecret = _originalEncryptedSecondarySecret;
        }
        else
        {
            config.SecondarySecret = SecondarySecret ?? "";
        }
        config.ProtectSecrets();
        return config;
    }

    /// <summary>Snapshot used for test/discovery; keeps plaintext secrets available without mutating the row.</summary>
    public TranslationProviderConfig BuildLiveConfig()
    {
        var config = BuildConfig();
        config.ApiKey = ApiKey ?? "";
        config.SecondarySecret = SecondarySecret ?? "";
        return config;
    }

    private static string SafeUnprotect(string cipher)
    {
        try { return CryptoUtil.UnprotectString(cipher) ?? ""; }
        catch { return ""; }
    }

    private static string FormatHeaders(Dictionary<string, string>? headers)
    {
        if (headers == null || headers.Count == 0) return "";
        return string.Join(Environment.NewLine, headers.Select(kv => kv.Key + ": " + kv.Value));
    }

    public static Dictionary<string, string> ParseHeaders(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (var rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var idx = line.IndexOf(':');
            if (idx <= 0)
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                idx = eq;
            }
            var key = line.Substring(0, idx).Trim();
            var value = line.Substring(idx + 1).Trim();
            if (key.Length > 0) result[key] = value;
        }
        return result;
    }
}

public sealed class RealtimeSettingsChoice
{
    public string Code { get; init; } = "";
    public string Display { get; init; } = "";
}

public sealed class TranslationKindOption
{
    public TranslationProviderKind Kind { get; init; }
    public string Display { get; init; } = "";
}

public sealed class TranslationApiFormatOption
{
    public AiApiFormat Format { get; init; }
    public string Display { get; init; } = "";
}

/// <summary>
/// View model for the 实时字幕 settings tab. It owns a detached copy of <see cref="RealtimeTranslationConfig"/>
/// and converts it back on save; API keys are re-encrypted with DPAPI only when edited.
/// </summary>
public sealed class SettingsRealtimeTranslationViewModel : ViewModelBase
{
    public static readonly string[] SourceCodes = TranslationLanguageMap.SourceLanguages.Select(x => x.Code).ToArray();
    public static readonly string[] TargetCodes = TranslationLanguageMap.TargetLanguages.Select(x => x.Code).ToArray();
    private static readonly string[] VadCodes = { "low", "normal", "high" };

    private readonly TranslationRouter _router;
    private readonly List<string> _allModels = new();
    private RealtimeTranslationConfig? _loaded;

    private bool _enabled;
    private bool _autoStartOnPlay;
    private bool _fallbackToOriginal = true;
    private bool _pauseOnMute;
    private int _sourceLanguageIndex;
    private int _targetLanguageIndex;
    private int _subtitleModeIndex;
    private int _vadSensitivityIndex = 1;
    private double _segmentSilenceMs = 350;
    private double _segmentMaxSeconds = 4;
    private double _batchWindowMs;
    private double _timeoutMs = 8000;
    private string _customSystemPrompt = "";

    private string _fontFamilyName = "Microsoft YaHei UI";
    private double _fontSize = 28;
    private int _fontWeightIndex;
    private bool _fontItalic;
    private string _textColor = "#FFFFFF";
    private bool _outlineEnabled = true;
    private string _outlineColor = "#000000";
    private double _outlineThickness = 2;
    private bool _backgroundEnabled = true;
    private string _backgroundColor = "#000000";
    private double _backgroundOpacity = 0.55;
    private double _cornerRadius = 6;
    private double _paddingHorizontal = 12;
    private double _paddingVertical = 6;
    private int _horizontalAlignmentIndex = 1;
    private int _positionIndex;
    private double _maxWidthPercent = 80;
    private int _maxLinesIndex = 1;
    private double _bottomMargin = 96;
    private double _topMargin = 56;
    private double _holdMs = 3000;
    private bool _fadeAnimation = true;
    private bool _showStatusBadge = true;
    private int _originalPositionIndex = 1;
    private double _originalFontSize = 21;
    private string _originalColor = "#E0E0E0";
    private string _originalFontFamilyName = "Microsoft YaHei UI";
    private int _originalFontWeightIndex;
    private bool _originalItalic;
    private bool _originalOutlineEnabled = true;
    private string _originalOutlineColor = "#000000";
    private double _originalOutlineThickness = 2;
    private bool _originalBackgroundEnabled;
    private string _originalBackgroundColor = "#000000";
    private double _originalBackgroundOpacity = 0.35;
    private double _originalBackgroundCornerRadius = 4;
    private double _originalBackgroundPaddingHorizontal = 6;
    private double _originalBackgroundPaddingVertical = 2;
    private double _originalGap = 6;
    private double _lineSpacing = 1.0;
    private double _originalLineSpacing = 1.0;

    private TranslationProviderRow? _selectedProvider;
    private bool _onlyFreeModels;
    private string _testText = "Hello, how are you?";
    private string _testStatus = "";
    private string _modelStatus = "";
    private string _usageSummary = "";
    private bool _isTesting;
    private bool _isDiscoveringModels;

    public event EventHandler? StyleChanged;
    public event EventHandler? SelectedProviderChanged;

    private readonly TranslationModelCacheStore _modelCache;

    public SettingsRealtimeTranslationViewModel(TranslationRouter? router = null, TranslationModelCacheStore? modelCache = null)
    {
        _router = router ?? TranslationRouter.Shared;
        _modelCache = modelCache ?? new TranslationModelCacheStore();
        SourceLanguageOptions = TranslationLanguageMap.SourceLanguages
            .Select(x => new RealtimeSettingsChoice { Code = x.Code, Display = TranslationLanguageMap.SourceDisplayName(x.Code) }).ToList();
        TargetLanguageOptions = TranslationLanguageMap.TargetLanguages
            .Select(x => new RealtimeSettingsChoice { Code = x.Code, Display = TranslationLanguageMap.TargetDisplayName(x.Code) }).ToList();
        FontFamilies = LoadFontFamilies();
        ApiFormatOptions = new List<TranslationApiFormatOption>
        {
            new() { Format = AiApiFormat.OpenAiChat, Display = Localizer.S("RealtimeTranslation_ApiFormat_OpenAiChat", "OpenAI Chat Completions") },
            new() { Format = AiApiFormat.AnthropicMessages, Display = Localizer.S("RealtimeTranslation_ApiFormat_AnthropicMessages", "Anthropic Messages") },
            new() { Format = AiApiFormat.OpenAiResponses, Display = Localizer.S("RealtimeTranslation_ApiFormat_OpenAiResponses", "OpenAI Responses") }
        };
        KindOptions = new List<TranslationKindOption>
        {
            new() { Kind = TranslationProviderKind.OpenAiCompatible, Display = Localizer.S("RealtimeTranslation_Kind_OpenAi", "OpenAI-compatible") },
            new() { Kind = TranslationProviderKind.AzureTranslator, Display = Localizer.S("RealtimeTranslation_Kind_Azure", "Azure Translator") },
            new() { Kind = TranslationProviderKind.MyMemory, Display = Localizer.S("RealtimeTranslation_Kind_MyMemory", "MyMemory") },
            new() { Kind = TranslationProviderKind.BaiduTranslate, Display = Localizer.S("RealtimeTranslation_Kind_Baidu", "Baidu Translate") },
            new() { Kind = TranslationProviderKind.YoudaoTranslate, Display = Localizer.S("RealtimeTranslation_Kind_Youdao", "Youdao (reserved)") },
            new() { Kind = TranslationProviderKind.TencentTmt, Display = Localizer.S("RealtimeTranslation_Kind_Tencent", "Tencent TMT (reserved)") },
            new() { Kind = TranslationProviderKind.AliyunMt, Display = Localizer.S("RealtimeTranslation_Kind_Aliyun", "Aliyun MT (reserved)") },
            new() { Kind = TranslationProviderKind.DeepL, Display = Localizer.S("RealtimeTranslation_Kind_DeepL", "DeepL (reserved)") },
            new() { Kind = TranslationProviderKind.LibreTranslate, Display = Localizer.S("RealtimeTranslation_Kind_Libre", "LibreTranslate (reserved)") }
        };
        Providers.CollectionChanged += (_, e) =>
        {
            if (e.OldItems != null)
                foreach (TranslationProviderRow row in e.OldItems) row.PropertyChanged -= OnProviderRowChanged;
            if (e.NewItems != null)
                foreach (TranslationProviderRow row in e.NewItems) row.PropertyChanged += OnProviderRowChanged;
            OnPropertyChanged(nameof(HasProviders));
        };
        Diagnostics.Logger.Debug("[Translation] 实时字幕设置视图模型已创建");
        LoadFrom(new RealtimeTranslationConfig());
    }

    public TranslationRouter Router => _router;
    public IReadOnlyList<RealtimeSettingsChoice> SourceLanguageOptions { get; }
    public IReadOnlyList<RealtimeSettingsChoice> TargetLanguageOptions { get; }
    public IReadOnlyList<TranslationKindOption> KindOptions { get; }
    public IReadOnlyList<TranslationApiFormatOption> ApiFormatOptions { get; }
    public ObservableCollection<string> FontFamilies { get; }
    public ObservableCollection<TranslationProviderRow> Providers { get; } = new();
    public ObservableCollection<string> Models { get; } = new();
    public bool HasProviders => Providers.Count > 0;
    public bool HasSelectedProvider => SelectedProvider != null;
    public bool HasModels => Models.Count > 0;

    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    public bool AutoStartOnPlay { get => _autoStartOnPlay; set => SetProperty(ref _autoStartOnPlay, value); }
    public bool FallbackToOriginal { get => _fallbackToOriginal; set => SetProperty(ref _fallbackToOriginal, value); }
    public bool PauseOnMute { get => _pauseOnMute; set => SetProperty(ref _pauseOnMute, value); }
    public int SourceLanguageIndex { get => _sourceLanguageIndex; set => SetProperty(ref _sourceLanguageIndex, value); }
    public int TargetLanguageIndex { get => _targetLanguageIndex; set => SetProperty(ref _targetLanguageIndex, value); }
    public int SubtitleModeIndex { get => _subtitleModeIndex; set => SetProperty(ref _subtitleModeIndex, value); }
    public int VadSensitivityIndex { get => _vadSensitivityIndex; set => SetProperty(ref _vadSensitivityIndex, value); }
    public double SegmentSilenceMs { get => _segmentSilenceMs; set => SetProperty(ref _segmentSilenceMs, value); }
    public double SegmentMaxSeconds { get => _segmentMaxSeconds; set => SetProperty(ref _segmentMaxSeconds, value); }
    public double BatchWindowMs { get => _batchWindowMs; set => SetProperty(ref _batchWindowMs, value); }
    public double TimeoutMs { get => _timeoutMs; set => SetProperty(ref _timeoutMs, value); }
    public string CustomSystemPrompt { get => _customSystemPrompt; set => SetProperty(ref _customSystemPrompt, value ?? ""); }
    private string _glossary = "";
    public string Glossary { get => _glossary; set => SetProperty(ref _glossary, value ?? ""); }

    // ---- Style properties (all raise StyleChanged for the live preview) ----
    public string FontFamilyName { get => _fontFamilyName; set => SetStyleProperty(ref _fontFamilyName, value ?? "Microsoft YaHei UI"); }
    public double FontSize { get => _fontSize; set => SetStyleProperty(ref _fontSize, value); }
    public int FontWeightIndex { get => _fontWeightIndex; set => SetStyleProperty(ref _fontWeightIndex, Math.Clamp(value, 0, 2)); }
    public bool FontItalic { get => _fontItalic; set => SetStyleProperty(ref _fontItalic, value); }
    public string TextColor { get => _textColor; set => SetStyleProperty(ref _textColor, value ?? ""); }
    public bool OutlineEnabled { get => _outlineEnabled; set => SetStyleProperty(ref _outlineEnabled, value); }
    public string OutlineColor { get => _outlineColor; set => SetStyleProperty(ref _outlineColor, value ?? ""); }
    public double OutlineThickness { get => _outlineThickness; set => SetStyleProperty(ref _outlineThickness, value); }
    public bool BackgroundEnabled { get => _backgroundEnabled; set => SetStyleProperty(ref _backgroundEnabled, value); }
    public string BackgroundColor { get => _backgroundColor; set => SetStyleProperty(ref _backgroundColor, value ?? ""); }
    public double BackgroundOpacity { get => _backgroundOpacity; set => SetStyleProperty(ref _backgroundOpacity, value); }
    public double CornerRadius { get => _cornerRadius; set => SetStyleProperty(ref _cornerRadius, value); }
    public double PaddingHorizontal { get => _paddingHorizontal; set => SetStyleProperty(ref _paddingHorizontal, value); }
    public double PaddingVertical { get => _paddingVertical; set => SetStyleProperty(ref _paddingVertical, value); }
    public int HorizontalAlignmentIndex { get => _horizontalAlignmentIndex; set => SetStyleProperty(ref _horizontalAlignmentIndex, Math.Clamp(value, 0, 2)); }
    public int PositionIndex { get => _positionIndex; set => SetStyleProperty(ref _positionIndex, Math.Clamp(value, 0, 1)); }
    public double MaxWidthPercent { get => _maxWidthPercent; set => SetStyleProperty(ref _maxWidthPercent, value); }
    public int MaxLinesIndex { get => _maxLinesIndex; set => SetStyleProperty(ref _maxLinesIndex, Math.Clamp(value, 0, 3)); }
    public double BottomMargin { get => _bottomMargin; set => SetStyleProperty(ref _bottomMargin, value); }
    public double TopMargin { get => _topMargin; set => SetStyleProperty(ref _topMargin, value); }
    public double HoldMs { get => _holdMs; set => SetStyleProperty(ref _holdMs, value); }
    public bool FadeAnimation { get => _fadeAnimation; set => SetStyleProperty(ref _fadeAnimation, value); }
    public bool ShowStatusBadge { get => _showStatusBadge; set => SetStyleProperty(ref _showStatusBadge, value); }
    public int OriginalPositionIndex { get => _originalPositionIndex; set => SetStyleProperty(ref _originalPositionIndex, Math.Clamp(value, 0, 1)); }
    public double OriginalFontSize { get => _originalFontSize; set => SetStyleProperty(ref _originalFontSize, value); }
    public string OriginalColor { get => _originalColor; set => SetStyleProperty(ref _originalColor, value ?? ""); }
    public string OriginalFontFamilyName { get => _originalFontFamilyName; set => SetStyleProperty(ref _originalFontFamilyName, value ?? "Microsoft YaHei UI"); }
    public int OriginalFontWeightIndex { get => _originalFontWeightIndex; set => SetStyleProperty(ref _originalFontWeightIndex, Math.Clamp(value, 0, 2)); }
    public bool OriginalItalic { get => _originalItalic; set => SetStyleProperty(ref _originalItalic, value); }
    public bool OriginalOutlineEnabled { get => _originalOutlineEnabled; set => SetStyleProperty(ref _originalOutlineEnabled, value); }
    public string OriginalOutlineColor { get => _originalOutlineColor; set => SetStyleProperty(ref _originalOutlineColor, value ?? ""); }
    public double OriginalOutlineThickness { get => _originalOutlineThickness; set => SetStyleProperty(ref _originalOutlineThickness, value); }
    public bool OriginalBackgroundEnabled { get => _originalBackgroundEnabled; set => SetStyleProperty(ref _originalBackgroundEnabled, value); }
    public string OriginalBackgroundColor { get => _originalBackgroundColor; set => SetStyleProperty(ref _originalBackgroundColor, value ?? ""); }
    public double OriginalBackgroundOpacity { get => _originalBackgroundOpacity; set => SetStyleProperty(ref _originalBackgroundOpacity, value); }
    public double OriginalBackgroundCornerRadius { get => _originalBackgroundCornerRadius; set => SetStyleProperty(ref _originalBackgroundCornerRadius, value); }
    public double OriginalBackgroundPaddingHorizontal { get => _originalBackgroundPaddingHorizontal; set => SetStyleProperty(ref _originalBackgroundPaddingHorizontal, value); }
    public double OriginalBackgroundPaddingVertical { get => _originalBackgroundPaddingVertical; set => SetStyleProperty(ref _originalBackgroundPaddingVertical, value); }
    public double OriginalGap { get => _originalGap; set => SetStyleProperty(ref _originalGap, value); }
    public double LineSpacing { get => _lineSpacing; set => SetStyleProperty(ref _lineSpacing, value); }
    public double OriginalLineSpacing { get => _originalLineSpacing; set => SetStyleProperty(ref _originalLineSpacing, value); }

    private string _previewTranslatedText = "实时翻译字幕预览 Live Preview";
    private string _previewOriginalText = "This is the original recognized sentence.";
    private bool _previewFallback;
    public string PreviewTranslatedText { get => _previewTranslatedText; set { if (SetProperty(ref _previewTranslatedText, value ?? "")) StyleChanged?.Invoke(this, EventArgs.Empty); } }
    public string PreviewOriginalText { get => _previewOriginalText; set { if (SetProperty(ref _previewOriginalText, value ?? "")) StyleChanged?.Invoke(this, EventArgs.Empty); } }
    public bool PreviewFallback { get => _previewFallback; set { if (SetProperty(ref _previewFallback, value)) StyleChanged?.Invoke(this, EventArgs.Empty); } }

    public TranslationProviderRow? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (_selectedProvider == value) return;
            var keepModel = value?.Model;
            _selectedProvider = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedProvider));
            _allModels.Clear();
            Models.Clear();
            if (value != null && !string.IsNullOrEmpty(keepModel) && string.IsNullOrEmpty(value.Model))
                value.Model = keepModel;
            LoadCachedModels(value);
            OnPropertyChanged(nameof(HasModels));
            TestStatus = "";
            RefreshUsage();
            SelectedProviderChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool OnlyFreeModels
    {
        get => _onlyFreeModels;
        set { if (SetProperty(ref _onlyFreeModels, value)) ApplyModelFilter(); }
    }
    public string TestText { get => _testText; set => SetProperty(ref _testText, value ?? ""); }
    public string TestStatus { get => _testStatus; set => SetProperty(ref _testStatus, value ?? ""); }
    public string ModelStatus { get => _modelStatus; set => SetProperty(ref _modelStatus, value ?? ""); }
    public string UsageSummary { get => _usageSummary; set => SetProperty(ref _usageSummary, value ?? ""); }
    public bool IsTesting { get => _isTesting; set => SetProperty(ref _isTesting, value); }
    public bool IsDiscoveringModels { get => _isDiscoveringModels; set => SetProperty(ref _isDiscoveringModels, value); }

    public void LoadFrom(RealtimeTranslationConfig? settings)
    {
        var source = (settings ?? new RealtimeTranslationConfig()).Clone();
        source.Normalize();
        _loaded = source.Clone();
        Diagnostics.Logger.Debug($"[Translation] 实时字幕设置已加载 enabled={source.Enabled} source={source.SourceLanguage} target={source.TargetLanguage} providers={source.Providers.Count} styleMode={source.Style?.SubtitleMode ?? ""}");

        Enabled = source.Enabled;
        AutoStartOnPlay = source.AutoStartOnPlay;
        FallbackToOriginal = source.FallbackToOriginal;
        PauseOnMute = source.PauseOnMute;
        SourceLanguageIndex = Math.Max(0, Array.IndexOf(SourceCodes, source.SourceLanguage));
        TargetLanguageIndex = Math.Max(0, Array.IndexOf(TargetCodes, source.TargetLanguage));
        VadSensitivityIndex = Math.Max(0, Array.IndexOf(VadCodes, source.VadSensitivity));
        SegmentSilenceMs = source.SegmentSilenceMs;
        SegmentMaxSeconds = source.SegmentMaxSeconds;
        BatchWindowMs = source.BatchWindowMs;
        TimeoutMs = source.TimeoutMs;
        CustomSystemPrompt = source.CustomSystemPrompt;
        Glossary = source.Glossary;

        var style = source.Style;
        FontFamilyName = style.FontFamily;
        FontSize = style.FontSize;
        FontWeightIndex = style.FontWeight switch { "SemiBold" => 1, "Bold" => 2, _ => 0 };
        FontItalic = style.Italic;
        TextColor = style.TextColor;
        OutlineEnabled = style.OutlineEnabled;
        OutlineColor = style.OutlineColor;
        OutlineThickness = style.OutlineThickness;
        BackgroundEnabled = style.BackgroundEnabled;
        BackgroundColor = style.BackgroundColor;
        BackgroundOpacity = style.BackgroundOpacity;
        CornerRadius = style.CornerRadius;
        PaddingHorizontal = style.PaddingHorizontal;
        PaddingVertical = style.PaddingVertical;
        HorizontalAlignmentIndex = style.HorizontalAlignment switch { "Left" => 0, "Right" => 2, _ => 1 };
        PositionIndex = style.Position == "Top" ? 1 : 0;
        MaxWidthPercent = style.MaxWidthPercent;
        MaxLinesIndex = Math.Clamp(style.MaxLines - 1, 0, 3);
        BottomMargin = style.BottomMargin;
        TopMargin = style.TopMargin;
        HoldMs = style.HoldMs;
        FadeAnimation = style.FadeAnimation;
        ShowStatusBadge = style.ShowStatusBadge;
        SubtitleModeIndex = style.SubtitleMode == "Bilingual" ? 1 : 0;
        OriginalPositionIndex = style.OriginalPosition == "Above" ? 0 : 1;
        OriginalFontSize = style.OriginalFontSize;
        OriginalColor = style.OriginalColor;
        OriginalFontFamilyName = style.OriginalFontFamily;
        OriginalFontWeightIndex = style.OriginalFontWeight switch { "SemiBold" => 1, "Bold" => 2, _ => 0 };
        OriginalItalic = style.OriginalItalic;
        OriginalOutlineEnabled = style.OriginalOutlineEnabled;
        OriginalOutlineColor = style.OriginalOutlineColor;
        OriginalOutlineThickness = style.OriginalOutlineThickness;
        OriginalBackgroundEnabled = style.OriginalBackgroundEnabled;
        OriginalBackgroundColor = style.OriginalBackgroundColor;
        OriginalBackgroundOpacity = style.OriginalBackgroundOpacity;
        OriginalBackgroundCornerRadius = style.OriginalBackgroundCornerRadius;
        OriginalBackgroundPaddingHorizontal = style.OriginalBackgroundPaddingHorizontal;
        OriginalBackgroundPaddingVertical = style.OriginalBackgroundPaddingVertical;
        OriginalGap = style.OriginalGap;
        LineSpacing = style.LineSpacing;
        OriginalLineSpacing = style.OriginalLineSpacing;

        Providers.Clear();
        foreach (var provider in source.Providers)
            Providers.Add(TranslationProviderRow.FromConfig(provider));
        SelectedProvider = Providers.FirstOrDefault();
        TestStatus = "";
        ModelStatus = "";
        RefreshUsage();
        StyleChanged?.Invoke(this, EventArgs.Empty);
    }

    public RealtimeTranslationConfig BuildSaveConfig()
    {
        var style = BuildStyle();
        var config = new RealtimeTranslationConfig
        {
            Enabled = Enabled,
            SourceLanguage = SourceCodes[Math.Clamp(SourceLanguageIndex, 0, SourceCodes.Length - 1)],
            TargetLanguage = TargetCodes[Math.Clamp(TargetLanguageIndex, 0, TargetCodes.Length - 1)],
            FallbackToOriginal = FallbackToOriginal,
            PauseOnMute = PauseOnMute,
            AutoStartOnPlay = AutoStartOnPlay,
            SegmentSilenceMs = (int)Math.Round(Math.Clamp(SegmentSilenceMs, 250, 2000)),
            VadSensitivity = VadCodes[Math.Clamp(VadSensitivityIndex, 0, VadCodes.Length - 1)],
            SegmentMaxSeconds = (int)Math.Round(Math.Clamp(SegmentMaxSeconds, 2, 15)),
            BatchWindowMs = (int)Math.Round(Math.Clamp(BatchWindowMs, 0, 3000)),
            TimeoutMs = (int)Math.Round(Math.Clamp(TimeoutMs, 1000, 30000)),
            CustomSystemPrompt = (CustomSystemPrompt ?? "").Trim(),
            Glossary = (Glossary ?? "").Trim(),
            Style = style,
            Providers = Providers.Select(p => p.BuildConfig()).ToList()
        };
        config.Normalize();
        Diagnostics.Logger.Info($"[Translation] 实时字幕配置已构建 providerCount={config.Providers.Count} enabledProviders={config.Providers.Count(p => p.Enabled)} source={config.SourceLanguage} target={config.TargetLanguage} batchWindow={config.BatchWindowMs}ms timeout={config.TimeoutMs}ms fallback={config.FallbackToOriginal}");
        return config;
    }

    public SubtitleStyleConfig BuildStyle()
    {
        var style = new SubtitleStyleConfig
        {
            FontFamily = string.IsNullOrWhiteSpace(FontFamilyName) ? "Microsoft YaHei UI" : FontFamilyName.Trim(),
            FontSize = FontSize,
            FontWeight = FontWeightIndex switch { 1 => "SemiBold", 2 => "Bold", _ => "Normal" },
            Italic = FontItalic,
            TextColor = SubtitleColorUtil.NormalizeHex(TextColor, "#FFFFFF"),
            OutlineEnabled = OutlineEnabled,
            OutlineColor = SubtitleColorUtil.NormalizeHex(OutlineColor, "#000000"),
            OutlineThickness = OutlineThickness,
            BackgroundEnabled = BackgroundEnabled,
            BackgroundColor = SubtitleColorUtil.NormalizeHex(BackgroundColor, "#000000"),
            BackgroundOpacity = BackgroundOpacity,
            CornerRadius = CornerRadius,
            PaddingHorizontal = PaddingHorizontal,
            PaddingVertical = PaddingVertical,
            HorizontalAlignment = HorizontalAlignmentIndex switch { 0 => "Left", 2 => "Right", _ => "Center" },
            MaxWidthPercent = MaxWidthPercent,
            MaxLines = MaxLinesIndex + 1,
            Position = PositionIndex == 1 ? "Top" : "Bottom",
            BottomMargin = BottomMargin,
            TopMargin = TopMargin,
            SubtitleMode = SubtitleModeIndex == 1 ? "Bilingual" : "Translated",
            OriginalPosition = OriginalPositionIndex == 0 ? "Above" : "Below",
            OriginalFontSize = OriginalFontSize,
            OriginalColor = SubtitleColorUtil.NormalizeHex(OriginalColor, "#E0E0E0"),
            OriginalFontFamily = string.IsNullOrWhiteSpace(OriginalFontFamilyName) ? "Microsoft YaHei UI" : OriginalFontFamilyName.Trim(),
            OriginalFontWeight = OriginalFontWeightIndex switch { 1 => "SemiBold", 2 => "Bold", _ => "Normal" },
            OriginalItalic = OriginalItalic,
            OriginalOutlineEnabled = OriginalOutlineEnabled,
            OriginalOutlineColor = SubtitleColorUtil.NormalizeHex(OriginalOutlineColor, "#000000"),
            OriginalOutlineThickness = OriginalOutlineThickness,
            OriginalBackgroundEnabled = OriginalBackgroundEnabled,
            OriginalBackgroundColor = SubtitleColorUtil.NormalizeHex(OriginalBackgroundColor, "#000000"),
            OriginalBackgroundOpacity = OriginalBackgroundOpacity,
            OriginalBackgroundCornerRadius = OriginalBackgroundCornerRadius,
            OriginalBackgroundPaddingHorizontal = OriginalBackgroundPaddingHorizontal,
            OriginalBackgroundPaddingVertical = OriginalBackgroundPaddingVertical,
            OriginalGap = OriginalGap,
            LineSpacing = LineSpacing,
            OriginalLineSpacing = OriginalLineSpacing,
            HoldMs = (int)Math.Round(HoldMs),
            FadeAnimation = FadeAnimation,
            ShowStatusBadge = ShowStatusBadge
        };
        style.Normalize();
        return style;
    }

    /// <summary>Returns a validation message for the current draft, or null when it can be saved.</summary>
    public string? Validate()
    {
        foreach (var p in Providers)
        {
            if (p.Kind == TranslationProviderKind.OpenAiCompatible && p.Enabled &&
                !p.IsReserved && string.IsNullOrWhiteSpace(p.BaseUrl))
            {
                Diagnostics.Logger.Warn($"[Translation] 实时字幕配置校验失败 reason=base_url_missing provider={p.Name} providerId={p.Id} kind={p.Kind}");
                return string.Format(Localizer.S("RealtimeTranslation_ErrBaseUrlRequired",
                    "Provider “{0}” requires a BaseUrl."), string.IsNullOrWhiteSpace(p.Name) ? "OpenAI" : p.Name);
            }
            if ((p.Kind == TranslationProviderKind.AzureTranslator || p.Kind == TranslationProviderKind.BaiduTranslate) && p.Enabled &&
                string.IsNullOrWhiteSpace(p.BaseUrl))
            {
                Diagnostics.Logger.Warn($"[Translation] 实时字幕配置校验失败 reason=base_url_missing provider={p.Name} providerId={p.Id} kind={p.Kind}");
                return string.Format(Localizer.S("RealtimeTranslation_ErrBaseUrlRequired",
                    "Provider “{0}” requires a BaseUrl."), string.IsNullOrWhiteSpace(p.Name) ? p.Kind.ToString() : p.Name);
            }
        }
        Diagnostics.Logger.Debug($"[Translation] 实时字幕配置校验通过 providers={Providers.Count}");
        return null;
    }

    public void ResetStyleToDefaults()
    {
        var style = new SubtitleStyleConfig();
        style.Normalize();
        ApplyStyle(style);
        Diagnostics.Logger.Info("[Translation] 实时字幕样式已重置为默认");
    }

    private void ApplyStyle(SubtitleStyleConfig style)
    {
        FontFamilyName = style.FontFamily;
        FontSize = style.FontSize;
        FontWeightIndex = style.FontWeight switch { "SemiBold" => 1, "Bold" => 2, _ => 0 };
        FontItalic = style.Italic;
        TextColor = style.TextColor;
        OutlineEnabled = style.OutlineEnabled;
        OutlineColor = style.OutlineColor;
        OutlineThickness = style.OutlineThickness;
        BackgroundEnabled = style.BackgroundEnabled;
        BackgroundColor = style.BackgroundColor;
        BackgroundOpacity = style.BackgroundOpacity;
        CornerRadius = style.CornerRadius;
        PaddingHorizontal = style.PaddingHorizontal;
        PaddingVertical = style.PaddingVertical;
        HorizontalAlignmentIndex = style.HorizontalAlignment switch { "Left" => 0, "Right" => 2, _ => 1 };
        PositionIndex = style.Position == "Top" ? 1 : 0;
        MaxWidthPercent = style.MaxWidthPercent;
        MaxLinesIndex = Math.Clamp(style.MaxLines - 1, 0, 3);
        BottomMargin = style.BottomMargin;
        TopMargin = style.TopMargin;
        HoldMs = style.HoldMs;
        FadeAnimation = style.FadeAnimation;
        ShowStatusBadge = style.ShowStatusBadge;
        SubtitleModeIndex = style.SubtitleMode == "Bilingual" ? 1 : 0;
        OriginalPositionIndex = style.OriginalPosition == "Above" ? 0 : 1;
        OriginalFontSize = style.OriginalFontSize;
        OriginalColor = style.OriginalColor;
        OriginalFontFamilyName = style.OriginalFontFamily;
        OriginalFontWeightIndex = style.OriginalFontWeight switch { "SemiBold" => 1, "Bold" => 2, _ => 0 };
        OriginalItalic = style.OriginalItalic;
        OriginalOutlineEnabled = style.OriginalOutlineEnabled;
        OriginalOutlineColor = style.OriginalOutlineColor;
        OriginalOutlineThickness = style.OriginalOutlineThickness;
        OriginalBackgroundEnabled = style.OriginalBackgroundEnabled;
        OriginalBackgroundColor = style.OriginalBackgroundColor;
        OriginalBackgroundOpacity = style.OriginalBackgroundOpacity;
        OriginalBackgroundCornerRadius = style.OriginalBackgroundCornerRadius;
        OriginalBackgroundPaddingHorizontal = style.OriginalBackgroundPaddingHorizontal;
        OriginalBackgroundPaddingVertical = style.OriginalBackgroundPaddingVertical;
        OriginalGap = style.OriginalGap;
        LineSpacing = style.LineSpacing;
        OriginalLineSpacing = style.OriginalLineSpacing;
        StyleChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- Provider management ----
    public TranslationProviderRow AddPreset(string presetId)
    {
        Diagnostics.Logger.Debug($"[Translation] 添加翻译提供方预设 presetId={presetId}");
        var config = TranslationProviderPresets.CreateConfig(presetId);
        var row = TranslationProviderRow.FromConfig(config);
        Providers.Add(row);
        SelectedProvider = row;
        Diagnostics.Logger.Info($"[Translation] 翻译提供方已添加 presetId={presetId} provider={row.Name} providerId={row.Id} kind={row.Kind}");
        return row;
    }

    public void RemoveSelected()
    {
        if (SelectedProvider == null)
        {
            Diagnostics.Logger.Debug("[Translation] 移除翻译提供方跳过 reason=no_selection");
            return;
        }
        var index = Providers.IndexOf(SelectedProvider);
        var removedName = SelectedProvider.Name;
        var removedId = SelectedProvider.Id;
        Providers.Remove(SelectedProvider);
        SelectedProvider = Providers.Count == 0 ? null : Providers[Math.Clamp(index, 0, Providers.Count - 1)];
        OnPropertyChanged(nameof(HasSelectedProvider));
        Diagnostics.Logger.Info($"[Translation] 翻译提供方已移除 provider={removedName} providerId={removedId} remaining={Providers.Count}");
    }

    public void MoveSelected(int delta)
    {
        if (SelectedProvider == null)
        {
            Diagnostics.Logger.Debug($"[Translation] 调整翻译提供方顺序跳过 reason=no_selection delta={delta}");
            return;
        }
        var oldIndex = Providers.IndexOf(SelectedProvider);
        var newIndex = oldIndex + delta;
        if (oldIndex < 0 || newIndex < 0 || newIndex >= Providers.Count)
        {
            Diagnostics.Logger.Debug($"[Translation] 调整翻译提供方顺序跳过 reason=out_of_range provider={SelectedProvider.Name} from={oldIndex} to={newIndex} count={Providers.Count}");
            return;
        }
        Providers.Move(oldIndex, newIndex);
        Diagnostics.Logger.Info($"[Translation] 翻译提供方顺序已调整 provider={SelectedProvider.Name} from={oldIndex} to={newIndex}");
        OnPropertyChanged(nameof(SelectedProvider));
        SelectedProviderChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task TestSelectedAsync(CancellationToken cancellationToken = default)
    {
        var row = SelectedProvider;
        if (row == null || IsTesting)
        {
            Diagnostics.Logger.Debug($"[Translation] 翻译测试跳过 reason={(row == null ? "no_selection" : "already_testing")}");
            return;
        }
        Diagnostics.Logger.Info($"[Translation] 翻译测试开始 provider={row.Name} providerId={row.Id} kind={row.Kind} model={row.Model} source={SourceCode} target={TargetCode}");
        IsTesting = true;
        TestStatus = Localizer.S("RealtimeTranslation_TestRunning", "Testing connection...");
        try
        {
            var config = row.BuildLiveConfig();
            var result = await _router.TestProviderAsync(
                config,
                TestText,
                SourceCode,
                TargetCode,
                CustomSystemPrompt,
                (int)Math.Clamp(TimeoutMs, 1000, 30000),
                cancellationToken).ConfigureAwait(true);
            if (result.Success)
            {
                Diagnostics.Logger.Info($"[Translation] 翻译测试成功 provider={row.Name} providerId={row.Id} elapsed={result.LatencyMs}ms");
                TestStatus = string.Format(
                    Localizer.S("RealtimeTranslation_TestOk", "Connected in {0} ms: “{1}” → “{2}”"),
                    result.LatencyMs, TestText, result.Text);
            }
            else
            {
                Diagnostics.Logger.Warn($"[Translation] 翻译测试失败 provider={row.Name} providerId={row.Id} kind={result.ErrorKind} elapsed={result.LatencyMs}ms error={result.ErrorMessage}");
                TestStatus = string.Format(
                    Localizer.S("RealtimeTranslation_TestFailed", "Failed ({0}): {1}"),
                    result.ErrorKind, result.ErrorMessage);
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Logger.Error($"[Translation] 翻译测试异常 provider={row.Name} providerId={row.Id} error={ex.GetType().Name}: {ex.Message}");
            TestStatus = Localizer.S("RealtimeTranslation_TestFailedGeneric", "Connection test failed: ") + ex.Message;
        }
        finally
        {
            IsTesting = false;
        }
    }

    public async Task DiscoverModelsAsync(CancellationToken cancellationToken = default)
    {
        var row = SelectedProvider;
        if (row == null || IsDiscoveringModels)
        {
            Diagnostics.Logger.Debug($"[Translation] 翻译模型发现跳过 reason={(row == null ? "no_selection" : "already_discovering")}");
            return;
        }
        Diagnostics.Logger.Info($"[Translation] 翻译模型发现开始 provider={row.Name} providerId={row.Id} kind={row.Kind} baseUrl={row.BaseUrl}");
        IsDiscoveringModels = true;
        ModelStatus = Localizer.S("RealtimeTranslation_ModelsLoading", "Fetching model list...");
        try
        {
            var models = await _router.ListModelsAsync(row.BuildLiveConfig(), cancellationToken).ConfigureAwait(true);
            if (models.Count == 0)
            {
                Diagnostics.Logger.Warn($"[Translation] 翻译模型发现结果为空 provider={row.Name} providerId={row.Id} cachedModels={_allModels.Count}");
                // Empty response is treated like a failed refresh: keep any cached list intact.
                if (_allModels.Count > 0)
                    ApplyModelFilter();
                else
                {
                    Models.Clear();
                    OnPropertyChanged(nameof(HasModels));
                }
                ModelStatus = Localizer.S("RealtimeTranslation_ModelsEmpty", "No models returned; enter the model id manually.");
            }
            else
            {
                Diagnostics.Logger.Info($"[Translation] 翻译模型发现成功 provider={row.Name} providerId={row.Id} count={models.Count}");
                _allModels.Clear();
                _allModels.AddRange(models);
                ApplyModelFilter();
                _modelCache.Set(CacheKeyFor(row), models);
            }
        }
        catch (OperationCanceledException)
        {
            Diagnostics.Logger.Warn($"[Translation] 翻译模型发现已取消 provider={row.Name} providerId={row.Id}");
            ModelStatus = Localizer.S("RealtimeTranslation_ModelsFailed", "Failed to fetch models: ") + "Cancelled";
        }
        catch (Exception ex)
        {
            Diagnostics.Logger.Error($"[Translation] 翻译模型发现失败 provider={row.Name} providerId={row.Id} error={ex.GetType().Name}: {ex.Message}");
            ModelStatus = Localizer.S("RealtimeTranslation_ModelsFailed", "Failed to fetch models: ") + ex.Message;
        }
        finally
        {
            IsDiscoveringModels = false;
        }
    }

    private static string CacheKeyFor(TranslationProviderRow row)
        => TranslationModelCacheStore.BuildKey(row.Id, row.BaseUrl, row.ApiFormat, row.Kind);

    /// <summary>Restores previously fetched model ids for the selected provider without a request.</summary>
    private void LoadCachedModels(TranslationProviderRow? row)
    {
        if (row == null) return;
        var cached = _modelCache.Get(CacheKeyFor(row));
        if (cached.Count == 0) return;
        Diagnostics.Logger.Debug($"[Translation] 翻译模型缓存已加载 providerId={row.Id} count={cached.Count}");
        _allModels.Clear();
        _allModels.AddRange(cached);
        ApplyModelFilter();
        ModelStatus = string.Format(
            Localizer.S("RealtimeTranslation_ModelsCached", "Loaded {0} cached model(s)."), Models.Count);
    }

    private void ApplyModelFilter()
    {
        var selected = SelectedProvider;
        var keepModel = selected?.Model ?? "";
        Models.Clear();
        foreach (var model in _allModels)
        {
            if (!OnlyFreeModels || IsFreeModelName(model))
                Models.Add(model);
        }
        OnPropertyChanged(nameof(HasModels));
        if (selected != null && keepModel.Length > 0 && !string.Equals(selected.Model, keepModel, StringComparison.Ordinal))
            selected.Model = keepModel;
        if (_allModels.Count == 0) return;
        if (Models.Count == 0 && OnlyFreeModels)
        {
            ModelStatus = Localizer.S("RealtimeTranslation_ModelsNoFree",
                "No free models found; uncheck “Only free models” or enter the model id manually.");
        }
        else
        {
            ModelStatus = string.Format(Localizer.S("RealtimeTranslation_ModelsLoaded", "Loaded {0} model(s)."), Models.Count);
        }
    }

    internal static bool IsFreeModelName(string model)
        => model.Contains("free", StringComparison.OrdinalIgnoreCase)
           || model.Contains(":0", StringComparison.OrdinalIgnoreCase);

    public void RefreshUsage()
    {
        var row = SelectedProvider;
        if (row == null)
        {
            UsageSummary = "";
            return;
        }
        var todayReq = _router.Usage.GetTodayRequests(row.Id);
        var todayChars = _router.Usage.GetTodayChars(row.Id);
        var monthChars = _router.Usage.GetMonthChars(row.Id);
        Diagnostics.Logger.Debug($"[Translation] 翻译用量刷新 provider={row.Name} providerId={row.Id} todayRequests={todayReq} todayChars={todayChars} monthChars={monthChars}");
        var template = Localizer.S("RealtimeTranslation_UsageFormat",
            "Today: {0} requests / {1} chars · This month: {2} chars");
        UsageSummary = string.Format(template, todayReq, todayChars, monthChars);
    }

    public void ResetSelectedUsage()
    {
        if (SelectedProvider == null)
        {
            Diagnostics.Logger.Debug("[Translation] 重置翻译用量跳过 reason=no_selection");
            return;
        }
        Diagnostics.Logger.Info($"[Translation] 重置翻译用量 provider={SelectedProvider.Name} providerId={SelectedProvider.Id}");
        _router.Usage.ResetProvider(SelectedProvider.Id);
        RefreshUsage();
    }

    public string SourceCode => SourceCodes[Math.Clamp(SourceLanguageIndex, 0, SourceCodes.Length - 1)];
    public string TargetCode => TargetCodes[Math.Clamp(TargetLanguageIndex, 0, TargetCodes.Length - 1)];

    private void OnProviderRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TranslationProviderRow.Name) or nameof(TranslationProviderRow.Kind))
            OnPropertyChanged(nameof(SelectedProvider));
        if (ReferenceEquals(sender, SelectedProvider)
            && !(sender is TranslationProviderRow changedRow && changedRow.IsModelDrivenLinkage)
            && (e.PropertyName is nameof(TranslationProviderRow.Kind)
                or nameof(TranslationProviderRow.ApiFormat)
                or nameof(TranslationProviderRow.BaseUrl)))
        {
            // Endpoint/format changed: the previous model list no longer matches this provider.
            _allModels.Clear();
            Models.Clear();
            OnPropertyChanged(nameof(HasModels));
            ModelStatus = "";
            Diagnostics.Logger.Debug($"[Translation] 翻译提供方地址变更，已清空模型列表 provider={SelectedProvider?.Name ?? ""} property={e.PropertyName} baseUrl={SelectedProvider?.BaseUrl ?? ""}");
            if (SelectedProvider != null && SelectedProvider.IsOpenAiCompatible)
                LoadCachedModels(SelectedProvider);
        }
    }

    private bool SetStyleProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
    {
        if (!SetProperty(ref field, value, propertyName)) return false;
        StyleChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static ObservableCollection<string> LoadFontFamilies()
    {
        var result = new List<string>();
        try
        {
            result.AddRange(Fonts.SystemFontFamilies
                .Select(f => f.Source)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase));
        }
        catch { }
        if (result.Count == 0)
            result.AddRange(new[] { "Microsoft YaHei UI", "Segoe UI", "Arial", "SimSun", "SimHei" });
        return new ObservableCollection<string>(result);
    }

    public static bool VoiceModelInstalled => VoiceModelStore.IsInstalled(null);
    public static long VoiceModelTotalMegabytes => VoiceModelStore.TotalMegabytes;
}
