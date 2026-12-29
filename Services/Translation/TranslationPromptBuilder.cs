using System.Text;

namespace LibmpvIptvClient.Services.Translation
{
    public static class TranslationPromptBuilder
    {
        public const string DefaultSystemPrompt =
            "You are a professional real-time subtitle translator. Translate the user's text into {target}. " +
            "The input comes from live speech recognition, so fix obvious recognition errors and translate the intended meaning. " +
            "Never copy the source text unchanged unless it is a proper name. " +
            "Output only the translation, without quotes, explanations, notes or romanization. " +
            "Preserve the original meaning, tone, names and line breaks. Translate the complete text: never omit, summarize or drop any information, even when the sentence is long.";

        public static string BuildSystemPrompt(string targetLanguage, string customPrompt, string? sourceLanguage = null)
        {
            var target = TranslationLanguageMap.PromptName(targetLanguage);
            var basePrompt = DefaultSystemPrompt.Replace("{target}", target);
            var source = (sourceLanguage ?? "").Trim();
            if (string.IsNullOrEmpty(source) || source.Equals("auto", System.StringComparison.OrdinalIgnoreCase))
            {
                basePrompt += "\nAuto-detect the source language before translating.";
            }
            else
            {
                basePrompt += "\nThe source language is " + TranslationLanguageMap.PromptName(source) + ".";
            }
            if (string.IsNullOrWhiteSpace(customPrompt)) return basePrompt;
            var custom = customPrompt.Trim().Replace("{target}", target);
            return basePrompt + "\nAdditional instructions: " + custom;
        }

        /// <summary>User content stays pure text so models do not translate or echo prompt metadata.</summary>
        public static string BuildUserPrompt(string text, string sourceLanguage)
        {
            _ = sourceLanguage;
            return (text ?? "").Trim();
        }
    }
}
