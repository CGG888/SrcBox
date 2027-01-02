using System;

namespace LibmpvIptvClient.Diagnostics
{
    /// <summary>
    /// Pure view-filter logic for the debug log window so it can be unit tested without WPF.
    /// Selecting a level shows ONLY that level (exact match); "All" shows every level.
    /// </summary>
    public static class LogViewFilter
    {
        public static bool Matches(LogEntry entry, LogLevel? level, string? category, string? search)
        {
            if (entry == null) return false;
            if (level.HasValue && entry.Level != level.Value) return false;

            if (!string.IsNullOrWhiteSpace(category)
                && !string.Equals(entry.Category, category.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim();
                if (entry.Message.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                    && entry.Caller.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                    && entry.Category.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Maps the debug window's level selection to the capture minimum and the view filter.
    /// The selection is the single switch: picking DEBUG/TRACE starts detailed collection
    /// (including mpv's own log file from the next start); any higher selection keeps the
    /// normal Info-and-above collection. The persisted token lives in PlaybackSettings.
    /// </summary>
    public static class LogLevelSelection
    {
        public const string All = "All";

        public static string Normalize(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return All;
            switch (token.Trim().ToLowerInvariant())
            {
                case "all": return All;
                case "trace": return "Trace";
                case "debug": return "Debug";
                case "info":
                case "information": return "Info";
                case "warn":
                case "warning": return "Warning";
                case "error": return "Error";
                case "fatal":
                case "critical": return "Fatal";
                default: return All;
            }
        }

        /// <summary>Exact view filter; null means "show every level".</summary>
        public static LogLevel? ToViewLevel(string? token)
        {
            return Normalize(token) switch
            {
                "Trace" => LogLevel.Trace,
                "Debug" => LogLevel.Debug,
                "Info" => LogLevel.Info,
                "Warning" => LogLevel.Warning,
                "Error" => LogLevel.Error,
                "Fatal" => LogLevel.Fatal,
                _ => null
            };
        }

        /// <summary>
        /// Minimum level to capture. Only TRACE/DEBUG activate detailed capture; the other
        /// selections keep the normal Info minimum so errors and warnings are never dropped
        /// while the window merely filters the view to one level.
        /// </summary>
        public static LogLevel ToCaptureMinimum(string? token)
        {
            var view = ToViewLevel(token);
            return view is LogLevel.Trace or LogLevel.Debug ? view.Value : LogLevel.Info;
        }

        public static string FromLevel(LogLevel? level)
            => level switch
            {
                LogLevel.Trace => "Trace",
                LogLevel.Debug => "Debug",
                LogLevel.Info => "Info",
                LogLevel.Warning => "Warning",
                LogLevel.Error => "Error",
                LogLevel.Fatal => "Fatal",
                _ => All
            };
    }
}
