using System;
using System.Globalization;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Formats the opt-in "catch-up available back to" hint shown next to the playback meter.
    /// It uses the same configured-window clamp (1..168h) as ArchiveRequestGuard; when window
    /// learning lands this start instant can be fed from the learned effective window.
    /// </summary>
    public static class ArchiveAvailableHint
    {
        public static DateTime WindowStart(DateTime now, int configuredHours)
            => now.AddHours(-Math.Clamp(configuredHours, 1, ArchiveWindow.MaxHours));

        public static string Build(DateTime windowStart, string? template)
        {
            if (string.IsNullOrWhiteSpace(template)) return "";
            try { return string.Format(CultureInfo.CurrentCulture, template!, windowStart); }
            catch { return ""; }
        }
    }
}
