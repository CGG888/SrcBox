using System;

namespace LibmpvIptvClient.Helpers
{
    /// <summary>
    /// Selectable main-window layout shells. Classic is the existing three-pane workbench and the
    /// default; Screenbox/Cinema are opt-in layouts that will be applied on the next start.
    /// </summary>
    public static class LayoutModeCatalog
    {
        public const string Classic = "Classic";
        public const string Screenbox = "Screenbox";
        public const string Cinema = "Cinema";

        public static string Normalize(string? mode)
        {
            var value = (mode ?? string.Empty).Trim();
            if (string.Equals(value, Screenbox, StringComparison.OrdinalIgnoreCase)) return Screenbox;
            if (string.Equals(value, Cinema, StringComparison.OrdinalIgnoreCase)) return Cinema;
            return Classic;
        }

        public static bool IsBcLayout(string? mode) => Normalize(mode) != Classic;
    }
}
