using System;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Client-side filtering for the dock. Keyword searches go to the site's `wd` parameter, which
    /// only matches titles on every known AppleCMS fork, so the only local filter left is the year.
    /// </summary>
    public static class VodSearchFilter
    {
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
