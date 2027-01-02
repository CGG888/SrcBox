using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LibmpvIptvClient.Services.RealtimeSubtitle
{
    /// <summary>
    /// Turns raw ASR text into human-sized subtitle units: normalizes spacing around CJK,
    /// splits complete sentences at punctuation, merges filler fragments and keeps very long
    /// sentences within a readable clause length. Pure string logic so it is easy to test.
    /// </summary>
    public static class SubtitleTextSegmenter
    {
        /// <summary>Weighted length budget for one sentence (CJK counts as 2, Latin letters as 1).</summary>
        public const int MaxSentenceWeight = 84;

        private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
        {
            "mr", "mrs", "ms", "dr", "prof", "sr", "jr", "st", "vs", "etc", "e.g", "i.e", "u.s", "u.k", "no"
        };

        public static string NormalizeTranscript(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var collapsed = new StringBuilder(raw.Length);
            var lastWasSpace = false;
            foreach (var ch in raw)
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!lastWasSpace) collapsed.Append(' ');
                    lastWasSpace = true;
                }
                else
                {
                    collapsed.Append(ch);
                    lastWasSpace = false;
                }
            }
            var text = collapsed.ToString().Trim();
            if (text.Length == 0) return "";

            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (ch == ' ')
                {
                    var prev = i > 0 ? text[i - 1] : '\0';
                    var next = i + 1 < text.Length ? text[i + 1] : '\0';
                    if (IsCjkChar(prev) && (IsCjkChar(next) || IsCjkPunctuation(next))) continue;
                    if (IsCjkPunctuation(prev) && IsCjkChar(next)) continue;
                }
                sb.Append(ch);
            }
            return sb.ToString().Trim();
        }

        /// <summary>Splits recognized text into complete sentences / balanced clauses.</summary>
        public static List<string> SplitSentences(string? raw)
        {
            var text = NormalizeTranscript(raw);
            var result = new List<string>();
            if (text.Length == 0) return result;

            var buffer = new StringBuilder();
            var i = 0;
            while (i < text.Length)
            {
                var ch = text[i];
                if (ch == '\n' || ch == '\r')
                {
                    FlushBuffer(buffer, result);
                    i++;
                    continue;
                }

                if (IsStrongTerminator(ch))
                {
                    buffer.Append(ch);
                    i++;
                    while (i < text.Length && IsClosingQuote(text[i]))
                    {
                        buffer.Append(text[i]);
                        i++;
                    }
                    FlushBuffer(buffer, result);
                    continue;
                }

                if (ch == '.')
                {
                    var next = i + 1 < text.Length ? text[i + 1] : '\0';
                    var prev = i > 0 ? text[i - 1] : '\0';
                    var nextNonSpace = NextNonSpace(text, i + 1);
                    var isDecimal = char.IsDigit(prev) && char.IsDigit(nextNonSpace);
                    var isEllipsis = next == '.';
                    if (isEllipsis)
                    {
                        while (i < text.Length && text[i] == '.') i++;
                        buffer.Append("…");
                        FlushBuffer(buffer, result);
                        continue;
                    }
                    buffer.Append(ch);
                    var atBoundary = (next == '\0' || char.IsWhiteSpace(next)) && !isDecimal && !IsAbbreviationBeforeDot(buffer);
                    if (atBoundary && !(next == '\0' && buffer.Length < 3))
                    {
                        i++;
                        while (i < text.Length && IsClosingQuote(text[i]))
                        {
                            buffer.Append(text[i]);
                            i++;
                        }
                        while (i < text.Length && text[i] == ' ') i++;
                        FlushBuffer(buffer, result);
                        continue;
                    }
                    i++;
                    continue;
                }
                buffer.Append(ch);
                i++;
            }
            FlushBuffer(buffer, result);

            result = MergeShortFragments(result);
            var bounded = new List<string>();
            foreach (var sentence in result)
                bounded.AddRange(SplitLongSentence(sentence));
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] 字幕文本分段完成 chars={text.Length} sentences={bounded.Count}");
            return bounded;
        }

        /// <summary>Joins recognized segments from a batching window into one well-punctuated block.</summary>
        public static string JoinSegments(IEnumerable<string>? segments)
        {
            if (segments == null) return "";
            var sb = new StringBuilder();
            foreach (var raw in segments)
            {
                var piece = NormalizeTranscript(raw);
                if (piece.Length == 0) continue;
                if (sb.Length == 0)
                {
                    sb.Append(piece);
                    continue;
                }
                var prev = sb[sb.Length - 1];
                var nextFirst = piece[0];
                var needSpace = !IsCjkChar(prev) && !IsCjkChar(nextFirst)
                    && !IsCjkPunctuation(prev) && !IsCjkPunctuation(nextFirst)
                    && !char.IsPunctuation(nextFirst);
                if (IsTerminator(prev) && !IsCjkPunctuation(prev)
                    && char.IsLetterOrDigit(nextFirst) && !IsCjkChar(nextFirst))
                    needSpace = true;
                if (needSpace) sb.Append(' ');
                sb.Append(piece);
            }
            return sb.ToString().Trim();
        }

        private static void FlushBuffer(StringBuilder buffer, List<string> output)
        {
            var piece = buffer.ToString().Trim();
            buffer.Clear();
            if (piece.Length == 0) return;
            if (piece.All(ch => !char.IsLetterOrDigit(ch))) return;
            output.Add(piece);
        }

        private static List<string> MergeShortFragments(List<string> sentences)
        {
            if (sentences.Count <= 1) return sentences;
            var merged = new List<string>(sentences.Count);
            for (var i = 0; i < sentences.Count; i++)
            {
                var current = sentences[i];
                if (IsShortFragment(current) && i + 1 < sentences.Count)
                {
                    sentences[i + 1] = JoinPair(current, sentences[i + 1]);
                    continue;
                }
                if (IsShortFragment(current) && merged.Count > 0)
                {
                    merged[merged.Count - 1] = JoinPair(merged[merged.Count - 1], current);
                    continue;
                }
                merged.Add(current);
            }
            return merged;
        }

        private static bool IsShortFragment(string sentence)
        {
            int letters = 0, cjk = 0;
            foreach (var ch in sentence)
            {
                if (IsCjkChar(ch)) cjk++;
                else if (char.IsLetterOrDigit(ch)) letters++;
            }
            if (cjk > 0) return cjk <= 2 && letters == 0;
            return letters <= 3;
        }

        private static string JoinPair(string left, string right)
        {
            var leftEnd = left[left.Length - 1];
            var rightStart = right[0];
            var needSpace = !IsCjkChar(leftEnd) && !IsCjkChar(rightStart) && !IsCjkPunctuation(leftEnd);
            return left + (needSpace ? " " : "") + right;
        }

        private static IEnumerable<string> SplitLongSentence(string sentence)
        {
            if (Weight(sentence) <= MaxSentenceWeight)
            {
                yield return sentence;
                yield break;
            }

            // First break at soft punctuation into clauses, keeping the punctuation attached.
            var clauses = new List<string>();
            var buffer = new StringBuilder();
            foreach (var ch in sentence)
            {
                buffer.Append(ch);
                if (IsSoftTerminator(ch) || IsStrongTerminator(ch))
                {
                    var piece = buffer.ToString().Trim();
                    buffer.Clear();
                    if (piece.Length > 0) clauses.Add(piece);
                }
            }
            var tail = buffer.ToString().Trim();
            if (tail.Length > 0) clauses.Add(tail);

            // ASR text often has no punctuation at all: a clause that still exceeds the budget is
            // cut at word / character boundaries so every card stays within a readable size.
            var pieces = new List<string>();
            foreach (var clause in clauses)
            {
                if (Weight(clause) <= MaxSentenceWeight)
                {
                    pieces.Add(clause);
                    continue;
                }
                pieces.AddRange(HardSplitOversized(clause, MaxSentenceWeight));
            }
            if (pieces.Count <= 1)
            {
                yield return sentence;
                yield break;
            }

            // Greedily regroup clauses so each card stays under the budget without tiny leftovers.
            var current = new StringBuilder();
            foreach (var clause in pieces)
            {
                if (current.Length > 0 && Weight(JoinPair(current.ToString(), clause)) > MaxSentenceWeight)
                {
                    yield return current.ToString();
                    current.Clear();
                }
                if (current.Length == 0) current.Append(clause);
                else current.Append(JoinPair(current.ToString(), clause).Substring(current.Length));
            }
            if (current.Length > 0) yield return current.ToString();
        }

        /// <summary>
        /// Splits one clause into chunks whose weight stays within the budget. CJK characters are
        /// cut individually, Latin words are kept whole (only a word longer than the budget is cut
        /// by characters), and zero-weight punctuation stays attached to the preceding chunk.
        /// </summary>
        private static List<string> HardSplitOversized(string text, int maxWeight)
        {
            var pieces = new List<string>();
            var buffer = new StringBuilder();
            var pendingOpening = new StringBuilder();
            var weight = 0;
            var i = 0;
            void Flush()
            {
                var piece = buffer.ToString().Trim();
                buffer.Clear();
                weight = 0;
                if (piece.Length > 0) pieces.Add(piece);
            }
            while (i < text.Length)
            {
                var ch = text[i];
                if (char.IsWhiteSpace(ch)) { i++; continue; }
                if (IsOpeningPunctuation(ch)) { pendingOpening.Append(ch); i++; continue; }
                if (IsClosingPunctuation(ch)) { buffer.Append(ch); i++; continue; }

                string atom;
                if (IsCjkChar(ch))
                {
                    atom = pendingOpening + ch.ToString();
                    pendingOpening.Clear();
                    i++;
                }
                else
                {
                    var start = i;
                    while (i < text.Length)
                    {
                        var c = text[i];
                        if (char.IsWhiteSpace(c) || IsCjkChar(c) || IsOpeningPunctuation(c) || IsClosingPunctuation(c)) break;
                        i++;
                    }
                    if (i == start) { buffer.Append(ch); i++; continue; }
                    atom = pendingOpening + text.Substring(start, i - start);
                    pendingOpening.Clear();
                }

                var atomWeight = Weight(atom);
                if (weight > 0 && weight + atomWeight > maxWeight) Flush();
                if (atomWeight <= maxWeight)
                {
                    if (buffer.Length > 0)
                    {
                        var prev = buffer[buffer.Length - 1];
                        var first = atom[0];
                        if (!IsCjkChar(prev) && !IsCjkChar(first) && !IsCjkPunctuation(prev) && !char.IsPunctuation(first))
                            buffer.Append(' ');
                    }
                    buffer.Append(atom);
                    weight += atomWeight;
                    continue;
                }
                // A single word larger than the whole budget: fall back to character splitting.
                foreach (var part in atom)
                {
                    var partWeight = IsCjkChar(part) ? 2 : (char.IsLetterOrDigit(part) ? 1 : 0);
                    if (weight > 0 && weight + partWeight > maxWeight) Flush();
                    buffer.Append(part);
                    weight += partWeight;
                }
            }
            if (pendingOpening.Length > 0) buffer.Append(pendingOpening);
            Flush();
            return pieces;
        }

        private static bool IsOpeningPunctuation(char ch)
            => ch is '(' or '[' or '{' or '“' or '‘' or '「' or '『' or '（' or '《' or '【';

        private static bool IsClosingPunctuation(char ch)
            => ch is '，' or '。' or '！' or '？' or '、' or '；' or '：' or ',' or '.' or '!' or '?' or ';' or ':'
                or ')' or ']' or '}' or '”' or '’' or '」' or '』' or '）' or '》' or '】' or '…' or '%';

        public static int Weight(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var weight = 0;
            foreach (var ch in text)
            {
                if (IsCjkChar(ch)) weight += 2;
                else if (char.IsLetterOrDigit(ch)) weight += 1;
            }
            return weight;
        }

        private static char NextNonSpace(string text, int index)
        {
            while (index < text.Length && text[index] == ' ') index++;
            return index < text.Length ? text[index] : '\0';
        }

        private static bool IsAbbreviationBeforeDot(StringBuilder buffer)
        {
            // buffer currently ends with '.'
            var end = buffer.Length - 1;
            var start = end - 1;
            while (start >= 0 && (char.IsLetter(buffer[start]) || buffer[start] == '.')) start--;
            if (start + 1 >= end) return false;
            var word = buffer.ToString(start + 1, end - start - 1);
            return Abbreviations.Contains(word);
        }

        public static bool IsStrongTerminator(char ch)
            => ch is '。' or '！' or '？' or '!' or '?' or '；' or ';' or '…';

        public static bool IsSoftTerminator(char ch)
            => ch is '，' or ',' or '、' or '：' or ':';

        public static bool IsTerminator(char ch)
            => IsStrongTerminator(ch) || IsSoftTerminator(ch) || ch == '.';

        private static bool IsClosingQuote(char ch)
            => ch is '”' or '’' or '」' or '』' or '）' or ')' or '】' or '》' or '"';

        public static bool IsCjkChar(char ch)
            => (ch >= 0x3400 && ch <= 0x4DBF)
            || (ch >= 0x4E00 && ch <= 0x9FFF)
            || (ch >= 0xF900 && ch <= 0xFAFF)
            || (ch >= 0x3040 && ch <= 0x30FF)
            || (ch >= 0xAC00 && ch <= 0xD7AF);

        private static bool IsCjkPunctuation(char ch)
            => ch is '，' or '。' or '！' or '？' or '、' or '；' or '：' or '“' or '”' or '‘' or '’'
                or '（' or '）' or '《' or '》' or '「' or '」' or '『' or '』' or '…' or '—';
    }
}
