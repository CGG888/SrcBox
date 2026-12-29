using System;
using System.Linq;
using System.Text;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>
    /// Guards against providers that report success while returning the source text unchanged.
    /// Short names, numbers and acronyms are allowed to stay identical because translating them is
    /// not expected; real sentences must actually change when source and target languages differ.
    /// </summary>
    public static class TranslationOutputValidator
    {
        public static bool IsUntranslated(TranslationRequest request, string? translatedText)
        {
            if (request == null) return false;
            var source = request.Text ?? "";
            var translated = translatedText ?? "";
            var normalizedSource = Normalize(source);
            var normalizedTranslated = Normalize(translated);
            if (normalizedSource.Length == 0 || normalizedTranslated.Length == 0) return false;
            if (!string.Equals(normalizedSource, normalizedTranslated, StringComparison.OrdinalIgnoreCase))
                return false;

            return !IsAllowedIdentical(source.Trim());
        }

        private static bool IsAllowedIdentical(string text)
        {
            if (text.Length == 0) return true;

            int letters = 0, cjk = 0, words = 0;
            bool inWord = false;
            foreach (var ch in text)
            {
                if (IsCjk(ch))
                {
                    cjk++;
                    inWord = false;
                }
                else if (char.IsLetter(ch))
                {
                    letters++;
                    if (!inWord) { words++; inWord = true; }
                }
                else if (char.IsWhiteSpace(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch))
                {
                    inWord = false;
                }
                else
                {
                    // Digits and similar neutral characters separate tokens.
                    inWord = false;
                }
            }

            if (cjk > 0)
            {
                // A full sentence containing digits still has to change; only a lone CJK token may stay.
                if (text.Any(char.IsDigit)) return cjk < 2 && letters == 0;
                return cjk < 2;
            }
            if (letters == 0) return true;

            // Numbers, dates and short model/brand codes (e.g. "iPhone 15", "3.14", "2026-12-29")
            // carry meaning without translation; sentences that merely contain a digit must still change.
            if (text.Any(char.IsDigit))
                return words <= 2 && letters <= 8;

            // Short invariant tokens (OK, TV, AI) can legitimately stay unchanged.
            if (words <= 1 && letters <= 2) return true;
            // All-caps acronyms up to 6 letters are usually kept verbatim in subtitles.
            if (words <= 1 && letters <= 6 && text.All(ch => !char.IsLetter(ch) || char.IsUpper(ch)))
                return true;
            return false;
        }

        private static bool IsCjk(char ch)
            => (ch >= 0x3400 && ch <= 0x4DBF)
            || (ch >= 0x4E00 && ch <= 0x9FFF)
            || (ch >= 0xF900 && ch <= 0xFAFF);

        private static string Normalize(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch)) continue;
                if (char.IsPunctuation(ch) || char.IsSymbol(ch)) continue;
                sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }
    }
}
