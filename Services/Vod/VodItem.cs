using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// One search hit collected from a provider. Instances are immutable after construction: the
    /// aggregator hands the same object to the UI and the detail window, so a provider may not
    /// mutate it later.
    /// </summary>
    public sealed class VodItem
    {
        public string SiteId { get; init; } = string.Empty;
        public string SiteName { get; init; } = string.Empty;
        public int SiteOrder { get; init; }
        public bool IsPrimarySite { get; init; }
        public VodSiteFormat Format { get; init; }

        public string VodId { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Year { get; init; } = string.Empty;
        public string TypeName { get; init; } = string.Empty;
        /// <summary>Site category name (AppleCMS <c>type_name</c>), used by the adult filter.</summary>
        public string CategoryName { get; init; } = string.Empty;
        public string Area { get; init; } = string.Empty;
        public string Lang { get; init; } = string.Empty;
        public string Remarks { get; init; } = string.Empty;
        public string Pic { get; init; } = string.Empty;
        public string Actor { get; init; } = string.Empty;
        public string Director { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string UpdateTime { get; init; } = string.Empty;

        /// <summary>Parsed <see cref="UpdateTime"/>, 0 when the site did not provide one.</summary>
        public long UpdateTicks { get; init; }

        /// <summary>Raw <c>vod_play_url</c> (<c>第1集$url#第2集$url</c>, lines split by <c>$$$</c>).</summary>
        public string PlayUrl { get; init; } = string.Empty;

        /// <summary>AppleCMS detail request (<c>{api}?ac=detail&amp;ids={VodId}</c>), never a page URL.</summary>
        public string DetailApiUrl { get; init; } = string.Empty;

        /// <summary>How many sources the aggregator merged into this card (0 until aggregation ran).</summary>
        public int SourceCount { get; init; }

        /// <summary>0-based position inside the merged group; 0 is the played source.</summary>
        public int GroupIndex { get; init; }

        /// <summary>0 = exact title, 1 = prefix, 2 = contains; lower sorts first.</summary>
        public int MatchScore { get; init; }

        /// <summary>Every site that returned this title; index 0 is the played source. Filled by the aggregator.</summary>
        public IReadOnlyList<VodSourceRef> Sources { get; init; } = Array.Empty<VodSourceRef>();

        /// <summary>Returns a copy carrying aggregation metadata (the original stays untouched).</summary>
        public VodItem WithMerge(
            int sourceCount,
            int groupIndex,
            int matchScore,
            IReadOnlyList<VodSourceRef> sources,
            VodItem? fallback = null,
            VodItem? posterFallback = null) => new VodItem
        {
            SiteId = SiteId,
            SiteName = SiteName,
            SiteOrder = SiteOrder,
            IsPrimarySite = IsPrimarySite,
            Format = Format,
            VodId = VodId,
            Title = Title,
            Year = FirstNonEmpty(Year, fallback?.Year),
            TypeName = FirstNonEmpty(TypeName, fallback?.TypeName),
            CategoryName = FirstNonEmpty(CategoryName, fallback?.CategoryName),
            Area = FirstNonEmpty(Area, fallback?.Area),
            Lang = FirstNonEmpty(Lang, fallback?.Lang),
            Remarks = FirstNonEmpty(Remarks, fallback?.Remarks),
            Pic = FirstNonEmpty(Pic, fallback?.Pic, posterFallback?.Pic),
            Actor = FirstNonEmpty(Actor, fallback?.Actor),
            Director = FirstNonEmpty(Director, fallback?.Director),
            Description = FirstNonEmpty(Description, fallback?.Description),
            UpdateTime = FirstNonEmpty(UpdateTime, fallback?.UpdateTime),
            UpdateTicks = UpdateTicks,
            PlayUrl = PlayUrl,
            DetailApiUrl = DetailApiUrl,
            SourceCount = sourceCount,
            GroupIndex = groupIndex,
            MatchScore = matchScore,
            Sources = sources
        };

        static string FirstNonEmpty(string? value, string? fallback)
            => string.IsNullOrWhiteSpace(value) ? (fallback ?? string.Empty) : value;

        static string FirstNonEmpty(string? value, string? fallback, string? posterFallback)
            => !string.IsNullOrWhiteSpace(value)
                ? value!
                : !string.IsNullOrWhiteSpace(fallback)
                    ? fallback!
                    : (posterFallback ?? string.Empty);

        /// <summary>
        /// De-duplication key: the title with width/case/space/parenthesis noise removed. The year is
        /// deliberately not part of the key - sites disagree about the year of the same title (and one
        /// may omit it), which split cards and left every split card stuck with its own single source
        /// and its own (often missing) poster.
        /// </summary>
        public string MergeKey => VodText.Normalize(Title);

        /// <summary>"科幻 · 2014 · 更新至 12 集" style meta line, empty parts dropped.</summary>
        public string MetaLine
        {
            get
            {
                var parts = new List<string>(4);
                if (!string.IsNullOrWhiteSpace(TypeName)) parts.Add(TypeName.Trim());
                if (!string.IsNullOrWhiteSpace(Year)) parts.Add(Year.Trim());
                if (!string.IsNullOrWhiteSpace(Remarks)) parts.Add(Remarks.Trim());
                else if (!string.IsNullOrWhiteSpace(Area)) parts.Add(Area.Trim());
                return string.Join(" · ", parts);
            }
        }
    }

    /// <summary>Where one merged title can be fetched from; the aggregator builds these per site.</summary>
    public sealed class VodSourceRef
    {
        public string SiteId { get; init; } = string.Empty;
        public string SiteName { get; init; } = string.Empty;
        public string VodId { get; init; } = string.Empty;
        public string DetailApiUrl { get; init; } = string.Empty;
        public int SiteOrder { get; init; }
        public bool IsPrimarySite { get; init; }
    }

    public sealed class VodSearchStatus
    {        public string SiteId { get; init; } = string.Empty;
        public string SiteName { get; init; } = string.Empty;
        public bool Ok { get; init; }
        public int Count { get; init; }
        public long ElapsedMs { get; init; }
        public string Message { get; init; } = string.Empty;
    }

    public sealed class VodSearchResult
    {
        public string Keyword { get; init; } = string.Empty;
        public IReadOnlyList<VodItem> Items { get; init; } = Array.Empty<VodItem>();
        public IReadOnlyList<VodSearchStatus> Statuses { get; init; } = Array.Empty<VodSearchStatus>();
        public bool FromCache { get; init; }
        /// <summary>True when the result came from the stale disk snapshot while a refresh runs in the background.</summary>
        public bool Stale { get; init; }
        /// <summary>True when slow sites are still running and their results will arrive via SearchPatched.</summary>
        public bool IsPartial { get; init; }
        /// <summary>Site ids whose results were not ready when a partial result was returned.</summary>
        public IReadOnlyList<string> PendingSiteIds { get; init; } = Array.Empty<string>();
        /// <summary>Deterministic signature of the query (keyword, sites, filters, page) used to reject stale progressive patches.</summary>
        public string QuerySignature { get; init; } = string.Empty;
        public bool HasMore { get; init; }
    }

    /// <summary>Final search result delivered after a partial (soft-deadline) response completed.</summary>
    public sealed record VodSearchPatch(string QueryKey, string Keyword, VodSearchResult Result);

    /// <summary>Text clean-up shared by the AppleCMS parsers and the merge key.</summary>
    public static class VodText
    {
        static readonly Regex TagRegex = new("<[^>]+>", RegexOptions.Compiled);

        public static string Clean(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var text = System.Net.WebUtility.HtmlDecode(raw);
            text = TagRegex.Replace(text, " ");
            return Regex.Replace(text, "\\s+", " ").Trim();
        }

        /// <summary>
        /// Merge/dedup form: full width characters folded to ASCII, everything but letters and digits
        /// dropped. Parenthesised suffixes such as "（国语）" are removed because they decorate the
        /// title rather than identify the work.
        /// </summary>
        public static string Normalize(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var text = raw.Normalize(NormalizationForm.FormKC);
            text = Regex.Replace(text, "[\\(\\[（【][^\\)\\]）】]{0,12}[\\)\\]）】]", string.Empty);
            var builder = new StringBuilder(text.Length);
            foreach (var ch in text)
            {
                if (char.IsLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
            }
            return builder.ToString();
        }

        /// <summary>
        /// Turns the CMS "2025-12-01 10:20:30" / "20251201102030" / "2025-12-01" formats into ticks.
        /// Returns 0 when nothing usable is present so "latest" sorting can put those last.
        /// </summary>
        public static long ParseTicks(string? raw)
        {
            var value = Clean(raw);
            if (value.Length == 0) return 0;

            var digits = new StringBuilder(value.Length);
            foreach (var ch in value)
                if (char.IsDigit(ch)) digits.Append(ch);
            var compact = digits.ToString();

            if (compact.Length >= 14
                && DateTime.TryParseExact(compact.Substring(0, 14), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var full))
                return full.Ticks;
            if (compact.Length >= 8
                && DateTime.TryParseExact(compact.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return day.Ticks;
            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed.Ticks;
            return 0;
        }

        /// <summary>Absolute poster URL; the CMS sometimes returns "//host/pic.jpg" or a relative path.</summary>
        public static string ResolveUrl(string? raw, string api)
        {
            var value = Clean(raw);
            if (value.Length == 0) return string.Empty;
            if (value.StartsWith("//", StringComparison.Ordinal)) return "https:" + value;
            if (Uri.TryCreate(value, UriKind.Absolute, out _)) return value;
            if (Uri.TryCreate(api, UriKind.Absolute, out var apiUri))
            {
                if (value.StartsWith("/", StringComparison.Ordinal))
                    return apiUri.GetLeftPart(UriPartial.Authority) + value;

                // Some CMSes return "upload/pic.jpg" without the leading slash; resolving against
                // the api url keeps those posters alive instead of silently dropping them.
                if (Uri.TryCreate(apiUri, value, out var resolved))
                    return resolved.ToString();
            }
            return string.Empty;
        }
    }
}
