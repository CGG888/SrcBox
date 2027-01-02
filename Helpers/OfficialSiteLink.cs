using System;

namespace LibmpvIptvClient.Helpers;

/// <summary>
/// Resolves the official website entry for a UI language. The site ships one page per language
/// (README lists srcbox.top, /zh-TW, /en, /ru), so the settings link lands on the matching one.
/// </summary>
public static class OfficialSiteLink
{
    public const string Root = "https://srcbox.top";

    public static string Resolve(string? language)
    {
        var tag = (language ?? "").Trim().Replace('_', '-');
        if (tag.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase))
            return Root + "/zh-TW";
        if (tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return Root + "/en";
        if (tag.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return Root + "/ru";
        return Root;
    }
}
