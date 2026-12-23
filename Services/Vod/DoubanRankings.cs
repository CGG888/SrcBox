using System;
using System.Collections.Generic;
using System.Linq;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>One Douban subject collection exposed as a VOD ranking list.</summary>
    public sealed class DoubanRankingDefinition
    {
        public string Key { get; init; } = string.Empty;
        public string Slug { get; init; } = string.Empty;
        public string ResourceKey { get; init; } = string.Empty;
        public string FallbackName { get; init; } = string.Empty;
        public string Badge { get; init; } = "豆瓣";
        public int? MaxItems { get; init; }
    }

    /// <summary>
    /// Shared catalogue of the Douban collections shown under the VOD ranking tab on desktop and web.
    /// Every entry is loaded through the same subject_collection endpoint as the original Top 250 list.
    /// </summary>
    public static class DoubanRankingCatalog
    {
        public const string Top250Key = "douban_top250";

        public static IReadOnlyList<DoubanRankingDefinition> All { get; } = new[]
        {
            new DoubanRankingDefinition { Key = Top250Key, Slug = "movie_top250", ResourceKey = "Vod_Rank_DoubanTop250", FallbackName = "豆瓣电影 Top250", Badge = "TOP250", MaxItems = 250 },
            new DoubanRankingDefinition { Key = "douban_weekly_best", Slug = "movie_weekly_best", ResourceKey = "Vod_Rank_WeeklyBest", FallbackName = "一周口碑电影榜" },
            new DoubanRankingDefinition { Key = "douban_real_time_movie", Slug = "movie_real_time_hotest", ResourceKey = "Vod_Rank_RealTimeMovie", FallbackName = "实时热门电影" },
            new DoubanRankingDefinition { Key = "douban_movie_comedy", Slug = "movie_comedy", ResourceKey = "Vod_Rank_MovieComedy", FallbackName = "高分经典喜剧片榜" },
            new DoubanRankingDefinition { Key = "douban_movie_action", Slug = "movie_action", ResourceKey = "Vod_Rank_MovieAction", FallbackName = "高分经典动作片榜" },
            new DoubanRankingDefinition { Key = "douban_movie_scifi", Slug = "movie_scifi", ResourceKey = "Vod_Rank_MovieScifi", FallbackName = "高分经典科幻片榜" },
            new DoubanRankingDefinition { Key = "douban_real_time_tv", Slug = "tv_real_time_hotest", ResourceKey = "Vod_Rank_RealTimeTv", FallbackName = "实时热门电视" },
            new DoubanRankingDefinition { Key = "douban_tv_chinese_weekly", Slug = "tv_chinese_best_weekly", ResourceKey = "Vod_Rank_TvChineseWeekly", FallbackName = "华语口碑剧集榜" },
            new DoubanRankingDefinition { Key = "douban_tv_global_weekly", Slug = "tv_global_best_weekly", ResourceKey = "Vod_Rank_TvGlobalWeekly", FallbackName = "全球口碑剧集榜" },
            new DoubanRankingDefinition { Key = "douban_tv_domestic", Slug = "tv_domestic", ResourceKey = "Vod_Rank_TvDomestic", FallbackName = "近期热门国产剧" },
            new DoubanRankingDefinition { Key = "douban_tv_american", Slug = "tv_american", ResourceKey = "Vod_Rank_TvAmerican", FallbackName = "近期热门美剧" },
            new DoubanRankingDefinition { Key = "douban_tv_japanese", Slug = "tv_japanese", ResourceKey = "Vod_Rank_TvJapanese", FallbackName = "近期热门日剧" },
            new DoubanRankingDefinition { Key = "douban_tv_korean", Slug = "tv_korean", ResourceKey = "Vod_Rank_TvKorean", FallbackName = "近期热门韩剧" }
        };

        public static DoubanRankingDefinition? Find(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            return All.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal));
        }

        public static bool IsRankingKey(string? key) => Find(key) != null;

        public static DoubanRankingDefinition Default => All[0];
    }
}
