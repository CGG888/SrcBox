using System;
using System.Collections.Generic;
using System.Net.Http;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>Maps a persisted <see cref="TranslationProviderKind"/> to its protocol adapter.</summary>
    public sealed class TranslationProviderFactory
    {
        private readonly HttpClient _http;
        private readonly Dictionary<TranslationProviderKind, ITranslationService> _instances = new();

        public TranslationProviderFactory(HttpClient? http = null)
        {
            _http = http ?? TranslationHttpHelper.CreateClient();
        }

        public ITranslationService? Create(TranslationProviderKind kind)
        {
            if (!TranslationProviderPresets.IsKindSupported(kind))
            {
                Diagnostics.Logger.Debug($"[Translation] 翻译提供方适配器不可用 kind={kind} reason=unsupported_provider");
                return null;
            }
            if (_instances.TryGetValue(kind, out var existing)) return existing;

            ITranslationService service = kind switch
            {
                TranslationProviderKind.OpenAiCompatible => new OpenAiCompatibleTranslationService(_http),
                TranslationProviderKind.AzureTranslator => new AzureTranslatorService(_http),
                TranslationProviderKind.MyMemory => new MyMemoryTranslationService(_http),
                TranslationProviderKind.BaiduTranslate => new BaiduTranslateService(_http),
                _ => throw new NotSupportedException(kind.ToString())
            };
            _instances[kind] = service;
            Diagnostics.Logger.Debug($"[Translation] 翻译提供方适配器已创建 kind={kind}");
            return service;
        }

        /// <summary>Returns a user-facing configuration error, or null when the provider can be called.</summary>
        public static string? Validate(TranslationProviderConfig? config)
        {
            if (config == null) return "Provider is missing.";
            if (string.IsNullOrWhiteSpace(config.BaseUrl)) return "BaseUrl is required.";
            if (!TranslationProviderPresets.IsKindSupported(config.Kind))
                return "This provider protocol is reserved and not supported yet: " + config.Kind;
            if (config.Kind == TranslationProviderKind.OpenAiCompatible &&
                string.IsNullOrWhiteSpace(config.Model))
                return "Model is required.";
            if (config.Kind is TranslationProviderKind.AzureTranslator && string.IsNullOrWhiteSpace(config.ResolveApiKey()))
                return "API key is required.";
            if (config.Kind == TranslationProviderKind.BaiduTranslate)
            {
                if (string.IsNullOrWhiteSpace(config.AppId)) return "Baidu APPID (AppId) is required.";
                if (string.IsNullOrWhiteSpace(config.ResolveApiKey())) return "Baidu secret key (API Key) is required.";
            }
            return null;
        }
    }
}
