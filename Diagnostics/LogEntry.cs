using System;

namespace LibmpvIptvClient.Diagnostics
{
    /// <summary>
    /// One structured log record shared by the file log, the in-memory ring buffer and the debug window.
    /// The leading "[Tag]" of a message is treated as its domain/category so the window can filter by
    /// module without parsing the rendered text again.
    /// </summary>
    public sealed class LogEntry
    {
        public LogEntry(DateTime timestamp, LogLevel level, string category, string caller, string message, string rawText)
        {
            Timestamp = timestamp;
            Level = level;
            Category = category ?? string.Empty;
            Caller = caller ?? string.Empty;
            Message = message ?? string.Empty;
            RawText = rawText ?? string.Empty;
        }

        public DateTime Timestamp { get; }
        public LogLevel Level { get; }
        public string Category { get; }
        public string Caller { get; }
        /// <summary>Display text with the leading "[Tag]" removed.</summary>
        public string Message { get; }
        /// <summary>Exact line written to the log file.</summary>
        public string RawText { get; }

        public string LevelText => Logger.LevelToText(Level);
        public string TimeText => Timestamp.ToString("HH:mm:ss.fff");

        public override string ToString() => RawText;
    }
}
