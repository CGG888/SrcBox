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

        public static string BuildSystemPrompt(string targetLanguage, string customPrompt, string? sourceLanguage = null, string? glossary = null, string? context = null)
        {
            var target = TranslationLanguageMap.PromptName(targetLanguage);
            Diagnostics.Logger.Debug($"[Translation] 翻译提示词构建 target={target} source={(string.IsNullOrWhiteSpace(sourceLanguage) ? "auto" : sourceLanguage)} glossaryChars={(glossary ?? "").Trim().Length} contextChars={(context ?? "").Trim().Length} customPromptChars={(customPrompt ?? "").Trim().Length}");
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
            var prompt = basePrompt;
            var terms = (glossary ?? "").Trim();
            if (terms.Length > 0)
            {
                prompt += "\nGlossary (use these translations consistently, keep names as given):\n" + Truncate(terms, 1200);
            }
            var previous = (context ?? "").Trim();
            if (previous.Length > 0)
            {
                prompt += "\nRecent sentences for context (keep pronouns, names and tone consistent; do not translate them again):\n" + Truncate(previous, 1200);
            }
            if (string.IsNullOrWhiteSpace(customPrompt)) return prompt;
            var custom = customPrompt.Trim().Replace("{target}", target);
            return prompt + "\nAdditional instructions: " + custom;
        }

        private static string Truncate(string text, int max)
            => text.Length <= max ? text : text.Substring(0, max).TrimEnd() + "…";

        /// <summary>User content stays pure text so models do not translate or echo prompt metadata.</summary>
        public static string BuildUserPrompt(string text, string sourceLanguage)
        {
            _ = sourceLanguage;
            return (text ?? "").Trim();
        }
    }
}
