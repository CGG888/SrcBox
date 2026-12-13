using System;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Client-side matching shared by the dock's search-scope filter and the providers' catalog
    /// fallback. The dock's keyword can target the title, the cast list or the director; the scope is
    /// stored as a request parameter (not as a setting) because it only affects one search.
    /// </summary>
    public static class VodSearchFilter
    {
        public static bool Matches(VodItem? item, string? normalizedNeedle, VodSearchScope scope)
        {
            if (item == null) return false;
            if (string.IsNullOrEmpty(normalizedNeedle)) return true;

            var title = VodText.Normalize(item.Title);
            var actor = VodText.Normalize(item.Actor);
            var director = VodText.Normalize(item.Director);

            return scope switch
            {
                VodSearchScope.Name => title.Contains(normalizedNeedle, StringComparison.Ordinal),
                VodSearchScope.Actor => actor.Contains(normalizedNeedle, StringComparison.Ordinal),
                VodSearchScope.Director => director.Contains(normalizedNeedle, StringComparison.Ordinal),
                _ => title.Contains(normalizedNeedle, StringComparison.Ordinal)
                     || actor.Contains(normalizedNeedle, StringComparison.Ordinal)
                     || director.Contains(normalizedNeedle, StringComparison.Ordinal)
            };
        }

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

        private static int ParseYear(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            var digits = new string(Array.FindAll(raw.ToCharArray(), char.IsDigit));
            return digits.Length >= 4 && int.TryParse(digits.Substring(0, 4), out var year) ? year : 0;
        }
    }
}
