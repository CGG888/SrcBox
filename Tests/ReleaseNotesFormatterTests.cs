using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Guards the release-notes condenser used by the upgrade window: the real notes of the current
    /// v1.1.34 line (and the previous v1.1.33 line) must yield a concise, marker-free summary plus 1..5 highlights that never come from
    /// upgrade/signing/migration sections or from indented sub-items.
    /// </summary>
    [TestClass]
    public class ReleaseNotesFormatterTests
    {
        static string? FindRepoRoot()
        {
            // AppContext.BaseDirectory points at the test host output folder, so walk up to the project.
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "LibmpvIptvClient.csproj"))) return dir.FullName;
            }
            return null;
        }

        static string? ReadReleaseNotes(string fileName)
        {
            var root = FindRepoRoot();
            if (root == null) return null;
            var path = Path.Combine(root, "docs", "releases", fileName);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }

        static bool StartsWithListMarker(string text)
        {
            var t = text.TrimStart();
            if (t.Length == 0) return false;
            if (t[0] == '-' || t[0] == '*' || t[0] == '+' || t[0] == '•') return true;

            var i = 0;
            while (i < t.Length && char.IsDigit(t[i])) i++;
            if (i == 0 || i >= t.Length) return false;
            if (t[i] == '、' || t[i] == '）' || t[i] == '．') return true;
            return (t[i] == '.' || t[i] == ')') && i + 1 < t.Length && char.IsWhiteSpace(t[i + 1]);
        }

        // ------------------------------------------------------------ real release notes

        [DataTestMethod]
        [DataRow("v1.1.34.md", "更新下载体验", "更新下载体验")]
        [DataRow("v1.1.33.md", "实时语音转写 + 翻译字幕", "实时语音转写")]
        [DataRow("v1.1.33-beta.3.md", "多屏播放支持硬件解码", "多屏播放体验修复")]
        public void RealReleaseNotes_AreCondensed(string fileName, string expectedFirstTitle, string expectedSummaryFragment)
        {
            var notes = ReadReleaseNotes(fileName);
            if (notes == null) return; // Source tree not available: treat as skipped.

            var result = ReleaseNotesFormatter.Format(notes);

            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Summary), $"{fileName}: summary must not be empty");
            Assert.IsTrue(result.Summary.Length <= 91,
                $"{fileName}: summary length {result.Summary.Length} exceeds maxSummaryLength + 1");
            Assert.IsTrue(result.Summary.Contains(expectedSummaryFragment),
                $"{fileName}: summary should mention '{expectedSummaryFragment}', got: {result.Summary}");
            Assert.IsFalse(result.Summary.Contains("签名说明"), $"{fileName}: signing notice leaked into summary");

            Assert.IsTrue(result.Highlights.Count >= 1 && result.Highlights.Count <= 5,
                $"{fileName}: expected 1..5 highlights, got {result.Highlights.Count}");
            Assert.AreEqual(expectedFirstTitle, result.Highlights[0].Title, $"{fileName}: first highlight");

            var texts = new List<string> { result.Summary };
            foreach (var highlight in result.Highlights)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(highlight.Title), $"{fileName}: highlight title must not be empty");
                Assert.IsFalse(string.IsNullOrWhiteSpace(highlight.Description), $"{fileName}: highlight description must not be empty");
                Assert.IsTrue(highlight.Description.Length <= 65,
                    $"{fileName}: description length {highlight.Description.Length} exceeds maxDescriptionLength + 1");
                texts.Add(highlight.Title);
                texts.Add(highlight.Description);
            }

            foreach (var text in texts)
            {
                Assert.IsFalse(text.Contains("**"), $"{fileName}: markdown bold leaked into: {text}");
                Assert.IsFalse(text.Contains("##"), $"{fileName}: markdown heading leaked into: {text}");
                Assert.IsFalse(text.Contains("]("), $"{fileName}: markdown link leaked into: {text}");
                Assert.IsFalse(text.Contains("---"), $"{fileName}: markdown rule leaked into: {text}");
                Assert.IsFalse(text.Contains('\n') || text.Contains('\r'), $"{fileName}: line break leaked into: {text}");
                Assert.AreEqual(text.Trim(), text, $"{fileName}: leading/trailing whitespace leaked into: {text}");
            }

            var templateWords = new[]
            {
                "升级须知", "迁移步骤", "配套资料", "签名说明", "是否需要升级", "发行物", "反馈渠道",
                "Upgrade Notes", "Migration"
            };
            foreach (var highlight in result.Highlights)
            {
                var combined = highlight.Title + " " + highlight.Description;
                foreach (var word in templateWords)
                {
                    Assert.IsFalse(combined.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0,
                        $"{fileName}: template text '{word}' leaked into highlight: {combined}");
                }
                Assert.IsFalse(StartsWithListMarker(highlight.Title),
                    $"{fileName}: highlight title looks like a list item: {highlight.Title}");
                Assert.IsFalse(StartsWithListMarker(highlight.Description),
                    $"{fileName}: highlight description looks like a list item: {highlight.Description}");
            }
        }

        [TestMethod]
        public void RealBetaNotes_DoNotPromoteNestedSubItems()
        {
            var notes = ReadReleaseNotes("v1.1.33-beta.3.md");
            if (notes == null) return;

            var result = ReleaseNotesFormatter.Format(notes);
            var combined = string.Join("\n", result.Highlights.Select(h => h.Title + " " + h.Description));

            // These strings only exist in indented child bullets of the beta.3 notes.
            Assert.IsFalse(combined.Contains("跟随上方全局「解码器」设置"), "Nested child items leaked into highlights");
            Assert.IsFalse(combined.Contains("自动（默认）"), "Nested child items leaked into highlights");
            Assert.IsFalse(combined.Contains("固定使用原有软件解码管线"), "Nested child items leaked into highlights");
        }

        // ------------------------------------------------------------ summary

        [TestMethod]
        public void ExplanationOnly_WithoutList_ReturnsSummaryAndNoHighlights()
        {
            string notes = """
                # v1.2.0 Release Notes

                > **Release Date:** 2027-02-01
                >
                > **说明：** 本版只修复了一个启动崩溃问题。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual("本版只修复了一个启动崩溃问题。", result.Summary);
            Assert.AreEqual(0, result.Highlights.Count);
            Assert.AreEqual("", result.ReleasePageUrl);
        }

        [DataTestMethod]
        [DataRow("> **说明：** ASCII 冒号测试。", "ASCII 冒号测试。")]
        [DataRow("> 说明：无加粗说明测试。", "无加粗说明测试。")]
        [DataRow("> **说明**: 英文冒号测试。", "英文冒号测试。")]
        public void ExplanationLabelVariants_AreRecognized(string notes, string expected)
        {
            var result = ReleaseNotesFormatter.Format(notes);
            Assert.AreEqual(expected, result.Summary);
        }

        [TestMethod]
        public void TopExplanation_IsCleanedOfMarkdown()
        {
            string notes = """
                # v1.2.0

                > **说明：** 修复了 [启动崩溃](https://example.com/issues/1)，并改进 `dotnet test` 与 **性能**。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual("修复了 启动崩溃，并改进 dotnet test 与 性能。", result.Summary);
            Assert.AreEqual(0, result.Highlights.Count);
        }

        [TestMethod]
        public void TopExplanation_SpansFollowingQuoteLines_ButStopsAtNextField()
        {
            string notes = """
                # v1.2.0 Release Notes

                > **Release Date:** 2027-02-01
                >
                > **说明：** 第一行说明，
                > 第二行说明。
                >
                > **签名说明：** 不应进入摘要。
                >
                > **说明：** 第二条说明不应覆盖第一条。

                ## Highlights

                1. **亮点**：描述。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual("第一行说明， 第二行说明。", result.Summary);
            Assert.IsFalse(result.Summary.Contains("签名"));
            Assert.IsFalse(result.Summary.Contains("第二条"));
            Assert.AreEqual(1, result.Highlights.Count);
        }

        [TestMethod]
        public void Summary_FallsBackToFirstHighlightsParagraph()
        {
            string notes = """
                # v1.2.0 Release Notes

                > **Release Date:** 2027-02-01
                > **Version Type:** Stable

                ## Highlights

                本版聚焦性能与稳定性。

                1. **性能**：启动更快。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual("本版聚焦性能与稳定性。", result.Summary);
            Assert.AreEqual(1, result.Highlights.Count);
            Assert.AreEqual("性能", result.Highlights[0].Title);
        }

        [TestMethod]
        public void PlainText_WithoutList_UsesFirstParagraphAsSummary()
        {
            string notes = "本版本只包含底层重构，没有界面变化。\n\n第二段不应成为摘要。";
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual("本版本只包含底层重构，没有界面变化。", result.Summary);
            Assert.AreEqual(0, result.Highlights.Count);

            string withTitle = "# v1.2.0 Release Notes\n\n本版本只包含底层重构。";
            Assert.AreEqual("本版本只包含底层重构。", ReleaseNotesFormatter.Format(withTitle).Summary);
        }

        [TestMethod]
        public void NullEmptyAndWhitespaceInputs_ReturnEmptyResults()
        {
            string?[] inputs = { null, "", "   ", "\r\n\t", "\n\n" };
            foreach (var notes in inputs)
            {
                var result = ReleaseNotesFormatter.Format(notes, " https://example.com/releases ");

                Assert.AreEqual("", result.Summary);
                Assert.AreEqual(0, result.Highlights.Count);
                Assert.AreEqual("https://example.com/releases", result.ReleasePageUrl);
            }
        }

        [TestMethod]
        public void ReleasePageUrl_IsTrimmedAndPassedThrough()
        {
            var withNotes = ReleaseNotesFormatter.Format(
                "# v1.2.0\n\n> **说明：** 小修复。", "  https://github.com/CGG888/SrcBox/releases/tag/v1.2.0  ");
            Assert.AreEqual("https://github.com/CGG888/SrcBox/releases/tag/v1.2.0", withNotes.ReleasePageUrl);
            Assert.AreEqual("小修复。", withNotes.Summary);

            var empty = ReleaseNotesFormatter.Format(null, "\thttps://example.com/releases\n");
            Assert.AreEqual("https://example.com/releases", empty.ReleasePageUrl);
            Assert.AreEqual("", empty.Summary);
            Assert.AreEqual(0, empty.Highlights.Count);

            var noUrl = ReleaseNotesFormatter.Format("> **说明：** 只有说明。");
            Assert.AreEqual("", noUrl.ReleasePageUrl);
        }

        [TestMethod]
        public void ByteOrderMark_IsIgnored()
        {
            string notes = "\uFEFF# v1.2.0 Release Notes\n\n> **说明：** 带 BOM 的说明。";
            var result = ReleaseNotesFormatter.Format(notes);
            Assert.AreEqual("带 BOM 的说明。", result.Summary);
        }

        // ------------------------------------------------------------ highlights

        [TestMethod]
        public void HighlightsSection_SkipsNestedItems()
        {
            string notes = """
                # v1.2.0 Release Notes

                ## Highlights

                1. **多屏解码**：支持硬件解码。
                   - **自动模式**：默认开启。
                     - 更深层的子项。
                   - **手动模式**：固定硬件。
                2. **音量统一**：所有画面同步音量。
                   - 不应出现的嵌套说明。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(2, result.Highlights.Count);
            Assert.AreEqual("多屏解码", result.Highlights[0].Title);
            Assert.AreEqual("支持硬件解码。", result.Highlights[0].Description);
            Assert.AreEqual("音量统一", result.Highlights[1].Title);
            Assert.AreEqual("所有画面同步音量。", result.Highlights[1].Description);
            Assert.AreEqual("多屏解码：支持硬件解码。", result.Summary);

            string combined = string.Join("\n", result.Highlights.Select(h => h.Title + " " + h.Description));
            Assert.IsFalse(combined.Contains("自动模式"));
            Assert.IsFalse(combined.Contains("手动模式"));
            Assert.IsFalse(combined.Contains("不应出现"));
            Assert.IsFalse(combined.Contains("更深层"));
        }

        [TestMethod]
        public void FallsBackToFirstNonBlacklistedSection_WhenHighlightsSectionIsMissing()
        {
            string notes = """
                # v1.2.0 Release Notes

                ## 升级须知（请先阅读）

                - **是否需要升级**：建议升级。
                - 迁移步骤：先关闭程序。
                - **签名说明**：未签名。

                ## 一、实时字幕（来自 v1.2.0-beta.1）

                1. **本地转写**：本地模型实时转写。
                2. **流式译文**：支持流式翻译。

                ## 二、翻译接入能力

                1. **百度翻译**：新增百度翻译。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(2, result.Highlights.Count);
            Assert.AreEqual("本地转写", result.Highlights[0].Title);
            Assert.AreEqual("本地模型实时转写。", result.Highlights[0].Description);
            Assert.AreEqual("流式译文", result.Highlights[1].Title);
            Assert.IsTrue(result.Summary.StartsWith("本地转写"));

            string combined = string.Join("\n", result.Highlights.Select(h => h.Title + " " + h.Description));
            Assert.IsFalse(combined.Contains("升级须知"));
            Assert.IsFalse(combined.Contains("是否需要升级"));
            Assert.IsFalse(combined.Contains("签名说明"));
            Assert.IsFalse(combined.Contains("百度翻译"));
        }

        [TestMethod]
        public void BlacklistedSections_AreSkippedEntirely()
        {
            string notes = """
                # v1.2.0

                ## 升级须知

                ### 是否需要升级

                - **是否需要升级**：建议所有用户升级。
                - **迁移步骤**：先关闭程序。

                ## 配套资料说明

                - **发行物**：安装包与便携包。
                - 反馈渠道：GitHub Issues。

                ## 已知问题

                - **实时字幕**：极低音量下可能漏识别。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(0, result.Highlights.Count);
            Assert.AreEqual("", result.Summary);
        }

        [TestMethod]
        public void TemplateListItems_AreFiltered_WhenFallingBackToWholeDocument()
        {
            string notes = """
                - **是否需要升级**：建议升级。
                - **真正的亮点**：修复了崩溃问题。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(1, result.Highlights.Count);
            Assert.AreEqual("真正的亮点", result.Highlights[0].Title);
            Assert.AreEqual("修复了崩溃问题。", result.Highlights[0].Description);
            Assert.AreEqual("真正的亮点：修复了崩溃问题。", result.Summary);
        }

        [TestMethod]
        public void BoldLeadIn_SeparatorVariants_AreParsed()
        {
            string notes = """
                # v1.2.0

                ## Highlights

                1. **标题一**：描述一
                2. **标题二**: 描述二
                3. **标题三** - 描述三
                4. 普通条目没有加粗引导
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(4, result.Highlights.Count);
            Assert.AreEqual("标题一", result.Highlights[0].Title);
            Assert.AreEqual("描述一", result.Highlights[0].Description);
            Assert.AreEqual("标题二", result.Highlights[1].Title);
            Assert.AreEqual("描述二", result.Highlights[1].Description);
            Assert.AreEqual("标题三", result.Highlights[2].Title);
            Assert.AreEqual("描述三", result.Highlights[2].Description);
            Assert.AreEqual("", result.Highlights[3].Title);
            Assert.AreEqual("普通条目没有加粗引导", result.Highlights[3].Description);
        }

        [TestMethod]
        public void IndentedContinuation_IsAppendedToCurrentItem()
        {
            string notes = """
                # v1.2.0

                ## Highlights

                - **第一项**：第一行
                  第二行续写
                - 第二项
                  带续行的第二项
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(2, result.Highlights.Count);
            Assert.AreEqual("第一项", result.Highlights[0].Title);
            Assert.AreEqual("第一行 第二行续写", result.Highlights[0].Description);
            Assert.AreEqual("", result.Highlights[1].Title);
            Assert.AreEqual("第二项 带续行的第二项", result.Highlights[1].Description);
        }

        [TestMethod]
        public void MarkdownLinksInlineCodeAndHtml_AreCleaned()
        {
            string notes = """
                # v1.2.0 Release Notes

                ## Highlights

                1. **链接与代码**：查看 [发布页](https://example.com/release) 并运行 `dotnet test`，参见 <b>粗体</b> 与 **强调**。
                2. **符号清理**：路径 `C:\Temp` 与 a > b 均不保留标记。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(2, result.Highlights.Count);
            var first = result.Highlights[0];
            Assert.AreEqual("链接与代码", first.Title);
            Assert.AreEqual("查看 发布页 并运行 dotnet test，参见 粗体 与 强调。", first.Description);
            Assert.AreEqual("符号清理", result.Highlights[1].Title);
            Assert.AreEqual("路径 C:\\Temp 与 a b 均不保留标记。", result.Highlights[1].Description);

            foreach (var text in new[] { first.Title, first.Description, result.Highlights[1].Title, result.Highlights[1].Description })
            {
                Assert.IsFalse(text.Contains("]("), $"link syntax leaked into: {text}");
                Assert.IsFalse(text.Contains("**"), $"bold marker leaked into: {text}");
                Assert.IsFalse(text.Contains("`"), $"code marker leaked into: {text}");
                Assert.IsFalse(text.Contains("<b>"), $"html tag leaked into: {text}");
                Assert.IsFalse(text.Contains(">"), $"blockquote marker leaked into: {text}");
            }
        }

        [TestMethod]
        public void PureLinksAndEmptyItems_AreFiltered()
        {
            string notes = """
                # v1.2.0

                ## Highlights

                - [发布页](https://example.com/release)
                - https://example.com/notes
                -
                - **有效项**：保留。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(1, result.Highlights.Count);
            Assert.AreEqual("有效项", result.Highlights[0].Title);
            Assert.AreEqual("保留。", result.Highlights[0].Description);
        }

        [TestMethod]
        public void FencedCodeBlocks_AreIgnored()
        {
            string notes = """
                # v1.2.0

                ## Highlights

                ```markdown
                1. **这不是亮点**：代码示例。
                ```

                1. **真实亮点**：保留。
                """;
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(1, result.Highlights.Count);
            Assert.AreEqual("真实亮点", result.Highlights[0].Title);
            Assert.AreEqual("保留。", result.Highlights[0].Description);
        }

        // ------------------------------------------------------------ limits and truncation

        [TestMethod]
        public void LongSummary_IsTruncatedAtSentenceBoundaryOrDirectly()
        {
            string noPunctuation = "# v1.2.0\n\n> **说明：** " + new string('甲', 120);
            var direct = ReleaseNotesFormatter.Format(noPunctuation);
            Assert.AreEqual(new string('甲', 90) + "…", direct.Summary);
            Assert.AreEqual(91, direct.Summary.Length);

            string punctuated = "# v1.2.0\n\n> **说明：** " + new string('甲', 60) + "。" + new string('乙', 60);
            var sentence = ReleaseNotesFormatter.Format(punctuated);
            Assert.AreEqual(new string('甲', 60) + "。…", sentence.Summary);
            Assert.IsTrue(sentence.Summary.EndsWith("…"));

            var smaller = ReleaseNotesFormatter.Format(noPunctuation, maxSummaryLength: 10);
            Assert.AreEqual(new string('甲', 10) + "…", smaller.Summary);
        }

        [TestMethod]
        public void LongDescription_IsTruncatedWithEllipsis()
        {
            string notes = "# v1.2.0\n\n## Highlights\n\n1. **长描述**：" + new string('长', 100);
            var result = ReleaseNotesFormatter.Format(notes);

            Assert.AreEqual(1, result.Highlights.Count);
            Assert.AreEqual("长描述", result.Highlights[0].Title);
            Assert.AreEqual(new string('长', 64) + "…", result.Highlights[0].Description);
            Assert.AreEqual(65, result.Highlights[0].Description.Length);
        }

        [TestMethod]
        public void UntitledItem_UsesWholeTextAgainstDescriptionLimit()
        {
            string notes = "# v1.2.0\n\n## Highlights\n\n- " + new string('无', 50);
            var result = ReleaseNotesFormatter.Format(notes, maxDescriptionLength: 20);

            Assert.AreEqual(1, result.Highlights.Count);
            Assert.AreEqual("", result.Highlights[0].Title);
            Assert.AreEqual(new string('无', 20) + "…", result.Highlights[0].Description);
        }

        [TestMethod]
        public void EnglishText_BreaksAtWordBoundary()
        {
            string notes = "# v1.2.0\n\n## Highlights\n\n- alpha beta gamma delta epsilon zeta eta theta";
            var result = ReleaseNotesFormatter.Format(notes, maxDescriptionLength: 20);

            Assert.AreEqual(1, result.Highlights.Count);
            Assert.AreEqual("", result.Highlights[0].Title);
            Assert.AreEqual("alpha beta gamma…", result.Highlights[0].Description);
        }

        [TestMethod]
        public void MaxHighlights_AndInvalidLimits_AreRespected()
        {
            string body = string.Join("\n", Enumerable.Range(1, 8).Select(i => $"{i}. **条目{i}**：描述{i}。"));
            string notes = "# v1.2.0\n\n## Highlights\n\n" + body;

            var byDefault = ReleaseNotesFormatter.Format(notes);
            Assert.AreEqual(5, byDefault.Highlights.Count);
            Assert.AreEqual("条目1", byDefault.Highlights[0].Title);
            Assert.AreEqual("条目5", byDefault.Highlights[4].Title);

            var limited = ReleaseNotesFormatter.Format(notes, maxHighlights: 2);
            Assert.AreEqual(2, limited.Highlights.Count);
            Assert.AreEqual("条目2", limited.Highlights[1].Title);

            var zero = ReleaseNotesFormatter.Format(notes, maxHighlights: 0);
            Assert.AreEqual(0, zero.Highlights.Count);
            Assert.AreEqual("条目1：描述1。", zero.Summary);

            var negative = ReleaseNotesFormatter.Format(notes, maxHighlights: -3, maxSummaryLength: 0, maxDescriptionLength: 0);
            Assert.AreEqual(0, negative.Highlights.Count);
            Assert.AreEqual("", negative.Summary);
        }

        [TestMethod]
        public void EnglishReleaseNotes_AreCondensed()
        {
            string notes = """
                # v1.2.0 Release Notes

                > **Release Date:** 2027-02-01
                > **Version Type:** Stable

                ## Highlights

                This release focuses on playback stability and faster startup.

                1. **Faster startup**: The player now starts in under one second.
                2. **Better reconnect**: Live streams recover automatically after a drop.
                3. **Stable resizing**: The window no longer jumps while resizing.
                """;
            var result = ReleaseNotesFormatter.Format(notes, "https://example.com/releases/v1.2.0");

            Assert.AreEqual("This release focuses on playback stability and faster startup.", result.Summary);
            Assert.AreEqual(3, result.Highlights.Count);
            Assert.AreEqual("Faster startup", result.Highlights[0].Title);
            Assert.AreEqual("The player now starts in under one second.", result.Highlights[0].Description);
            Assert.AreEqual("Better reconnect", result.Highlights[1].Title);
            Assert.AreEqual("Live streams recover automatically after a drop.", result.Highlights[1].Description);
            Assert.AreEqual("Stable resizing", result.Highlights[2].Title);
            Assert.AreEqual("The window no longer jumps while resizing.", result.Highlights[2].Description);
            Assert.AreEqual("https://example.com/releases/v1.2.0", result.ReleasePageUrl);
        }

        [TestMethod]
        public void Api_DefaultValues_AreEmpty()
        {
            var highlight = new ReleaseHighlight();
            Assert.AreEqual("", highlight.Title);
            Assert.AreEqual("", highlight.Description);

            var summary = new ReleaseNotesSummary();
            Assert.AreEqual("", summary.Summary);
            Assert.AreEqual(0, summary.Highlights.Count);
            Assert.AreEqual("", summary.ReleasePageUrl);
        }
    }
}
