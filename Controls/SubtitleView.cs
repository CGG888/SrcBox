using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LibmpvIptvClient.Helpers;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace LibmpvIptvClient.Controls
{
    /// <summary>
    /// Renders one subtitle card with an outlined font (WPF TextBlock has no native outline),
    /// independent typography/background blocks for the translated and original text lines and an
    /// optional status badge. Line breaks follow punctuation / word boundaries through
    /// <see cref="SubtitleLineBreaker"/>. Used by both the settings live preview and the Popup.
    /// </summary>
    public sealed class SubtitleView : FrameworkElement
    {
        private SubtitleStyleConfig _style = new SubtitleStyleConfig();
        private string _translatedText = "";
        private string _originalText = "";
        private string _statusText = "";
        private bool _showOriginal;
        private bool _isFallback;
        private int _pageIndex;
        private int _pageCount = 1;
        private List<string> _pageReadingTexts = new();
        private Layout? _cachedLayout;
        private double _cachedWidth = double.NaN;
        private double _cachedDpi = double.NaN;
        private bool _layoutDirty = true;

        public SubtitleStyleConfig SubtitleStyle => _style;
        public string TranslatedText => _translatedText;
        public string OriginalText => _originalText;
        public string StatusText => _statusText;
        public bool ShowOriginal => _showOriginal;
        public bool IsFallback => _isFallback;

        /// <summary>Currently rendered page of the wrapped card (0-based, clamped to PageCount).</summary>
        public int PageIndex => _pageIndex;

        /// <summary>Number of pages the current text needs at the configured MaxLines.</summary>
        public int PageCount => Math.Max(1, _pageCount);

        /// <summary>Text shown on a page, used to size its reading hold time.</summary>
        public string PageReadingText(int pageIndex)
        {
            if (pageIndex < 0 || pageIndex >= _pageReadingTexts.Count) return "";
            return _pageReadingTexts[pageIndex];
        }

        /// <summary>
        /// Requests a page of the current card; the upper bound is clamped during the next layout
        /// pass once the new text's page count is known. Returns true when the request changed.
        /// </summary>
        public bool SetPage(int pageIndex)
        {
            var requested = Math.Max(0, pageIndex);
            if (requested == _pageIndex) return false;
            Diagnostics.Logger.Debug($"[Subtitle] 字幕卡片翻页 page={requested}/{Math.Max(1, _pageCount)}");
            _pageIndex = requested;
            _layoutDirty = true;
            InvalidateMeasure();
            InvalidateVisual();
            return true;
        }

        public void Apply(
            SubtitleStyleConfig? style,
            string? translatedText,
            string? originalText = null,
            bool showOriginal = false,
            bool isFallback = false,
            string? statusText = null)
        {
            var nextStyle = (style ?? new SubtitleStyleConfig()).Clone();
            nextStyle.Normalize();
            Diagnostics.Logger.Debug($"[Subtitle] 字幕视图应用文本 translatedChars={(translatedText ?? "").Length} originalChars={(originalText ?? "").Length} showOriginal={showOriginal} fallback={isFallback} statusChars={(statusText ?? "").Length}");
            _style = nextStyle;
            _translatedText = translatedText ?? "";
            _originalText = originalText ?? "";
            _showOriginal = showOriginal && !string.IsNullOrWhiteSpace(_originalText);
            _isFallback = isFallback;
            _statusText = statusText ?? "";
            _pageIndex = 0;
            _layoutDirty = true;
            InvalidateMeasure();
            InvalidateVisual();
        }

        public void SetText(string? translatedText, string? originalText = null, bool showOriginal = false, bool isFallback = false, string? statusText = null)
        {
            Diagnostics.Logger.Debug($"[Subtitle] 字幕视图更新文本 translatedChars={(translatedText ?? "").Length} originalChars={(originalText ?? "").Length} showOriginal={showOriginal} fallback={isFallback}");
            _translatedText = translatedText ?? "";
            _originalText = originalText ?? "";
            _showOriginal = showOriginal && !string.IsNullOrWhiteSpace(_originalText);
            _isFallback = isFallback;
            _statusText = statusText ?? "";
            _pageIndex = 0;
            _layoutDirty = true;
            InvalidateMeasure();
            InvalidateVisual();
        }

        private sealed class Layout
        {
            public List<FormattedText> TranslatedLines = new();
            public List<FormattedText> OriginalLines = new();
            public FormattedText? Badge;
            public double ContentWidth;
            public double TranslatedTextWidth;
            public double OriginalTextWidth;
            public double TotalHeight;
            public double BadgeHeight;
            public double Gap;
            public double TranslatedPaddingH;
            public double TranslatedPaddingV;
            public double OriginalPaddingH;
            public double OriginalPaddingV;
            public double TranslatedBlockHeight;
            public double OriginalBlockHeight;
            public bool OriginalAbove;
        }

        private Layout BuildLayout(double availableWidth, double pixelsPerDip)
        {
            var width = double.IsInfinity(availableWidth) || availableWidth <= 0 ? 640 : availableWidth;
            if (!_layoutDirty && _cachedLayout != null
                && Math.Abs(_cachedWidth - width) < 0.01
                && Math.Abs(_cachedDpi - pixelsPerDip) < 0.001)
            {
                return _cachedLayout;
            }
            var maxContentWidth = Math.Max(40, width * Math.Clamp(_style.MaxWidthPercent, 30, 100) / 100.0);
            maxContentWidth = Math.Min(maxContentWidth, width);
            var paddingH = Math.Clamp(_style.PaddingHorizontal, 0, 40);
            var paddingV = Math.Clamp(_style.PaddingVertical, 0, 30);
            var originalPaddingH = Math.Clamp(_style.OriginalBackgroundPaddingHorizontal, 0, 40);
            var originalPaddingV = Math.Clamp(_style.OriginalBackgroundPaddingVertical, 0, 30);
            var translatedWrapWidth = Math.Max(20, maxContentWidth - paddingH * 2);
            var originalWrapWidth = Math.Max(20, maxContentWidth - originalPaddingH * 2);

            var translatedTypeface = CreateTypeface(_style.FontFamily, _style.FontWeight, _style.Italic);
            var originalFamily = string.IsNullOrWhiteSpace(_style.OriginalFontFamily) ? _style.FontFamily : _style.OriginalFontFamily;
            var originalWeight = string.IsNullOrWhiteSpace(_style.OriginalFontWeight) ? _style.FontWeight : _style.OriginalFontWeight;
            var originalTypeface = CreateTypeface(originalFamily, originalWeight, _style.OriginalItalic);

            double Measure(string text, Typeface typeface, double fontSize)
            {
                var probe = new FormattedText(
                    text ?? "",
                    CultureInfo.CurrentUICulture,
                    System.Windows.FlowDirection.LeftToRight,
                    typeface,
                    Math.Max(6, fontSize),
                    System.Windows.Media.Brushes.Transparent,
                    pixelsPerDip);
                return probe.WidthIncludingTrailingWhitespace;
            }

            FormattedText BuildLine(string text, Typeface typeface, double fontSize, Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                var ft = new FormattedText(
                    text ?? "",
                    CultureInfo.CurrentUICulture,
                    System.Windows.FlowDirection.LeftToRight,
                    typeface,
                    Math.Max(6, fontSize),
                    brush,
                    pixelsPerDip)
                {
                    MaxTextWidth = 1_000_000,
                    TextAlignment = TextAlignment.Left
                };
                return ft;
            }

            List<string> WrapText(string text, Typeface typeface, double fontSize, double wrapWidth)
            {
                var lines = SubtitleLineBreaker.WrapAll(text, wrapWidth, s => Measure(s, typeface, fontSize));
                if (lines.Count == 0 && !string.IsNullOrWhiteSpace(text)) lines.Add(text.Trim());
                return lines;
            }

            var translatedColor = SubtitleColorUtil.ToMediaColor(_style.TextColor);
            var layout = new Layout
            {
                ContentWidth = maxContentWidth,
                TranslatedTextWidth = translatedWrapWidth,
                OriginalTextWidth = originalWrapWidth,
                OriginalAbove = _style.OriginalPosition == "Above",
                TranslatedPaddingH = paddingH,
                TranslatedPaddingV = paddingV,
                OriginalPaddingH = originalPaddingH,
                OriginalPaddingV = originalPaddingV
            };

            // Wrap the complete text first, then page it by MaxLines so long text is never
            // trimmed: every character is shown across consecutive pages of the same card.
            var pageSize = Math.Clamp(_style.MaxLines, 1, 4);
            var translatedPages = SubtitleLineBreaker.Paginate(
                WrapText(_translatedText, translatedTypeface, _style.FontSize, translatedWrapWidth), pageSize);

            double originalSize = 0;
            var originalPages = new List<List<string>>();
            if (_showOriginal)
            {
                originalSize = _style.OriginalFontSize > 0
                    ? _style.OriginalFontSize
                    : _style.FontSize * Math.Clamp(_style.OriginalFontScale, 0.5, 1.0);
                originalSize = Math.Clamp(originalSize, 10, 72);
                originalPages = SubtitleLineBreaker.Paginate(
                    WrapText(_originalText, originalTypeface, originalSize, originalWrapWidth), pageSize);
            }

            var pageCount = Math.Max(1, Math.Max(translatedPages.Count, originalPages.Count));
            _pageIndex = Math.Clamp(_pageIndex, 0, pageCount - 1);
            _pageCount = pageCount;
            var readingTexts = new List<string>(pageCount);
            for (var page = 0; page < pageCount; page++)
            {
                var text = page < translatedPages.Count ? string.Join("", translatedPages[page]) : "";
                if (text.Length == 0 && page < originalPages.Count) text = string.Join("", originalPages[page]);
                readingTexts.Add(text);
            }
            _pageReadingTexts = readingTexts;

            // Reserve the tallest page height of this card so page flips never make the popup jump.
            var maxTranslatedLines = translatedPages.Count == 0 ? 0 : translatedPages.Max(page => page.Count);
            var maxOriginalLines = originalPages.Count == 0 ? 0 : originalPages.Max(page => page.Count);

            var translatedPage = _pageIndex < translatedPages.Count ? translatedPages[_pageIndex] : new List<string>();
            layout.TranslatedLines = translatedPage
                .Select(line => BuildLine(line, translatedTypeface, _style.FontSize, translatedColor))
                .ToList();
            var translatedTextHeight = layout.TranslatedLines.Sum(ft => ft.Height * _style.LineSpacing);
            if (layout.TranslatedLines.Count < maxTranslatedLines)
            {
                var lineHeight = layout.TranslatedLines.Count > 0
                    ? layout.TranslatedLines[0].Height
                    : BuildLine("Ag", translatedTypeface, _style.FontSize, translatedColor).Height;
                translatedTextHeight += (maxTranslatedLines - layout.TranslatedLines.Count) * lineHeight * _style.LineSpacing;
            }
            layout.TranslatedBlockHeight = translatedTextHeight + paddingV * 2;

            if (_showOriginal)
            {
                var originalColor = SubtitleColorUtil.ToMediaColor(_style.OriginalColor);
                var originalPage = _pageIndex < originalPages.Count ? originalPages[_pageIndex] : new List<string>();
                layout.OriginalLines = originalPage
                    .Select(line => BuildLine(line, originalTypeface, originalSize, originalColor))
                    .ToList();
                var originalTextHeight = layout.OriginalLines.Sum(ft => ft.Height * _style.OriginalLineSpacing);
                if (layout.OriginalLines.Count < maxOriginalLines)
                {
                    var originalLineHeight = layout.OriginalLines.Count > 0
                        ? layout.OriginalLines[0].Height
                        : BuildLine("Ag", originalTypeface, originalSize, originalColor).Height;
                    originalTextHeight += (maxOriginalLines - layout.OriginalLines.Count) * originalLineHeight * _style.OriginalLineSpacing;
                }
                layout.OriginalBlockHeight = originalTextHeight + originalPaddingV * 2;
                layout.Gap = Math.Clamp(_style.OriginalGap, 0, 40);
            }

            var showBadge = _style.ShowStatusBadge && !string.IsNullOrWhiteSpace(_statusText);
            if (showBadge)
            {
                var badgeSize = Math.Max(10, _style.FontSize * 0.4);
                var badgeBrush = new SolidColorBrush(SubtitleColorUtil.ToMediaColor("#FFD666"));
                badgeBrush.Freeze();
                var badge = new FormattedText(
                    _statusText,
                    CultureInfo.CurrentUICulture,
                    System.Windows.FlowDirection.LeftToRight,
                    new Typeface(translatedTypeface.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                    badgeSize,
                    badgeBrush,
                    pixelsPerDip)
                {
                    MaxTextWidth = translatedWrapWidth,
                    MaxLineCount = 1,
                    TextAlignment = TextAlignment.Left,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                layout.Badge = badge;
                layout.BadgeHeight = badge.Height + 2;
            }

            var content = layout.BadgeHeight + layout.TranslatedBlockHeight;
            if (layout.OriginalLines.Count > 0)
                content += layout.Gap + layout.OriginalBlockHeight;
            layout.TotalHeight = Math.Max(1, content);
            _cachedLayout = layout;
            _cachedWidth = width;
            _cachedDpi = pixelsPerDip;
            _layoutDirty = false;
            Diagnostics.Logger.Debug($"[Subtitle] 字幕布局完成 width={width:0} pages={pageCount} translatedLines={layout.TranslatedLines.Count} originalLines={layout.OriginalLines.Count} height={layout.TotalHeight:0} badge={layout.Badge != null}");
            return layout;
        }

        protected override System.Windows.Size MeasureOverride(System.Windows.Size availableSize)
        {
            var dpi = 1.0;
            try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            var width = double.IsInfinity(availableSize.Width) ? 640 : Math.Max(40, availableSize.Width);
            var layout = BuildLayout(width, dpi <= 0 ? 1.0 : dpi);
            return new System.Windows.Size(width, layout.TotalHeight);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            var dpi = 1.0;
            try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            var layout = BuildLayout(ActualWidth, dpi <= 0 ? 1.0 : dpi);
            var x0 = _style.HorizontalAlignment switch
            {
                "Left" => 0,
                "Right" => Math.Max(0, ActualWidth - layout.ContentWidth),
                _ => Math.Max(0, (ActualWidth - layout.ContentWidth) / 2)
            };

            var y = 0.0;
            if (layout.Badge != null)
            {
                dc.DrawText(layout.Badge, new Point(x0 + layout.TranslatedPaddingH, y));
                y += layout.BadgeHeight;
            }

            void DrawBlock(
                List<FormattedText> lines,
                double paddingH,
                double paddingV,
                double lineSpacing,
                double textWidth,
                Color fillColor,
                bool outlineEnabled,
                Color outlineColor,
                double outlineThickness,
                bool backgroundEnabled,
                Color backgroundColor,
                double backgroundOpacity,
                double cornerRadius,
                double reservedHeight)
            {
                if (lines.Count == 0)
                {
                    y += Math.Max(0, reservedHeight);
                    return;
                }
                var textHeight = lines.Sum(ft => ft.Height * lineSpacing);
                var blockHeight = Math.Max(textHeight + paddingV * 2, reservedHeight);

                if (backgroundEnabled)
                {
                    var alpha = (byte)Math.Round(Math.Clamp(backgroundOpacity, 0, 1) * 255);
                    var brush = new SolidColorBrush(Color.FromArgb(alpha, backgroundColor.R, backgroundColor.G, backgroundColor.B));
                    brush.Freeze();
                    var radius = Math.Clamp(cornerRadius, 0, 24);
                    dc.DrawRoundedRectangle(brush, null,
                        new Rect(x0, y, layout.ContentWidth, blockHeight), radius, radius);
                }

                var textX = x0 + paddingH;
                var lineY = y + paddingV;

                double AlignLineX(double lineWidth) => _style.HorizontalAlignment switch
                {
                    "Left" => textX,
                    "Right" => textX + Math.Max(0, textWidth - lineWidth),
                    _ => textX + Math.Max(0, (textWidth - lineWidth) / 2)
                };

                foreach (var ft in lines)
                {
                    var lineX = AlignLineX(ft.WidthIncludingTrailingWhitespace);
                    var geometry = ft.BuildGeometry(new Point(lineX, lineY));
                    if (outlineEnabled && outlineThickness > 0.01)
                    {
                        var pen = new Pen(new SolidColorBrush(outlineColor), Math.Clamp(outlineThickness, 0, 6))
                        {
                            LineJoin = PenLineJoin.Round,
                            StartLineCap = PenLineCap.Round,
                            EndLineCap = PenLineCap.Round
                        };
                        pen.Freeze();
                        dc.DrawGeometry(null, pen, geometry);
                    }
                    var fill = new SolidColorBrush(fillColor);
                    fill.Freeze();
                    dc.DrawGeometry(fill, null, geometry);
                    lineY += ft.Height * lineSpacing;
                }
                y += blockHeight;
            }

            var translatedColor = SubtitleColorUtil.ToMediaColor(_style.TextColor);
            var translatedBackground = SubtitleColorUtil.ToMediaColor(_style.BackgroundColor);
            var translatedOutline = SubtitleColorUtil.ToMediaColor(_style.OutlineColor);
            var originalColor = SubtitleColorUtil.ToMediaColor(_style.OriginalColor);
            var originalBackground = SubtitleColorUtil.ToMediaColor(_style.OriginalBackgroundColor);
            var originalOutline = SubtitleColorUtil.ToMediaColor(_style.OriginalOutlineColor);

            void DrawTranslated() => DrawBlock(
                layout.TranslatedLines,
                layout.TranslatedPaddingH, layout.TranslatedPaddingV, _style.LineSpacing,
                layout.TranslatedTextWidth,
                translatedColor,
                _style.OutlineEnabled, translatedOutline, _style.OutlineThickness,
                _style.BackgroundEnabled, translatedBackground, _style.BackgroundOpacity, _style.CornerRadius,
                layout.TranslatedBlockHeight);

            void DrawOriginal() => DrawBlock(
                layout.OriginalLines,
                layout.OriginalPaddingH, layout.OriginalPaddingV, _style.OriginalLineSpacing,
                layout.OriginalTextWidth,
                originalColor,
                _style.OriginalOutlineEnabled, originalOutline, _style.OriginalOutlineThickness,
                _style.OriginalBackgroundEnabled, originalBackground, _style.OriginalBackgroundOpacity,
                _style.OriginalBackgroundCornerRadius, layout.OriginalBlockHeight);

            if (layout.OriginalLines.Count > 0 && layout.OriginalAbove)
            {
                DrawOriginal();
                y += layout.Gap;
                DrawTranslated();
            }
            else
            {
                DrawTranslated();
                if (layout.OriginalLines.Count > 0)
                {
                    y += layout.Gap;
                    DrawOriginal();
                }
            }
        }

        private static Typeface CreateTypeface(string? fontFamily, string? weightName, bool italic)
        {
            FontFamily family;
            try { family = new FontFamily(string.IsNullOrWhiteSpace(fontFamily) ? "Microsoft YaHei UI" : fontFamily); }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Subtitle] 字幕字体无效，回退到默认字体 font={fontFamily ?? ""} error={ex.Message}");
                family = new FontFamily("Microsoft YaHei UI");
            }
            var weight = weightName switch
            {
                "Bold" => FontWeights.Bold,
                "SemiBold" => FontWeights.SemiBold,
                _ => FontWeights.Normal
            };
            return new Typeface(family, italic ? FontStyles.Italic : FontStyles.Normal, weight, FontStretches.Normal);
        }
    }
}
