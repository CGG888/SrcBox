using System;
using System.Collections.Generic;
using System.Text;

namespace LibmpvIptvClient.Helpers
{
    /// <summary>
    /// Breaks subtitle text into lines at natural word / punctuation boundaries. Latin words are
    /// kept intact, CJK punctuation never starts a line, and multi-line output is balanced across
    /// the available width. The width measurement is injectable so the logic is unit-testable.
    /// </summary>
    public static class SubtitleLineBreaker
    {
        private sealed class Unit
        {
            public string Text = "";
            public bool SpaceBefore;
            public bool HardBreakBefore;
        }

        public static List<string> Wrap(string? text, int maxLines, double maxWidth, Func<string, double> measure)
        {
            var lines = new List<string>();
            if (string.IsNullOrWhiteSpace(text) || measure == null) return lines;
            maxLines = Math.Clamp(maxLines, 1, 4);
            maxWidth = Math.Max(10, maxWidth);

            var units = Tokenize(text);
            if (units.Count == 0) return lines;
            units = SplitOversizedUnits(units, maxWidth, measure);

            // Hard line breaks split the text into independent paragraphs.
            var paragraphs = new List<List<Unit>>();
            var current = new List<Unit>();
            foreach (var unit in units)
            {
                if (unit.HardBreakBefore && current.Count > 0)
                {
                    paragraphs.Add(current);
                    current = new List<Unit>();
                    unit.HardBreakBefore = false;
                }
                if (unit.Text.Length > 0)
                {
                    var copy = new Unit { Text = unit.Text, SpaceBefore = current.Count > 0 && unit.SpaceBefore };
                    current.Add(copy);
                }
            }
            if (current.Count > 0) paragraphs.Add(current);

            foreach (var paragraph in paragraphs)
            {
                if (lines.Count >= maxLines) break;
                var wrapped = WrapParagraph(paragraph, maxLines - lines.Count, maxWidth, measure);
                lines.AddRange(wrapped);
            }
            return lines;
        }

        private static List<string> WrapParagraph(List<Unit> units, int maxLines, double maxWidth, Func<string, double> measure)
        {
            var greedy = GreedyLines(units, maxWidth, measure);
            if (greedy.Count <= maxLines)
            {
                if (greedy.Count <= 1) return greedy;
                return BalancedLines(units, greedy.Count, maxWidth, measure);
            }

            // Too many lines for the configured limit: keep the leading full units and trim cleanly.
            var result = new List<string>();
            var index = 0;
            for (var line = 0; line < maxLines && index < units.Count; line++)
            {
                var lineUnits = new List<Unit>();
                while (index < units.Count)
                {
                    if (lineUnits.Count > 0)
                    {
                        var candidate = Combine(lineUnits, units[index]);
                        if (measure(Join(candidate)) > maxWidth) break;
                    }
                    lineUnits.Add(units[index]);
                    index++;
                }
                if (lineUnits.Count == 0) lineUnits.Add(units[index++]);
                var text = Join(lineUnits);
                if (line == maxLines - 1 && index < units.Count)
                    text = AppendEllipsis(text, lineUnits, maxWidth, measure);
                result.Add(text.Trim());
            }
            return result;
        }

        private static string AppendEllipsis(string text, List<Unit> lineUnits, double maxWidth, Func<string, double> measure)
        {
            const string ellipsis = "…";
            if (measure(text + ellipsis) <= maxWidth) return text + ellipsis;
            for (var drop = lineUnits.Count - 1; drop >= 0; drop--)
            {
                var trimmed = Join(lineUnits.GetRange(0, drop)) + ellipsis;
                if (trimmed.Length > ellipsis.Length && measure(trimmed) <= maxWidth)
                    return trimmed;
            }
            return ellipsis;
        }

        private static List<Unit> Combine(List<Unit> existing, Unit next)
        {
            var copy = new List<Unit>(existing.Count + 1);
            copy.AddRange(existing);
            copy.Add(new Unit { Text = next.Text, SpaceBefore = next.SpaceBefore });
            return copy;
        }

        private static List<string> GreedyLines(List<Unit> units, double maxWidth, Func<string, double> measure)
        {
            var lines = new List<string>();
            var line = new List<Unit>();
            foreach (var unit in units)
            {
                if (line.Count == 0)
                {
                    line.Add(unit);
                    continue;
                }
                var candidate = Combine(line, unit);
                if (measure(Join(candidate)) <= maxWidth)
                {
                    line = candidate;
                }
                else
                {
                    lines.Add(Join(line).Trim());
                    line = new List<Unit> { new() { Text = unit.Text } };
                }
            }
            if (line.Count > 0) lines.Add(Join(line).Trim());
            return lines;
        }

        private static List<string> BalancedLines(List<Unit> units, int lineCount, double maxWidth, Func<string, double> measure)
        {
            var n = units.Count;
            var k = Math.Min(lineCount, n);
            var maxCost = 0.0;
            var rangeWidth = new double[n, n + 1];
            for (var i = 0; i < n; i++)
            {
                for (var j = i + 1; j <= n; j++)
                {
                    var width = measure(Join(units.GetRange(i, j - i)));
                    rangeWidth[i, j] = width;
                    if (width > maxCost) maxCost = width;
                }
            }
            var scale = Math.Max(1.0, maxCost * maxCost);
            var dp = new double[k + 1, n + 1];
            var next = new int[k + 1, n + 1];
            for (var line = 0; line <= k; line++)
                for (var i = 0; i <= n; i++)
                    dp[line, i] = double.PositiveInfinity;
            dp[0, 0] = 0;
            for (var line = 1; line <= k; line++)
            {
                for (var end = 1; end <= n; end++)
                {
                    for (var start = line - 1; start < end; start++)
                    {
                        if (double.IsInfinity(dp[line - 1, start])) continue;
                        var width = rangeWidth[start, end];
                        var overflow = Math.Max(0, width - maxWidth);
                        var slack = Math.Max(0, maxWidth - width);
                        var cost = dp[line - 1, start]
                            + (slack * slack) / scale * 4.0
                            + overflow * overflow * 1000.0
                            + (end < n ? BreakCost(units[end - 1], units[end]) : 0);
                        if (cost < dp[line, end])
                        {
                            dp[line, end] = cost;
                            next[line, end] = start;
                        }
                    }
                }
            }

            if (double.IsInfinity(dp[k, n])) return GreedyLines(units, maxWidth, measure);
            var lines = new List<string>(k);
            var position = n;
            for (var line = k; line >= 1; line--)
            {
                var start = next[line, position];
                if (start < 0) start = 0;
                lines.Add(Join(units.GetRange(start, position - start)).Trim());
                position = start;
            }
            lines.Reverse();
            return lines;
        }

        private static double BreakCost(Unit left, Unit right)
        {
            var last = left.Text.Length > 0 ? left.Text[left.Text.Length - 1] : '\0';
            if (last is '。' or '！' or '？' or '!' or '?' or '；' or ';' or '…' or '.') return 0;
            if (last is '，' or ',' or '、' or '：' or ':' or '—') return 2;
            if (right.SpaceBefore) return 12;
            if (SubtitleTextSegmenterShim.IsCjk(last) || SubtitleTextSegmenterShim.IsCjk(right.Text[0])) return 35;
            return 25;
        }

        private static List<Unit> SplitOversizedUnits(List<Unit> units, double maxWidth, Func<string, double> measure)
        {
            var result = new List<Unit>(units.Count);
            foreach (var unit in units)
            {
                if (unit.Text.Length <= 1 || measure(unit.Text) <= maxWidth)
                {
                    result.Add(unit);
                    continue;
                }
                var offset = 0;
                var first = true;
                while (offset < unit.Text.Length)
                {
                    var length = 1;
                    var lo = 1;
                    var hi = unit.Text.Length - offset;
                    while (lo <= hi)
                    {
                        var mid = (lo + hi) / 2;
                        if (measure(unit.Text.Substring(offset, mid)) <= maxWidth)
                        {
                            length = mid;
                            lo = mid + 1;
                        }
                        else
                        {
                            hi = mid - 1;
                        }
                    }
                    var piece = unit.Text.Substring(offset, length);
                    result.Add(new Unit
                    {
                        Text = piece,
                        SpaceBefore = !first && unit.SpaceBefore,
                        HardBreakBefore = first && unit.HardBreakBefore
                    });
                    offset += length;
                    first = false;
                }
            }
            return result;
        }

        private static List<Unit> Tokenize(string text)
        {
            var units = new List<Unit>();
            var pendingOpening = new StringBuilder();
            var spaceBeforeNext = false;
            var hardBreakNext = false;
            var i = 0;
            while (i < text.Length)
            {
                var ch = text[i];
                if (ch == '\r') { i++; continue; }
                if (ch == '\n')
                {
                    hardBreakNext = true;
                    spaceBeforeNext = false;
                    i++;
                    continue;
                }
                if (char.IsWhiteSpace(ch))
                {
                    if (units.Count > 0) spaceBeforeNext = true;
                    i++;
                    continue;
                }
                if (IsClosingPunctuation(ch))
                {
                    if (units.Count > 0)
                    {
                        units[units.Count - 1].Text += ch;
                    }
                    else
                    {
                        pendingOpening.Append(ch);
                    }
                    i++;
                    continue;
                }
                if (IsOpeningPunctuation(ch))
                {
                    pendingOpening.Append(ch);
                    i++;
                    continue;
                }
                if (IsCjkChar(ch))
                {
                    units.Add(new Unit
                    {
                        Text = pendingOpening.ToString() + ch,
                        SpaceBefore = spaceBeforeNext,
                        HardBreakBefore = hardBreakNext
                    });
                    pendingOpening.Clear();
                    spaceBeforeNext = false;
                    hardBreakNext = false;
                    i++;
                    continue;
                }

                var start = i;
                while (i < text.Length)
                {
                    var c = text[i];
                    if (char.IsWhiteSpace(c) || c == '\r' || c == '\n' || IsCjkChar(c)
                        || IsOpeningPunctuation(c) || IsClosingPunctuation(c))
                    {
                        // Keep decimal separators and contractions inside a word.
                        if (i > start && IsClosingPunctuation(c) && IsInnerPunctuation(text, i))
                        {
                            i++;
                            continue;
                        }
                        break;
                    }
                    i++;
                }
                if (i == start)
                {
                    pendingOpening.Append(ch);
                    i++;
                    continue;
                }
                var word = text.Substring(start, i - start);
                units.Add(new Unit
                {
                    Text = pendingOpening + word,
                    SpaceBefore = spaceBeforeNext,
                    HardBreakBefore = hardBreakNext
                });
                pendingOpening.Clear();
                spaceBeforeNext = false;
                hardBreakNext = false;
            }

            if (pendingOpening.Length > 0)
            {
                if (units.Count > 0) units[units.Count - 1].Text += pendingOpening.ToString();
                else units.Add(new Unit { Text = pendingOpening.ToString() });
            }
            return units;
        }

        private static bool IsInnerPunctuation(string text, int index)
        {
            var ch = text[index];
            if (ch != '.' && ch != ',' && ch != '\'' && ch != '’' && ch != '-') return false;
            if (index <= 0 || index + 1 >= text.Length) return false;
            var prev = text[index - 1];
            var next = text[index + 1];
            return char.IsLetterOrDigit(prev) && char.IsLetterOrDigit(next);
        }

        private static string Join(IEnumerable<Unit> units)
        {
            var sb = new StringBuilder();
            var first = true;
            foreach (var unit in units)
            {
                if (!first && unit.SpaceBefore) sb.Append(' ');
                sb.Append(unit.Text);
                first = false;
            }
            return sb.ToString();
        }

        private static bool IsCjkChar(char ch) => SubtitleTextSegmenterShim.IsCjk(ch);

        private static bool IsOpeningPunctuation(char ch)
            => ch is '(' or '[' or '{' or '“' or '‘' or '「' or '『' or '（' or '《' or '【';

        private static bool IsClosingPunctuation(char ch)
            => ch is '，' or '。' or '！' or '？' or '、' or '；' or '：' or ',' or '.' or '!' or '?' or ';' or ':'
                or ')' or ']' or '}' or '”' or '’' or '」' or '』' or '）' or '》' or '】' or '…' or '%';
    }

    /// <summary>Small bridge so the breaker does not depend on localization or translation types.</summary>
    internal static class SubtitleTextSegmenterShim
    {
        public static bool IsCjk(char ch)
            => (ch >= 0x3400 && ch <= 0x4DBF)
            || (ch >= 0x4E00 && ch <= 0x9FFF)
            || (ch >= 0xF900 && ch <= 0xFAFF)
            || (ch >= 0x3040 && ch <= 0x30FF)
            || (ch >= 0xAC00 && ch <= 0xD7AF);
    }
}
