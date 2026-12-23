using System;
using System.Collections.Generic;
using System.Linq;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Client-side filtering for the dock and the web remote. Keyword searches go to the site's
    /// `wd` parameter, which only matches titles on every known AppleCMS fork, so time, region and
    /// genre are matched locally against the metadata the list payload already carries.
    /// </summary>
    public static class VodSearchFilter
    {
        static readonly Dictionary<string, string[]> RegionAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cn"] = new[] { "大陆", "内地", "中国", "国产", "华语" },
            ["hk"] = new[] { "香港", "港剧", "港台", "港" },
            ["tw"] = new[] { "台湾", "台剧", "港台", "台" },
            ["us"] = new[] { "美国", "美剧", "欧美", "美" },
            ["jp"] = new[] { "日本", "日剧", "日韩", "日" },
            ["kr"] = new[] { "韩国", "韩剧", "日韩", "韩" },
            ["uk"] = new[] { "英国", "英剧", "英" },
            ["th"] = new[] { "泰国", "泰剧", "泰" }
        };

        static readonly Dictionary<string, string[]> GenreAliases = new(StringComparer.Ordinal)
        {
            ["动作"] = new[] { "动作" },
            ["喜剧"] = new[] { "喜剧", "搞笑" },
            ["爱情"] = new[] { "爱情", "言情" },
            ["科幻"] = new[] { "科幻" },
            ["悬疑"] = new[] { "悬疑", "推理" },
            ["恐怖"] = new[] { "恐怖", "惊悚" },
            ["犯罪"] = new[] { "犯罪" },
            ["战争"] = new[] { "战争" },
            ["奇幻"] = new[] { "奇幻", "魔幻" },
            ["动画"] = new[] { "动画", "动漫" },
            ["剧情"] = new[] { "剧情" },
            ["纪录"] = new[] { "纪录", "记录" }
        };

        /// <summary>
        /// Matches the dock's year filter. Empty/"all" accepts everything, "older" means before the
        /// oldest year offered by the combo box, and a numeric token is compared against the digits of
        /// the item's year (sites report "2024" and "2024年" alike).
        /// </summary>
        public static bool MatchesYear(VodItem? item, string? yearToken, int oldestYear)
        {
            if (item == null) return false;
            var token = (yearToken ?? string.Empty).Trim();
            if (token.Length == 0) return true;

            var itemYear = ParseYear(item.Year);
            if (string.Equals(token, "older", StringComparison.OrdinalIgnoreCase))
                return itemYear > 0 && itemYear < oldestYear;

            return int.TryParse(token, out var wanted) && itemYear == wanted;
        }

        /// <summary>
        /// Matches a region token from <see cref="VodFilterCatalog.Regions"/> against the area field
        /// and against region words baked into site type/category names ("国产剧", "港台剧", "美剧").
        /// </summary>
        public static bool MatchesRegion(VodItem? item, string? regionToken)
        {
            if (item == null) return false;
            var token = (regionToken ?? string.Empty).Trim();
            if (token.Length == 0) return true;
            if (!RegionAliases.TryGetValue(token, out var aliases)) return true;

            var haystack = ((item.Area ?? string.Empty) + " " + (item.TypeName ?? string.Empty) + " " + (item.CategoryName ?? string.Empty)).Trim();
            if (haystack.Length == 0) return false;
            return aliases.Any(alias => haystack.IndexOf(alias, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// Matches a genre token from <see cref="VodFilterCatalog.Genres"/> against the genre text
        /// carried by <see cref="VodItem.TypeName"/> and <see cref="VodItem.CategoryName"/>.
        /// </summary>
        public static bool MatchesGenre(VodItem? item, string? genreToken)
        {
            if (item == null) return false;
            var token = (genreToken ?? string.Empty).Trim();
            if (token.Length == 0) return true;
            var aliases = GenreAliases.TryGetValue(token, out var mapped) ? mapped : new[] { token };

            var haystack = ((item.TypeName ?? string.Empty) + " " + (item.CategoryName ?? string.Empty)).Trim();
            if (haystack.Length == 0) return false;
            return aliases.Any(alias => haystack.IndexOf(alias, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public static bool Matches(VodItem? item, string? yearToken, string? regionToken, string? genreToken, int oldestYear)
            => MatchesYear(item, yearToken, oldestYear)
               && MatchesRegion(item, regionToken)
               && MatchesGenre(item, genreToken);

        public static IEnumerable<VodItem> Apply(
            IEnumerable<VodItem> items,
            string? yearToken,
            string? regionToken,
            string? genreToken,
            int oldestYear)
        {
            var year = (yearToken ?? string.Empty).Trim();
            var region = (regionToken ?? string.Empty).Trim();
            var genre = (genreToken ?? string.Empty).Trim();
            if (year.Length == 0 && region.Length == 0 && genre.Length == 0) return items;
            return items.Where(item => Matches(item, year, region, genre, oldestYear));
        }

        private static int ParseYear(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            var digits = new string(Array.FindAll(raw.ToCharArray(), char.IsDigit));
            return digits.Length >= 4 && int.TryParse(digits.Substring(0, 4), out var year) ? year : 0;
        }
    }
}
