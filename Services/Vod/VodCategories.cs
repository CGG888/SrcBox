using System;
using System.Collections.Generic;
using System.Linq;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>One category entry exported by a collection site.</summary>
    public sealed class VodSiteCategory
    {
        public string SiteId { get; init; } = string.Empty;
        public string SiteName { get; init; } = string.Empty;
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string ParentId { get; init; } = string.Empty;
        public int Order { get; init; }
    }

    /// <summary>Merged category page: same shape as a search result plus a paging flag.</summary>
    public sealed class VodCategoryResult
    {
        public IReadOnlyList<VodItem> Items { get; init; } = Array.Empty<VodItem>();
        public IReadOnlyList<VodSearchStatus> Statuses { get; init; } = Array.Empty<VodSearchStatus>();
        public IReadOnlyList<VodCategorySubOption> SubCategories { get; init; } = Array.Empty<VodCategorySubOption>();
        public bool HasMore { get; init; }
        /// <summary>True when the result came from the stale disk snapshot while a refresh runs in the background.</summary>
        public bool Stale { get; init; }
    }

    /// <summary>Second-level filter derived from the source sites' category lists for one canonical bucket.</summary>
    public sealed class VodCategorySubOption
    {
        public string Key { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
    }

    /// <summary>
    /// Cross-site canonical categories. Site categories are mapped onto these buckets by their name
    /// (and parent name) so one chip can fan out to every site that publishes a matching list.
    /// </summary>
    public static class VodCategoryCatalog
    {
        /// <summary>Special category key that opens the Douban Top 250 list instead of site categories.</summary>
        public const string DoubanTop250Key = DoubanRankingCatalog.Top250Key;

        /// <summary>Primary bucket that owns ranking lists such as Douban Top 250.</summary>
        public const string RankingKey = "ranking";

        public sealed class Canonical
        {
            public string Key { get; init; } = string.Empty;
            public string Name { get; init; } = string.Empty;
            public string ResourceKey { get; init; } = string.Empty;
        }

        public static IReadOnlyList<Canonical> All { get; } = new[]
        {
            new Canonical { Key = "movie", Name = "电影", ResourceKey = "Vod_Cat_Movie" },
            new Canonical { Key = "tv", Name = "电视剧", ResourceKey = "Vod_Cat_Tv" },
            new Canonical { Key = "variety", Name = "综艺", ResourceKey = "Vod_Cat_Variety" },
            new Canonical { Key = "anime", Name = "动漫", ResourceKey = "Vod_Cat_Anime" },
            new Canonical { Key = "documentary", Name = "纪录片", ResourceKey = "Vod_Cat_Documentary" },
            new Canonical { Key = "short", Name = "短剧", ResourceKey = "Vod_Cat_Short" }
        };

        public static string Classify(string? name)
        {
            var text = (name ?? string.Empty).Trim();
            if (text.Length == 0) return string.Empty;
            if (text.Contains("短剧", StringComparison.Ordinal)) return "short";
            if (text.Contains("动漫", StringComparison.Ordinal) || text.Contains("动画", StringComparison.Ordinal)
                || text.Contains("番剧", StringComparison.Ordinal)) return "anime";
            if (text.Contains("纪录", StringComparison.Ordinal) || text.Contains("记录", StringComparison.Ordinal))
                return "documentary";
            if (text.Contains("综艺", StringComparison.Ordinal) || text.Contains("真人秀", StringComparison.Ordinal))
                return "variety";
            if (text.Contains("电影", StringComparison.Ordinal) || text.EndsWith("片", StringComparison.Ordinal))
                return "movie";
            if (text.Contains("剧", StringComparison.Ordinal)) return "tv";
            return string.Empty;
        }

        static readonly HashSet<string> RootNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "电影", "影片", "电视剧", "连续剧", "剧集", "电视连续剧", "综艺", "综艺节目",
            "动漫", "动画", "纪录片", "记录片", "短剧"
        };

        /// <summary>
        /// True for top-level bucket names (movie/tv/...) and the "all" pseudo option. These names
        /// must not become second-level filter chips.
        /// </summary>
        public static bool IsRootName(string? name)
        {
            var text = CleanName(name);
            if (text.Length == 0) return true;
            return RootNames.Contains(text) || text == "全部" || text == "所有";
        }

        /// <summary>
        /// Maps a source category name to a stable second-level key by stripping the trailing
        /// 片/剧 suffix, so "动作片" on one site and "动作" on another share one chip.
        /// </summary>
        public static string SecondaryKey(string? name)
        {
            var text = CleanName(name);
            if (text.Length == 0 || IsRootName(text)) return string.Empty;
            if (text.Length > 1 && text.EndsWith("片", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 1);
            else if (text.Length > 1 && text.EndsWith("剧", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 1);

            switch (text)
            {
                case "记录": return "纪录";
                case "大陆": return "国产";
                case "香港":
                case "台湾": return "港台";
                default: return text;
            }
        }

        static string CleanName(string? name) => (name ?? string.Empty).Trim().Replace(" ", string.Empty);
    }
}
