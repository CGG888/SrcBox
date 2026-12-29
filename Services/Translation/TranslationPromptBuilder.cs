using System.Text;

namespace LibmpvIptvClient.Services.Translation
{
    public static class TranslationPromptBuilder
    {
        public const string DefaultSystemPrompt =
            "You are a real-time subtitle translator. Translate the user's text into {target}. " +
            "Output only the translation, without quotes, explanations, notes or romanization. " +
            "Preserve the original meaning, tone, names and line breaks. Keep it concise for a subtitle.";

        public static string BuildSystemPrompt(string targetLanguage, string customPrompt)
        {
            var target = TranslationLanguageMap.PromptName(targetLanguage);
            var basePrompt = DefaultSystemPrompt.Replace("{target}", target);
            if (string.IsNullOrWhiteSpace(customPrompt)) return basePrompt;
            var custom = customPrompt.Trim().Replace("{target}", target);
            return basePrompt + "\nAdditional instructions: " + custom;
        }

        public static string BuildUserPrompt(string text, string sourceLanguage)
        {
            if (string.IsNullOrWhiteSpace(sourceLanguage) || sourceLanguage == "auto")
                return text ?? "";

            var sb = new StringBuilder();
            sb.Append("[source language: ").Append(TranslationLanguageMap.PromptName(sourceLanguage)).Append("]\n");
            sb.Append(text ?? "");
            return sb.ToString();
        }
    }
}
