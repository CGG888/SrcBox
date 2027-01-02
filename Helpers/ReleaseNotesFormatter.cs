using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LibmpvIptvClient.Helpers;

/// <summary>
/// A single release highlight. <see cref="Title"/> is the bold lead-in without Markdown markers and
/// <see cref="Description"/> is the cleaned, possibly truncated remainder after the title separator.
/// </summary>
public sealed class ReleaseHighlight
{
    public string Title { get; set; } = "";

    public string Description { get; set; } = "";
}

/// <summary>
/// Condensed form of a release note page: one summary line, at most a handful of highlights and the URL
/// of the full release page.
/// </summary>
public sealed class ReleaseNotesSummary
{
    public string Summary { get; set; } = "";

    public IReadOnlyList<ReleaseHighlight> Highlights { get; set; } = Array.Empty<ReleaseHighlight>();

    public string ReleasePageUrl { get; set; } = "";
}

/// <summary>
/// Reduces the Markdown release notes published with each version to a one-sentence summary and the core
/// highlights, so an upgrade dialog can show the gist while the full notes stay one click away. The
/// formatter is UI agnostic and best effort: unexpected or malformed input yields an empty summary.
/// </summary>
public static class ReleaseNotesFormatter
{
    // Sections whose names contain one of these markers are never used as highlight sources.
    private static readonly string[] TemplateHeadingKeywords =
    {
        "升级须知", "迁移步骤", "配套资料", "发行物", "构建与发布流程", "反馈渠道", "许可", "签名",
        "已知问题", "使用限制", "API 配置要求", "兼容性", "版本说明",
        "Upgrade Notes", "Migration", "Known Issues", "Package Contents", "Build", "Feedback",
        "License", "Signing", "Compatibility", "Limitations", "Requirements"
    };

    private static readonly string[] HighlightHeadingKeywords = { "Highlights", "亮点", "核心" };

    // Leading text of list items that are template boilerplate rather than a feature highlight.
    private static readonly string[] TemplateItemPrefixes =
    {
        "是否需要升级", "迁移步骤", "升级须知", "配套资料", "发行物", "构建与发布流程", "反馈渠道",
        "签名说明", "API 配置要求", "版本说明",
        "Upgrade Notes", "Migration", "Known Issues", "Package Contents"
    };

    private static readonly Regex AtxHeadingRegex =
        new(@"^(#{1,6})(?:[ \t]+(.*?))?(?:[ \t]+#+)?[ \t]*$", RegexOptions.Compiled);

    private static readonly Regex HorizontalRuleRegex =
        new(@"^(?:(?:\*[ \t]*){3,}|(?:-[ \t]*){3,}|(?:_[ \t]*){3,})$", RegexOptions.Compiled);

    private static readonly Regex HtmlCommentRegex =
        new(@"<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex MarkdownLinkRegex =
        new(@"!?\[([^\]]*)\]\((?:[^()]|\([^()]*\))*\)", RegexOptions.Compiled);

    private static readonly Regex ReferenceLinkRegex =
        new(@"!?\[([^\]]+)\]\[[^\]]*\]", RegexOptions.Compiled);

    private static readonly Regex AutolinkRegex =
        new(@"<((?:https?|ftp|mailto):[^>\s]+)>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex HtmlTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);

    private static readonly Regex MarkdownEscapeRegex =
        new(@"\\([\\`*_{}\[\]()#+\-.!|>~])", RegexOptions.Compiled);

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static readonly Regex LinkOnlyRegex =
        new(@"^!?\[[^\]]*\]\((?:[^()]|\([^()]*\))*\)$", RegexOptions.Compiled);

    private static readonly Regex RawUrlOnlyRegex =
        new(@"^<?(?:https?|ftp)://[^\s>]+>?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ExplanationLabelRegex =
        new(@"^\s*(?:\*\*)?\s*说明\s*(?:\*\*)?\s*[：:]\s*(?:\*\*)?\s*", RegexOptions.Compiled);

    private static readonly Regex AsciiFieldRegex =
        new(@"^[A-Za-z][A-Za-z0-9 ._-]{0,40}[:：]", RegexOptions.Compiled);

    /// <summary>
    /// Builds the summary for the upgrade window from raw Markdown release notes.
    /// </summary>
    /// <param name="notes">Raw Markdown of the release notes; may be null or empty.</param>
    /// <param name="releasePageUrl">URL of the full release page; passed through after trimming.</param>
    /// <param name="maxHighlights">Maximum number of highlights to return.</param>
    /// <param name="maxSummaryLength">Maximum summary length before the trailing ellipsis.</param>
    /// <param name="maxDescriptionLength">Maximum highlight description length before the trailing ellipsis.</param>
    public static ReleaseNotesSummary Format(string? notes, string? releasePageUrl = null,
        int maxHighlights = 5, int maxSummaryLength = 90, int maxDescriptionLength = 64)
    {
        var result = new ReleaseNotesSummary { ReleasePageUrl = (releasePageUrl ?? "").Trim() };
        try
        {
            if (string.IsNullOrWhiteSpace(notes)) return result;

            string normalized = notes.Replace("\uFEFF", "").Replace("\r\n", "\n").Replace('\r', '\n');
            LineInfo[] lines = AnalyzeLines(normalized.Split('\n'));
            List<SectionInfo> sections = BuildSections(lines);

            // Every heading with its own top-level list items. Blocked (blacklisted) sections and their
            // descendants are dropped here, so the selection logic below can stay simple.
            var candidates = new List<SectionItems>();
            foreach (SectionInfo section in sections)
            {
                if (section.IsTitle || section.IsBlocked) continue;
                candidates.Add(new SectionItems(section, ExtractItems(lines, section.BodyStart, section.End)));
            }

            SectionInfo? highlightSection = null;
            foreach (SectionItems candidate in candidates)
            {
                if (!IsHighlightHeading(candidate.Section.Title)) continue;
                highlightSection = candidate.Section;
                break;
            }

            List<ReleaseHighlight> allHighlights = FindHighlights(lines, candidates, maxDescriptionLength);
            result.Highlights = allHighlights.Take(Math.Max(0, maxHighlights)).ToList();
            result.Summary = Truncate(BuildSummary(lines, highlightSection, allHighlights), maxSummaryLength);
            return result;
        }
        catch
        {
            // Release notes are untrusted remote text; never let a parser edge case break the upgrade UI.
            return new ReleaseNotesSummary { ReleasePageUrl = result.ReleasePageUrl };
        }
    }

    // ---------------------------------------------------------------- highlights

    private static List<ReleaseHighlight> FindHighlights(LineInfo[] lines, List<SectionItems> candidates,
        int maxDescriptionLength)
    {
        // 1. A section explicitly named Highlights / 亮点 / 核心.
        foreach (SectionItems candidate in candidates)
        {
            if (!IsHighlightHeading(candidate.Section.Title)) continue;
            List<ReleaseHighlight> parsed = ParseItems(candidate.Items, maxDescriptionLength);
            if (parsed.Count > 0) return parsed;
        }

        // 2. The first regular section that actually contains usable list items.
        foreach (SectionItems candidate in candidates)
        {
            List<ReleaseHighlight> parsed = ParseItems(candidate.Items, maxDescriptionLength);
            if (parsed.Count > 0) return parsed;
        }

        // 3. No usable section at all: fall back to top-level list items across the document.
        return ParseItems(ExtractItems(lines, 0, lines.Length), maxDescriptionLength);
    }

    private static List<ReleaseHighlight> ParseItems(List<RawItem> items, int maxDescriptionLength)
    {
        var parsed = new List<ReleaseHighlight>();
        foreach (RawItem item in items)
        {
            ReleaseHighlight? highlight = ParseHighlight(item.Text, maxDescriptionLength);
            if (highlight != null) parsed.Add(highlight);
        }
        return parsed;
    }

    private static ReleaseHighlight? ParseHighlight(string rawItem, int maxDescriptionLength)
    {
        string item = rawItem.Trim();
        if (item.Length == 0) return null;
        if (IsPureLink(item)) return null;

        string title = "";
        string rest = item;

        // Only a bold lead-in at the very start of the item counts as the title.
        if (item.StartsWith("**", StringComparison.Ordinal))
        {
            int close = item.IndexOf("**", 2, StringComparison.Ordinal);
            if (close > 2)
            {
                string candidateTitle = CleanInline(item.Substring(2, close - 2));
                int afterTitle = close + 2;
                int p = afterTitle;
                while (p < item.Length && char.IsWhiteSpace(item[p])) p++;

                bool hasSeparator = false;
                if (p < item.Length && (item[p] == '：' || item[p] == ':'))
                {
                    hasSeparator = true;
                    p++;
                }
                else if (p < item.Length && IsTitleDash(item[p]))
                {
                    // A dash separates the title when it is spaced ("**T** - d") or followed by a space.
                    bool spaceBefore = p > afterTitle;
                    char next = p + 1 < item.Length ? item[p + 1] : '\0';
                    if (spaceBefore || next == '\0' || char.IsWhiteSpace(next) || item[p] != '-')
                    {
                        hasSeparator = true;
                        p++;
                    }
                }

                if (hasSeparator && candidateTitle.Length > 0)
                {
                    title = candidateTitle;
                    rest = item.Substring(p).TrimStart();
                }
            }
        }

        title = CollapseWhitespace(title).TrimEnd('：', ':', ' ');
        string description = CleanInline(rest);
        if (title.Length == 0 && description.Length == 0) return null;

        string probe = title.Length > 0 ? title + " " + description : description;
        if (IsTemplateItem(probe)) return null;

        description = Truncate(description, maxDescriptionLength);
        if (title.Length == 0 && description.Length == 0) return null;

        return new ReleaseHighlight { Title = title, Description = description };
    }

    private static bool IsTitleDash(char c) => c == '-' || c == '–' || c == '—' || c == '－';

    private static bool IsPureLink(string item)
    {
        string s = item.Trim();
        while (s.Length >= 4 && s.StartsWith("**", StringComparison.Ordinal) && s.EndsWith("**", StringComparison.Ordinal))
        {
            s = s.Substring(2, s.Length - 4).Trim();
        }
        s = s.Trim('`').Trim();
        if (s.Length == 0) return true;
        return LinkOnlyRegex.IsMatch(s) || RawUrlOnlyRegex.IsMatch(s);
    }

    private static bool IsTemplateItem(string text)
    {
        foreach (string prefix in TemplateItemPrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- summary

    private static string BuildSummary(LineInfo[] lines, SectionInfo? highlightSection,
        List<ReleaseHighlight> highlights)
    {
        // 1. The labelled explanation in the leading blockquote.
        string summary = CleanInline(ExtractTopExplanation(lines));

        // 2. The first plain paragraph under a Highlights-style heading.
        if (summary.Length == 0 && highlightSection != null)
        {
            summary = CleanInline(ExtractFirstParagraph(lines, highlightSection.BodyStart, highlightSection.End));
        }

        // 3. The first usable highlight.
        if (summary.Length == 0 && highlights.Count > 0)
        {
            ReleaseHighlight first = highlights[0];
            if (first.Title.Length > 0 && first.Description.Length > 0)
                summary = first.Title + "：" + first.Description;
            else if (first.Title.Length > 0)
                summary = first.Title;
            else
                summary = first.Description;
            summary = CollapseWhitespace(summary);
        }

        // 4. Plain-text notes without any list: the first regular paragraph.
        if (summary.Length == 0)
        {
            summary = CleanInline(ExtractFirstParagraph(lines, 0, lines.Length));
        }

        return summary;
    }

    private static string ExtractTopExplanation(LineInfo[] lines)
    {
        // Only a blockquote directly at the top of the document (optionally after the H1 title) counts.
        int i = 0;
        bool sawTitle = false;
        while (i < lines.Length)
        {
            LineInfo line = lines[i];
            if (line.InFence) return "";
            if (line.IsBlank || line.IsRule)
            {
                i++;
                continue;
            }
            if (line.IsHeading)
            {
                if (!sawTitle && line.HeadingLevel == 1)
                {
                    sawTitle = true;
                    i++;
                    continue;
                }
                return "";
            }
            if (line.IsQuote) break;
            return "";
        }
        if (i >= lines.Length) return "";

        int start = i;
        while (i < lines.Length && lines[i].IsQuote) i++;
        int end = i;

        var quoteLines = new List<string>(end - start);
        for (int k = start; k < end; k++) quoteLines.Add(StripQuoteMarkers(lines[k].Raw));

        for (int k = 0; k < quoteLines.Count; k++)
        {
            Match match = ExplanationLabelRegex.Match(quoteLines[k]);
            if (!match.Success) continue;

            var builder = new StringBuilder(quoteLines[k].Substring(match.Length).Trim());
            for (int j = k + 1; j < quoteLines.Count; j++)
            {
                string next = StripQuoteMarkers(quoteLines[j]).Trim();
                if (next.Length == 0) break;            // an empty ">" line ends the explanation
                if (StartsNewQuoteField(next)) break;   // another labelled field follows
                if (builder.Length > 0) builder.Append(' ');
                builder.Append(next);
            }
            return builder.ToString();
        }
        return "";
    }

    private static bool StartsNewQuoteField(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.Length == 0) return true;
        if (trimmed.StartsWith("**", StringComparison.Ordinal)) return true;

        string plain = trimmed.Replace("**", "").TrimStart();
        if (plain.StartsWith("说明", StringComparison.Ordinal)) return true;
        if (plain.StartsWith("签名", StringComparison.Ordinal)) return true;
        if (plain.StartsWith("注意", StringComparison.Ordinal)) return true;
        if (plain.StartsWith("备注", StringComparison.Ordinal)) return true;
        return AsciiFieldRegex.IsMatch(plain);
    }

    private static string StripQuoteMarkers(string raw)
    {
        string s = raw.TrimStart();
        while (s.Length > 0 && s[0] == '>')
        {
            s = s.Substring(1);
            if (s.Length > 0 && (s[0] == ' ' || s[0] == '\t')) s = s.Substring(1);
            s = s.TrimStart();
        }
        return s;
    }

    private static string ExtractFirstParagraph(LineInfo[] lines, int start, int end)
    {
        bool skipping = false;
        int skipLevel = 0;
        int from = Math.Max(0, start);
        int to = Math.Min(lines.Length, end);

        for (int i = from; i < to; i++)
        {
            LineInfo line = lines[i];
            if (line.InFence) continue;

            if (line.IsHeading)
            {
                if (skipping && line.HeadingLevel <= skipLevel) skipping = false;
                if (!skipping && IsTemplateHeading(line.HeadingText))
                {
                    skipping = true;
                    skipLevel = line.HeadingLevel;
                }
                continue;
            }
            if (skipping) continue;
            if (!IsParagraphLine(line)) continue;

            var paragraph = new StringBuilder(line.Trimmed);
            for (int j = i + 1; j < to && IsParagraphLine(lines[j]); j++)
            {
                paragraph.Append(' ').Append(lines[j].Trimmed);
                i = j;
            }
            return paragraph.ToString();
        }
        return "";
    }

    private static bool IsParagraphLine(LineInfo line)
    {
        if (line.IsBlank || line.InFence || line.IsHeading || line.IsQuote || line.IsRule || line.IsListItem) return false;
        if (line.Indent != 0) return false;
        if (line.Trimmed.StartsWith("|", StringComparison.Ordinal)) return false;      // table row
        if (line.Trimmed.StartsWith("<!--", StringComparison.Ordinal)) return false;   // HTML comment
        return true;
    }

    // ---------------------------------------------------------------- sections and list items

    private static List<SectionInfo> BuildSections(LineInfo[] lines)
    {
        var headingIndices = new List<int>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].IsHeading) headingIndices.Add(i);
        }

        var sections = new List<SectionInfo>(headingIndices.Count);
        for (int k = 0; k < headingIndices.Count; k++)
        {
            int index = headingIndices[k];
            LineInfo heading = lines[index];

            int end = lines.Length;
            for (int j = k + 1; j < headingIndices.Count; j++)
            {
                if (lines[headingIndices[j]].HeadingLevel <= heading.HeadingLevel)
                {
                    end = headingIndices[j];
                    break;
                }
            }

            bool blocked = IsTemplateHeading(heading.HeadingText);
            if (!blocked)
            {
                // A blacklisted ancestor blocks every nested section as well.
                int currentLevel = heading.HeadingLevel;
                for (int j = k - 1; j >= 0; j--)
                {
                    LineInfo ancestor = lines[headingIndices[j]];
                    if (ancestor.HeadingLevel >= currentLevel) continue;
                    if (IsTemplateHeading(ancestor.HeadingText))
                    {
                        blocked = true;
                        break;
                    }
                    currentLevel = ancestor.HeadingLevel;
                    if (currentLevel == 1) break;
                }
            }

            sections.Add(new SectionInfo
            {
                Title = heading.HeadingText,
                HeadingIndex = index,
                BodyStart = index + 1,
                End = end,
                IsTitle = k == 0 && heading.HeadingLevel == 1,
                IsBlocked = blocked
            });
        }
        return sections;
    }

    private static List<RawItem> ExtractItems(LineInfo[] lines, int start, int end)
    {
        var items = new List<RawItem>();
        RawItem? current = null;
        bool skipping = false;
        int skipLevel = 0;
        bool inNestedList = false;

        int from = Math.Max(0, start);
        int to = Math.Min(lines.Length, end);

        for (int i = from; i < to; i++)
        {
            LineInfo line = lines[i];

            if (line.InFence || line.IsBlank)
            {
                FlushItem(items, ref current);
                inNestedList = false;
                continue;
            }
            if (line.IsHeading)
            {
                FlushItem(items, ref current);
                inNestedList = false;
                if (skipping && line.HeadingLevel <= skipLevel) skipping = false;
                if (!skipping && IsTemplateHeading(line.HeadingText))
                {
                    skipping = true;
                    skipLevel = line.HeadingLevel;
                }
                continue;
            }
            if (skipping) continue;

            if (line.IsRule || line.IsQuote)
            {
                FlushItem(items, ref current);
                inNestedList = false;
                continue;
            }
            if (line.IsTopLevelListItem)
            {
                FlushItem(items, ref current);
                inNestedList = false;
                current = new RawItem(line.ListItemText);
                continue;
            }
            if (line.Indent > 0)
            {
                if (line.IsListItem)
                {
                    // Indented list items are children of the current item and are never promoted.
                    inNestedList = current != null;
                    continue;
                }
                if (line.IsIndentedText && current != null && !inNestedList)
                {
                    // Continuation text belongs to the current top-level item.
                    current.Text = (current.Text + " " + line.Trimmed).Trim();
                }
                continue;
            }

            // Any other top-level line (a paragraph, table row, ...) ends the current item.
            FlushItem(items, ref current);
            inNestedList = false;
        }

        FlushItem(items, ref current);
        return items;
    }

    private static void FlushItem(List<RawItem> items, ref RawItem? current)
    {
        if (current == null) return;
        string text = current.Text.Trim();
        if (text.Length > 0) items.Add(new RawItem(text));
        current = null;
    }

    private static bool TryGetListText(string line, out string text)
    {
        text = "";
        if (line.Length == 0) return false;

        if (line[0] == '-' || line[0] == '*' || line[0] == '+' || line[0] == '•')
        {
            if (line.Length > 1 && (line[1] == ' ' || line[1] == '\t'))
            {
                text = line.Substring(2).Trim();
                return true;
            }
            return false;
        }

        if (!char.IsDigit(line[0])) return false;

        int i = 0;
        while (i < line.Length && char.IsDigit(line[i])) i++;
        if (i >= line.Length) return false;

        char marker = line[i];
        if (marker == '.' || marker == ')')
        {
            if (i + 1 < line.Length && (line[i + 1] == ' ' || line[i + 1] == '\t'))
            {
                text = line.Substring(i + 2).Trim();
                return true;
            }
            return false;
        }
        if (marker == '、' || marker == '）' || marker == '．')
        {
            text = line.Substring(i + 1).Trim();
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- line analysis

    private static LineInfo[] AnalyzeLines(string[] rawLines)
    {
        var result = new LineInfo[rawLines.Length];
        bool inFence = false;

        for (int i = 0; i < rawLines.Length; i++)
        {
            string raw = rawLines[i];
            string trimmed = raw.Trim();
            int indent = 0;
            while (indent < raw.Length && (raw[indent] == ' ' || raw[indent] == '\t')) indent++;

            var info = new LineInfo
            {
                Raw = raw,
                Trimmed = trimmed,
                Indent = indent,
                IsBlank = trimmed.Length == 0
            };

            bool fenceMarker = trimmed.StartsWith("```", StringComparison.Ordinal) ||
                               trimmed.StartsWith("~~~", StringComparison.Ordinal);
            if (inFence)
            {
                info.InFence = true;
                if (fenceMarker) inFence = false;
                result[i] = info;
                continue;
            }
            if (fenceMarker)
            {
                inFence = true;
                info.InFence = true;
                result[i] = info;
                continue;
            }

            if (!info.IsBlank)
            {
                if (indent <= 3 && trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    Match heading = AtxHeadingRegex.Match(trimmed);
                    if (heading.Success)
                    {
                        info.IsHeading = true;
                        info.HeadingLevel = heading.Groups[1].Value.Length;
                        info.HeadingText = CleanInline(heading.Groups[2].Success ? heading.Groups[2].Value : "");
                    }
                }

                if (!info.IsHeading)
                {
                    if (trimmed.StartsWith(">", StringComparison.Ordinal))
                    {
                        info.IsQuote = true;
                    }
                    else if (HorizontalRuleRegex.IsMatch(trimmed))
                    {
                        info.IsRule = true;
                    }
                    else if (indent == 0 && TryGetListText(raw, out string topLevelText))
                    {
                        info.IsListItem = true;
                        info.IsTopLevelListItem = true;
                        info.ListItemText = topLevelText;
                    }
                    else if (indent > 0 && TryGetListText(trimmed, out _))
                    {
                        info.IsListItem = true;
                    }
                    else if (indent > 0)
                    {
                        info.IsIndentedText = true;
                    }
                }
            }

            result[i] = info;
        }
        return result;
    }

    private static bool IsTemplateHeading(string heading)
    {
        if (string.IsNullOrEmpty(heading)) return false;
        string cleaned = CleanInline(heading);
        foreach (string keyword in TemplateHeadingKeywords)
        {
            if (cleaned.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    private static bool IsHighlightHeading(string heading)
    {
        if (string.IsNullOrEmpty(heading)) return false;
        string cleaned = CleanInline(heading);
        foreach (string keyword in HighlightHeadingKeywords)
        {
            if (cleaned.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- text helpers

    private static string CleanInline(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text;

        s = HtmlCommentRegex.Replace(s, " ");
        s = MarkdownLinkRegex.Replace(s, "$1");    // [text](url) and ![alt](url) -> text / alt
        s = ReferenceLinkRegex.Replace(s, "$1");   // [text][ref] -> text
        s = AutolinkRegex.Replace(s, "$1");        // <https://...> -> https://...
        s = HtmlTagRegex.Replace(s, " ");          // inline HTML tags
        s = WebUtility.HtmlDecode(s);
        s = HtmlTagRegex.Replace(s, " ");
        s = MarkdownEscapeRegex.Replace(s, "$1");  // \* -> *
        s = s.Replace("`", "");
        s = s.Replace("**", "");
        s = s.Replace(">", " ");
        return CollapseWhitespace(s);
    }

    private static string CollapseWhitespace(string text) => WhitespaceRegex.Replace(text, " ").Trim();

    /// <summary>
    /// Truncates overlong text at the last sentence ending inside the trailing 40% of the budget, otherwise
    /// at the last word boundary, otherwise at the character budget. The result ends with an ellipsis.
    /// </summary>
    private static string Truncate(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0) return "";
        if (text.Length <= maxLength) return text;

        int lower = (int)Math.Floor(maxLength * 0.6);
        if (lower < 0) lower = 0;

        for (int cut = maxLength; cut >= Math.Max(lower, 1); cut--)
        {
            char c = text[cut - 1];
            if (!IsSentenceEnding(c)) continue;

            // ASCII sentence punctuation only counts when it actually closes a sentence.
            if (c == '.' || c == '!' || c == '?' || c == ';')
            {
                char next = text[cut];
                if (!char.IsWhiteSpace(next) && !IsClosingWrapper(next)) continue;
            }

            string prefix = text.Substring(0, cut).TrimEnd();
            if (prefix.Length == 0) continue;
            return prefix + "…";
        }

        // No usable sentence end: break at the last space inside the range, otherwise cut directly.
        for (int i = maxLength - 1; i >= lower; i--)
        {
            if (!char.IsWhiteSpace(text[i])) continue;
            string prefix = text.Substring(0, i).TrimEnd();
            if (prefix.Length > 0) return prefix + "…";
        }

        return text.Substring(0, maxLength).TrimEnd() + "…";
    }

    private static bool IsSentenceEnding(char c)
        => c == '。' || c == '！' || c == '？' || c == '；' || c == '.' || c == '!' || c == '?' || c == ';';

    private static bool IsClosingWrapper(char c)
        => c == '"' || c == '\'' || c == ')' || c == ']' || c == '”' || c == '’' || c == '）' || c == '】' || c == '」';

    // ---------------------------------------------------------------- internal models

    private sealed class LineInfo
    {
        public string Raw { get; set; } = "";
        public string Trimmed { get; set; } = "";
        public int Indent { get; set; }
        public bool IsBlank { get; set; }
        public bool InFence { get; set; }
        public bool IsHeading { get; set; }
        public int HeadingLevel { get; set; }
        public string HeadingText { get; set; } = "";
        public bool IsQuote { get; set; }
        public bool IsRule { get; set; }
        public bool IsListItem { get; set; }
        public bool IsTopLevelListItem { get; set; }
        public string ListItemText { get; set; } = "";
        public bool IsIndentedText { get; set; }
    }

    private sealed class SectionInfo
    {
        public string Title { get; init; } = "";
        public int HeadingIndex { get; init; }
        public int BodyStart { get; init; }
        public int End { get; init; }
        public bool IsTitle { get; init; }
        public bool IsBlocked { get; init; }
    }

    private sealed class SectionItems
    {
        public SectionInfo Section { get; }
        public List<RawItem> Items { get; }

        public SectionItems(SectionInfo section, List<RawItem> items)
        {
            Section = section;
            Items = items;
        }
    }

    private sealed class RawItem
    {
        public string Text { get; set; }

        public RawItem(string text) => Text = text;
    }
}
