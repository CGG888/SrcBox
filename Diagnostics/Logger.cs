using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace LibmpvIptvClient.Diagnostics
{
    public enum LogLevel
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warning = 3,
        Error = 4,
        Fatal = 5
    }

    public static class Logger
    {
        /// <summary>Legacy text event kept for tests and simple subscribers; includes the domain tag.</summary>
        public static event Action<string>? OnMessage;

        /// <summary>Structured event for the debug window (level, domain, caller, message, timestamp).</summary>
        public static event Action<LogEntry>? OnEntry;

        private static volatile int _minimumLevel = (int)LogLevel.Info;

        /// <summary>
        /// Single capture switch. Everything below this level is dropped before it reaches the
        /// buffer, the window or any file. TRACE/DEBUG also enable the verbose mpv log file.
        /// </summary>
        public static LogLevel MinimumLevel
        {
            get => (LogLevel)_minimumLevel;
            set => _minimumLevel = (int)value;
        }

        public static bool IsLevelEnabled(LogLevel level) => (int)level >= _minimumLevel;

        /// <summary>Read-only alias: detailed capture (Debug/Trace) is on exactly when the minimum allows it.</summary>
        public static bool DebugEnabled => MinimumLevel <= LogLevel.Debug;

        public static string LevelToText(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRACE",
            LogLevel.Debug => "DEBUG",
            LogLevel.Info => "INFO",
            LogLevel.Warning => "WARN",
            LogLevel.Error => "ERROR",
            LogLevel.Fatal => "FATAL",
            _ => "INFO"
        };

        public static bool TryParseLevel(string? text, out LogLevel level)
        {
            level = LogLevel.Info;
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (!Enum.TryParse(text.Trim(), true, out level)) return false;
            return Enum.IsDefined(typeof(LogLevel), level);
        }

        private const int MaxBufferedEntries = 5000;

        /// <summary>
        /// Legacy tags are folded into the canonical module names the debug window groups by, so the same
        /// subsystem never appears under two different types (e.g. [mpv]/[Cache] -> Player, [HealthColor]
        /// -> Channel, [Cursor] -> Overlay). The canonical tag is also written to the log file.
        /// </summary>
        private static readonly Dictionary<string, string> CategoryAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["mpv"] = "Player",
            ["Cache"] = "Player",
            ["Media"] = "Player",
            ["MediaInfo"] = "Player",
            ["Audio"] = "Player",
            ["Deinterlace"] = "Player",
            ["Decoder"] = "Player",
            ["MpvPlayerEngineAdapter"] = "Player",
            ["VodProxy"] = "Vod",
            ["VodWeb"] = "Vod",
            ["VodPlayback"] = "Vod",
            ["LogoCache"] = "Logo",
            ["M3U Cache"] = "Playlist",
            ["TxtDetect"] = "Playlist",
            ["ChannelService"] = "Channel",
            ["ChannelList"] = "Channel",
            ["SourceLoader"] = "Channel",
            ["SourceLoader.RememberChannel"] = "Channel",
            ["SourceMemory"] = "Source",
            ["HealthMemory"] = "Health",
            ["ProbeMemory"] = "Probe",
            ["HealthColor"] = "Channel",
            ["Cursor"] = "Overlay",
            ["Fullscreen"] = "Overlay",
            ["Remote"] = "WebRemote",
            ["Epg"] = "EPG",
            ["Record"] = "Recording",
            ["Recordings"] = "Recording",
            ["Recordings.Remote"] = "Recording",
            ["ScheduledRecord"] = "Recording",
            ["StopRecording"] = "Recording",
            ["BackRecord"] = "Recording",
            ["RecordHTTP"] = "Recording",
            ["Download"] = "Update",
            ["Resume"] = "Playback",
            ["Timeline"] = "Timeshift",
            ["Program"] = "Timeshift",
            ["Seek"] = "Playback",
            ["BrowseHoverAudio"] = "Browse",
            ["BrowseWall"] = "Browse",
            ["Startup"] = "App",
            ["UserDataStore.Load"] = "App",
            ["UserDataStore.Save"] = "App",
            ["SYSTEM"] = "App",
            ["GatewayDiscovery"] = "Gateway",
            ["MediaProbe"] = "Probe"
        };

        private static readonly object _bufferLock = new object();
        private static readonly Queue<LogEntry> _buffer = new Queue<LogEntry>(MaxBufferedEntries);

        private static readonly object _fileLock = new object();
        private static string _logDirectory = "";
        private static string _logFilePath = "";
        private static string _debugLogFilePath = "";
        private static string _currentDate = "";
        private static StreamWriter? _mainWriter;
        private static StreamWriter? _debugWriter;

        private const int MAX_LOG_FILES = 14;

        public static void InitializeFileLogging(string logDir)
        {
            if (string.IsNullOrEmpty(logDir)) return;

            lock (_fileLock)
            {
                CloseWritersLocked();
                _logDirectory = logDir;
                if (!Directory.Exists(_logDirectory))
                {
                    try { Directory.CreateDirectory(_logDirectory); } catch { return; }
                }

                _currentDate = DateTime.Now.ToString("yyyyMMdd");
                _logFilePath = Path.Combine(_logDirectory, $"SrcBox-{_currentDate}.log");
                _debugLogFilePath = Path.Combine(_logDirectory, $"SrcBox-{_currentDate}.debug.log");

                var stamp = DateTime.Now.ToString("HH:mm:ss.fff");
                AppendLineLocked(ref _mainWriter, _logFilePath, $"[{stamp}][INFO][Logger] [App] 日志文件创建: {_logFilePath}");
                if (MinimumLevel <= LogLevel.Debug)
                {
                    AppendLineLocked(ref _debugWriter, _debugLogFilePath, $"[{stamp}][INFO][Logger] [App] Debug日志文件创建: {_debugLogFilePath}");
                }
            }
        }

        private static void CloseWritersLocked()
        {
            try { _mainWriter?.Dispose(); } catch { }
            try { _debugWriter?.Dispose(); } catch { }
            _mainWriter = null;
            _debugWriter = null;
        }

        private static void EnsureLogPathLocked()
        {
            var today = DateTime.Now.ToString("yyyyMMdd");
            if (today == _currentDate) return;

            CloseWritersLocked();
            _currentDate = today;
            _logFilePath = Path.Combine(_logDirectory, $"SrcBox-{_currentDate}.log");
            _debugLogFilePath = Path.Combine(_logDirectory, $"SrcBox-{_currentDate}.debug.log");
        }

        /// <summary>
        /// Appends through a kept-open writer instead of opening a FileStream per line; the writer is
        /// flushed on every line (AutoFlush) so a crash still leaves the log on disk. Sharing ReadWrite
        /// lets the debug window and the bundle exporter read the file while the app is running.
        /// </summary>
        private static void AppendLineLocked(ref StreamWriter? writer, string path, string line)
        {
            try
            {
                if (writer == null)
                {
                    var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
                }
                writer.WriteLine(line);
            }
            catch
            {
                try { writer?.Dispose(); } catch { }
                writer = null;
            }
        }

        private static void WriteToFiles(string line, LogLevel level)
        {
            if (string.IsNullOrEmpty(_logDirectory)) return;

            lock (_fileLock)
            {
                try
                {
                    EnsureLogPathLocked();
                    var debugCapture = MinimumLevel <= LogLevel.Debug;
                    if (level >= LogLevel.Info)
                    {
                        AppendLineLocked(ref _mainWriter, _logFilePath, line);
                        // With detailed capture on, the .debug.log is the complete session record.
                        if (debugCapture) AppendLineLocked(ref _debugWriter, _debugLogFilePath, line);
                    }
                    else if (debugCapture)
                    {
                        AppendLineLocked(ref _debugWriter, _debugLogFilePath, line);
                    }
                }
                catch { }
            }
        }

        public static void CleanupOldLogFiles()
        {
            try
            {
                if (!Directory.Exists(_logDirectory)) return;

                var files = Directory.GetFiles(_logDirectory, "SrcBox-*.log");
                if (files.Length <= MAX_LOG_FILES) return;

                var sortedFiles = files
                    .Select(f => new FileInfo(f))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ToList();

                var toDelete = sortedFiles.Skip(MAX_LOG_FILES);
                foreach (var file in toDelete)
                {
                    try { file.Delete(); } catch { }
                }
            }
            catch { }
        }

        public static string? GetLatestLogFile()
        {
            if (string.IsNullOrEmpty(_logDirectory) || !Directory.Exists(_logDirectory)) return null;
            lock (_fileLock)
            {
                EnsureLogPathLocked();
                return _logFilePath;
            }
        }

        public static string? GetLatestDebugLogFile()
        {
            if (string.IsNullOrEmpty(_logDirectory) || !Directory.Exists(_logDirectory)) return null;
            lock (_fileLock)
            {
                EnsureLogPathLocked();
                return _debugLogFilePath;
            }
        }

        public static string? GetLogDirectory() => _logDirectory;

        /// <summary>Snapshot of the in-memory buffer, oldest first.</summary>
        public static List<LogEntry> GetRecentEntries(int max = MaxBufferedEntries)
        {
            lock (_bufferLock)
            {
                if (max <= 0 || max >= _buffer.Count) return new List<LogEntry>(_buffer);
                return _buffer.Skip(_buffer.Count - max).ToList();
            }
        }

        public static int BufferedCount
        {
            get { lock (_bufferLock) return _buffer.Count; }
        }

        private static void AddToBuffer(LogEntry entry)
        {
            lock (_bufferLock)
            {
                _buffer.Enqueue(entry);
                while (_buffer.Count > MaxBufferedEntries) _buffer.Dequeue();
            }
        }

        /// <summary>
        /// Splits the leading "[Tag]" from a message. Unlike the old fixed length rule this accepts any
        /// reasonable tag length, so "[ChannelService]" or "[M3U Cache]" are still recognized as domains.
        /// </summary>
        private static void SplitTag(string message, out string category, out string body, out bool hasTag)
        {
            category = "General";
            body = message;
            hasTag = false;
            if (string.IsNullOrEmpty(message) || message[0] != '[') return;

            var endIdx = message.IndexOf(']', 1);
            if (endIdx < 2 || endIdx > 40) return;

            var tag = message.Substring(1, endIdx - 1).Trim();
            if (tag.Length == 0) return;
            foreach (var c in tag)
            {
                if (c == '[' || c == ']' || c == '\r' || c == '\n') return;
            }

            category = CategoryAliases.TryGetValue(tag, out var canonical) ? canonical : tag;
            body = message.Substring(endIdx + 1).TrimStart(' ', ']');
            hasTag = true;
        }

        private static void RaiseMessage(string display)
        {
            var handler = OnMessage;
            if (handler == null) return;
            foreach (var d in handler.GetInvocationList())
            {
                try { ((Action<string>)d)(display); } catch { }
            }
        }

        private static void RaiseEntry(LogEntry entry)
        {
            var handler = OnEntry;
            if (handler == null) return;
            foreach (var d in handler.GetInvocationList())
            {
                try { ((Action<LogEntry>)d)(entry); } catch { }
            }
        }

        public static void Log(string message, LogLevel level = LogLevel.Info, [CallerMemberName] string caller = "", [CallerFilePath] string filePath = "")
        {
            if (!IsLevelEnabled(level)) return;

            var now = DateTime.Now;
            var redacted = LogRedactor.Redact(message ?? string.Empty);
            SplitTag(redacted, out var category, out var body, out var hasTag);

            var fileName = Path.GetFileNameWithoutExtension(filePath);
            var callerName = string.IsNullOrEmpty(fileName)
                ? (caller ?? string.Empty)
                : (string.IsNullOrEmpty(caller) ? fileName : $"{fileName}.{caller}");

            var levelText = LevelToText(level);
            var display = $"[{now:HH:mm:ss}] [{levelText}] [{category}] {body}";
            // Write the canonical domain tag to the file as well so aliases like [mpv] or [HealthColor]
            // never split one module across two names.
            var fileMessage = hasTag ? $"[{category}] {body}" : redacted;
            var fileFormat = $"[{now:HH:mm:ss.fff}][{levelText}][{callerName}] {fileMessage}";
            var entry = new LogEntry(now, level, category, callerName, body, fileFormat);

            AddToBuffer(entry);
            RaiseMessage(display);
            RaiseEntry(entry);
            WriteToFiles(fileFormat, level);
        }

        public static void Trace(string message, [CallerMemberName] string caller = "", [CallerFilePath] string filePath = "")
            => Log(message, LogLevel.Trace, caller, filePath);

        public static void Debug(string message, [CallerMemberName] string caller = "", [CallerFilePath] string filePath = "")
            => Log(message, LogLevel.Debug, caller, filePath);

        public static void Info(string message, [CallerMemberName] string caller = "", [CallerFilePath] string filePath = "")
            => Log(message, LogLevel.Info, caller, filePath);

        public static void Warn(string message, [CallerMemberName] string caller = "", [CallerFilePath] string filePath = "")
            => Log(message, LogLevel.Warning, caller, filePath);

        public static void Error(string message, [CallerMemberName] string caller = "", [CallerFilePath] string filePath = "")
            => Log(message, LogLevel.Error, caller, filePath);

        public static void Fatal(string message, [CallerMemberName] string caller = "", [CallerFilePath] string filePath = "")
            => Log(message, LogLevel.Fatal, caller, filePath);
    }
}
