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
        public bool HasMore { get; init; }
    }

    /// <summary>
    /// Cross-site canonical categories. Site categories are mapped onto these buckets by their name
    /// (and parent name) so one chip can fan out to every site that publishes a matching list.
    /// </summary>
    public static class VodCategoryCatalog
    {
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
            if (text.Contains("纪录", StringComparison.Ordinal)) return "documentary";
            if (text.Contains("综艺", StringComparison.Ordinal) || text.Contains("真人秀", StringComparison.Ordinal))
                return "variety";
            if (text.Contains("电影", StringComparison.Ordinal) || text.EndsWith("片", StringComparison.Ordinal))
                return "movie";
            if (text.Contains("剧", StringComparison.Ordinal)) return "tv";
            return string.Empty;
        }
    }
}
