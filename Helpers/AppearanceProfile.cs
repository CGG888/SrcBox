using System;

namespace LibmpvIptvClient.Helpers
{
    /// <summary>
    /// Resolves the single visual profile used by the Screenbox / Cinema demos: each demo is one
    /// combined "appearance" (palette + control shapes + window layout), never a mix of the two.
    /// Classic/Classic is the default and stays untouched. Persisted legacy combinations where only
    /// one of the two values was set are folded into the matching profile so B/C never look half-applied.
    /// </summary>
    public static class AppearanceProfile
    {
        public static string Resolve(string? themePack, string? layoutMode)
        {
            var layout = LayoutModeCatalog.Normalize(layoutMode);
            if (layout != LayoutModeCatalog.Classic) return layout;
            return ThemePackCatalog.Normalize(themePack);
        }

        public static string ResolveEffectivePack(string? themePack, string? layoutMode)
            => Resolve(themePack, layoutMode);

        public static string ResolveEffectiveLayout(string? themePack, string? layoutMode)
            => Resolve(themePack, layoutMode);

        public static bool IsBc(string? themePack, string? layoutMode)
            => Resolve(themePack, layoutMode) != LayoutModeCatalog.Classic;
    }
}
