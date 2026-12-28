using System;

namespace LibmpvIptvClient.Helpers
{
    /// <summary>
    /// Visual theme packs layered on top of the existing System/Light/Dark color modes. Every pack
    /// provides the exact same resource keys as Resources/Colors.* so existing DynamicResource
    /// bindings keep working without any code-behind changes.
    /// </summary>
    public static class ThemePackCatalog
    {
        public const string Classic = "Classic";
        public const string Screenbox = "Screenbox";
        public const string Cinema = "Cinema";

        public static string Normalize(string? pack)
        {
            var value = (pack ?? string.Empty).Trim();
            if (string.Equals(value, Screenbox, StringComparison.OrdinalIgnoreCase)) return Screenbox;
            if (string.Equals(value, Cinema, StringComparison.OrdinalIgnoreCase)) return Cinema;
            return Classic;
        }

        public static string GetDictionaryPath(string? pack, bool light)
        {
            var normalized = Normalize(pack);
            var suffix = light ? "Light" : "Dark";
            return normalized == Classic
                ? $"Resources/Colors.{suffix}.xaml"
                : $"Resources/Themes/{normalized}.{suffix}.xaml";
        }
    }
}
