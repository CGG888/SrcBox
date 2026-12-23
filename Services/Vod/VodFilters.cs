using System;
using System.Collections.Generic;
using System.Globalization;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>One selectable option of the shared VOD time/region/genre filter.</summary>
    public sealed class VodFilterOption
    {
        public string Key { get; init; } = string.Empty;
        public string ResourceKey { get; init; } = string.Empty;
        public string FallbackName { get; init; } = string.Empty;
    }

    /// <summary>
    /// Single source of truth for the time/region/genre filters used by both the desktop dock and
    /// the web remote. Keys are what travels over the aggregator/web protocol; names are localized
    /// on the desktop and served with the Chinese fallback to the web page.
    /// </summary>
    public static class VodFilterCatalog
    {
        public const string YearAllKey = "";
        public const string YearOlderKey = "older";
        public const int RecentYearCount = 6;

        public static IReadOnlyList<VodFilterOption> Regions { get; } = new[]
        {
            new VodFilterOption { Key = "cn", ResourceKey = "Vod_Filter_Region_Cn", FallbackName = "大陆" },
            new VodFilterOption { Key = "hk", ResourceKey = "Vod_Filter_Region_Hk", FallbackName = "香港" },
            new VodFilterOption { Key = "tw", ResourceKey = "Vod_Filter_Region_Tw", FallbackName = "台湾" },
            new VodFilterOption { Key = "us", ResourceKey = "Vod_Filter_Region_Us", FallbackName = "美国" },
            new VodFilterOption { Key = "jp", ResourceKey = "Vod_Filter_Region_Jp", FallbackName = "日本" },
            new VodFilterOption { Key = "kr", ResourceKey = "Vod_Filter_Region_Kr", FallbackName = "韩国" },
            new VodFilterOption { Key = "uk", ResourceKey = "Vod_Filter_Region_Uk", FallbackName = "英国" },
            new VodFilterOption { Key = "th", ResourceKey = "Vod_Filter_Region_Th", FallbackName = "泰国" }
        };

        public static IReadOnlyList<VodFilterOption> Genres { get; } = new[]
        {
            new VodFilterOption { Key = "动作", ResourceKey = "Vod_Filter_Genre_Action", FallbackName = "动作" },
            new VodFilterOption { Key = "喜剧", ResourceKey = "Vod_Filter_Genre_Comedy", FallbackName = "喜剧" },
            new VodFilterOption { Key = "爱情", ResourceKey = "Vod_Filter_Genre_Romance", FallbackName = "爱情" },
            new VodFilterOption { Key = "科幻", ResourceKey = "Vod_Filter_Genre_Scifi", FallbackName = "科幻" },
            new VodFilterOption { Key = "悬疑", ResourceKey = "Vod_Filter_Genre_Suspense", FallbackName = "悬疑" },
            new VodFilterOption { Key = "恐怖", ResourceKey = "Vod_Filter_Genre_Horror", FallbackName = "恐怖" },
            new VodFilterOption { Key = "犯罪", ResourceKey = "Vod_Filter_Genre_Crime", FallbackName = "犯罪" },
            new VodFilterOption { Key = "战争", ResourceKey = "Vod_Filter_Genre_War", FallbackName = "战争" },
            new VodFilterOption { Key = "奇幻", ResourceKey = "Vod_Filter_Genre_Fantasy", FallbackName = "奇幻" },
            new VodFilterOption { Key = "动画", ResourceKey = "Vod_Filter_Genre_Anime", FallbackName = "动画" },
            new VodFilterOption { Key = "剧情", ResourceKey = "Vod_Filter_Genre_Drama", FallbackName = "剧情" },
            new VodFilterOption { Key = "纪录", ResourceKey = "Vod_Filter_Genre_Documentary", FallbackName = "纪录" }
        };

        /// <summary>
        /// Time options: "全部", the last six years and "更早". Tokens are what the aggregator
        /// matches against <see cref="VodItem.Year"/>.
        /// </summary>
        public static IReadOnlyList<VodFilterOption> BuildYears(int currentYear)
        {
            var list = new List<VodFilterOption>
            {
                new VodFilterOption { Key = YearAllKey, ResourceKey = "Vod_Year_All", FallbackName = "全部" }
            };
            for (var i = 0; i < RecentYearCount; i++)
            {
                var year = (currentYear - i).ToString(CultureInfo.InvariantCulture);
                list.Add(new VodFilterOption { Key = year, ResourceKey = string.Empty, FallbackName = year });
            }
            list.Add(new VodFilterOption { Key = YearOlderKey, ResourceKey = "Vod_Year_Older", FallbackName = "更早" });
            return list;
        }

        /// <summary>Oldest year still listed individually; anything earlier matches the "older" token.</summary>
        public static int OldestListedYear(int currentYear) => currentYear - RecentYearCount + 1;
    }
}
