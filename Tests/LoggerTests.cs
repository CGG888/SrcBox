using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibmpvIptvClient.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Guards the debug-log contract: selecting a level shows ONLY that level, only DEBUG/TRACE enable
    /// detailed capture, the structured entry keeps its domain tag, subscriber failures never reach the
    /// playback path, and the legacy debug toggle migrates to the new level selection.
    /// </summary>
    [TestClass]
    public class LoggerTests
    {
        [TestMethod]
        public void LevelSelection_ShowsOnlyTheSelectedLevel()
        {
            var info = new LogEntry(DateTime.Now, LogLevel.Info, "Live", "C.M", "info", "raw");
            var warn = new LogEntry(DateTime.Now, LogLevel.Warning, "Live", "C.M", "warn", "raw");

            Assert.IsTrue(LogViewFilter.Matches(info, LogLevel.Info, null, null));
            Assert.IsFalse(LogViewFilter.Matches(warn, LogLevel.Info, null, null),
                "INFO selection must not also show WARN entries");
            Assert.IsTrue(LogViewFilter.Matches(warn, null, null, null),
                "All shows every level");
        }

        [TestMethod]
        public void LevelSelection_FiltersByModuleAndSearch()
        {
            var live = new LogEntry(DateTime.Now, LogLevel.Info, "Live", "A.B", "开始播放 channel=CCTV1", "raw");
            var epg = new LogEntry(DateTime.Now, LogLevel.Info, "EPG", "E.Load", "节目单加载完成", "raw");

            Assert.IsTrue(LogViewFilter.Matches(live, null, "Live", null));
            Assert.IsFalse(LogViewFilter.Matches(epg, null, "Live", null));
            Assert.IsTrue(LogViewFilter.Matches(live, null, null, "cctv1"), "search is case-insensitive");
            Assert.IsTrue(LogViewFilter.Matches(epg, null, null, "E.Load"), "caller is searchable");
            Assert.IsFalse(LogViewFilter.Matches(epg, null, null, "cctv1"));
        }

        [TestMethod]
        public void LevelSelection_OnlyDebugAndTraceEnableDetailedCapture()
        {
            Assert.AreEqual(LogLevel.Debug, LogLevelSelection.ToCaptureMinimum("Debug"));
            Assert.AreEqual(LogLevel.Trace, LogLevelSelection.ToCaptureMinimum("Trace"));
            Assert.AreEqual(LogLevel.Info, LogLevelSelection.ToCaptureMinimum("Info"));
            Assert.AreEqual(LogLevel.Info, LogLevelSelection.ToCaptureMinimum("Warning"),
                "filtering the view to WARN must not raise the capture minimum and lose errors");
            Assert.AreEqual(LogLevel.Info, LogLevelSelection.ToCaptureMinimum("Error"));
            Assert.AreEqual(LogLevel.Info, LogLevelSelection.ToCaptureMinimum("Fatal"));
            Assert.AreEqual(LogLevel.Info, LogLevelSelection.ToCaptureMinimum("All"));
            Assert.IsNull(LogLevelSelection.ToViewLevel("All"));
            Assert.AreEqual(LogLevel.Warning, LogLevelSelection.ToViewLevel("warn"));
            Assert.AreEqual(LogLevel.Warning, LogLevelSelection.ToViewLevel("Warning"));
        }

        [TestMethod]
        public void LevelSelection_NormalizesLegacyAndInvalidTokens()
        {
            Assert.AreEqual("All", LogLevelSelection.Normalize(null));
            Assert.AreEqual("All", LogLevelSelection.Normalize(""));
            Assert.AreEqual("All", LogLevelSelection.Normalize("verbose"));
            Assert.AreEqual("Debug", LogLevelSelection.Normalize("debug"));
            Assert.AreEqual("Warning", LogLevelSelection.Normalize("warn"));
            Assert.AreEqual("Info", LogLevelSelection.Normalize("information"));
            Assert.AreEqual("Fatal", LogLevelSelection.Normalize("critical"));
            Assert.AreEqual("All", LogLevelSelection.FromLevel(null));
            Assert.AreEqual("Error", LogLevelSelection.FromLevel(LogLevel.Error));
        }

        [TestMethod]
        public void Log_EmitsStructuredEntry_AndSplitsDomainTag()
        {
            var previous = Logger.MinimumLevel;
            var entries = new List<LogEntry>();
            void Handler(LogEntry e) => entries.Add(e);
            Logger.MinimumLevel = LogLevel.Debug;
            Logger.OnEntry += Handler;
            try
            {
                Logger.Debug("[RealtimeSubtitle] 字幕同步 tracks=10");
                Logger.Info("[EPG] 节目单加载完成");

                var subtitle = entries.FirstOrDefault(e => e.Category == "RealtimeSubtitle");
                Assert.IsNotNull(subtitle, "long domain tags beyond 13 chars must still be recognized");
                Assert.AreEqual(LogLevel.Debug, subtitle!.Level);
                Assert.AreEqual("DEBUG", subtitle.LevelText);
                Assert.AreEqual("字幕同步 tracks=10", subtitle.Message);
                Assert.IsTrue(subtitle.Caller.EndsWith("Log_EmitsStructuredEntry_AndSplitsDomainTag"));
                StringAssert.Contains(subtitle.RawText, "[RealtimeSubtitle]");
                Assert.IsTrue(entries.Any(e => e.Category == "EPG" && e.Message == "节目单加载完成"));
            }
            finally
            {
                Logger.OnEntry -= Handler;
                Logger.MinimumLevel = previous;
            }
        }

        [TestMethod]
        public void Log_NormalizesLegacyDomainAliases()
        {
            var previous = Logger.MinimumLevel;
            var entries = new List<LogEntry>();
            void Handler(LogEntry e) => entries.Add(e);
            Logger.MinimumLevel = LogLevel.Info;
            Logger.OnEntry += Handler;
            try
            {
                Logger.Info("[mpv] 初始化参数");
                Logger.Info("[HealthColor] 健康色");
                Logger.Info("[Cursor] 光标");
                Logger.Info("[LogoCache] 预热");
                Logger.Info("[ChannelService] 频道");
                Logger.Info("[Channel] 频道加载完成");

                Assert.AreEqual("Player", entries.Single(e => e.Message == "初始化参数").Category);
                Assert.AreEqual("Channel", entries.Single(e => e.Message == "健康色").Category);
                Assert.AreEqual("Overlay", entries.Single(e => e.Message == "光标").Category);
                Assert.AreEqual("Logo", entries.Single(e => e.Message == "预热").Category);
                var legacy = entries.Single(e => e.Message == "频道");
                Assert.AreEqual("Channel", legacy.Category);
                StringAssert.Contains(legacy.RawText, "[Channel] 频道",
                    "the canonical tag is written to the file too");
                Assert.IsFalse(legacy.RawText.Contains("[ChannelService]"));
                Assert.AreEqual(3, entries.Count(e => e.Category == "Channel"),
                    "HealthColor, ChannelService and Channel all land in the same Channel module");
            }
            finally
            {
                Logger.OnEntry -= Handler;
                Logger.MinimumLevel = previous;
            }
        }

        [TestMethod]
        public void Log_UnTaggedMessageFallsBackToGeneral()
        {
            var previous = Logger.MinimumLevel;
            var entries = new List<LogEntry>();
            void Handler(LogEntry e) => entries.Add(e);
            Logger.MinimumLevel = LogLevel.Info;
            Logger.OnEntry += Handler;
            try
            {
                Logger.Info("plain message without tag");
                Assert.IsTrue(entries.Any(e => e.Category == "General" && e.Message == "plain message without tag"));
            }
            finally
            {
                Logger.OnEntry -= Handler;
                Logger.MinimumLevel = previous;
            }
        }

        [TestMethod]
        public void Log_RespectsMinimumLevel_AndDebugCaptureAliasFollowsIt()
        {
            var previous = Logger.MinimumLevel;
            var received = new List<LogEntry>();
            void Handler(LogEntry e) => received.Add(e);
            Logger.OnEntry += Handler;
            try
            {
                Logger.MinimumLevel = LogLevel.Info;
                Assert.IsFalse(Logger.IsLevelEnabled(LogLevel.Debug));
                Assert.IsFalse(Logger.DebugEnabled);
                Logger.Debug("[Live] dropped debug");
                Assert.AreEqual(0, received.Count);

                Logger.MinimumLevel = LogLevel.Debug;
                Assert.IsTrue(Logger.DebugEnabled);
                Logger.Debug("[Live] kept debug=1");
                Assert.AreEqual(1, received.Count);

                Logger.MinimumLevel = LogLevel.Error;
                Logger.Warn("[Live] dropped warning");
                Logger.Info("[Live] dropped info");
                Logger.Error("[Live] kept error=1");
                Assert.AreEqual(2, received.Count);
            }
            finally
            {
                Logger.OnEntry -= Handler;
                Logger.MinimumLevel = previous;
            }
        }

        [TestMethod]
        public void Log_IsolatesSubscriberExceptions()
        {
            var previous = Logger.MinimumLevel;
            var received = 0;
            void Throwing(LogEntry _) => throw new InvalidOperationException("subscriber boom");
            void Counting(LogEntry _) => received++;
            Logger.MinimumLevel = LogLevel.Info;
            Logger.OnEntry += Throwing;
            Logger.OnEntry += Counting;
            try
            {
                Logger.Info("[Live] hello");
                Assert.AreEqual(1, received, "a throwing subscriber must not break the logger or later subscribers");
            }
            finally
            {
                Logger.OnEntry -= Throwing;
                Logger.OnEntry -= Counting;
                Logger.MinimumLevel = previous;
            }
        }

        [TestMethod]
        public void Log_KeepsRecentEntriesInBuffer()
        {
            var previous = Logger.MinimumLevel;
            Logger.MinimumLevel = LogLevel.Info;
            try
            {
                Logger.Info("[Logo] buffer-probe-xyz");
                var entries = Logger.GetRecentEntries();
                Assert.IsTrue(entries.Any(e => e.Message.Contains("buffer-probe-xyz")));
                Assert.IsTrue(entries.Count <= 5000, "buffer stays bounded");
                Assert.IsTrue(Logger.BufferedCount >= 1);
            }
            finally
            {
                Logger.MinimumLevel = previous;
            }
        }

        [TestMethod]
        public void Log_KeepsFullAddressesButMasksStandaloneSecrets()
        {
            var previous = Logger.MinimumLevel;
            var entries = new List<LogEntry>();
            void Handler(LogEntry e) => entries.Add(e);
            Logger.MinimumLevel = LogLevel.Info;
            Logger.OnEntry += Handler;
            try
            {
                Logger.Info("[Live] token=abc123 url=http://user:pass@host.example/x?token=secret");
                var entry = entries.FirstOrDefault(e => e.Category == "Live");
                Assert.IsNotNull(entry);
                StringAssert.Contains(entry!.Message, "url=http://user:pass@host.example/x?token=secret",
                    "addresses must reach the log verbatim");
                StringAssert.Contains(entry.Message, "token=***",
                    "standalone credential fields outside addresses stay masked");
                StringAssert.DoesNotMatch(entry.Message, new System.Text.RegularExpressions.Regex("abc123"));

                Logger.Info("[Live] 连接 192.168.1.50:8089 失败 fcc=239.0.0.1:8027");
                var network = entries.Last(e => e.Category == "Live");
                StringAssert.Contains(network.Message, "192.168.1.50:8089");
                StringAssert.Contains(network.Message, "239.0.0.1:8027");
            }
            finally
            {
                Logger.OnEntry -= Handler;
                Logger.MinimumLevel = previous;
            }
        }

        [TestMethod]
        public void OnMessage_KeepsDomainAndLevel()
        {
            var previous = Logger.MinimumLevel;
            var messages = new List<string>();
            void Handler(string m) => messages.Add(m);
            Logger.MinimumLevel = LogLevel.Info;
            Logger.OnMessage += Handler;
            try
            {
                Logger.Warn("[EPG] failed x=1");
                Assert.IsTrue(messages.Any(m => m.Contains("[WARN]") && m.Contains("[EPG]") && m.Contains("failed x=1")));
            }
            finally
            {
                Logger.OnMessage -= Handler;
                Logger.MinimumLevel = previous;
            }
        }

        [TestMethod]
        public void Settings_LegacyDebugToggleMigratesToDebugLevel()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-logsettings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, PlaybackSettings.FileName);
            try
            {
                File.WriteAllText(path, "{\"DebugLoggingEnabled\":true,\"SettingsSchemaVersion\":4}");
                var loaded = PlaybackSettings.LoadFrom(path);
                Assert.AreEqual("Debug", loaded.LogLevelFilter);

                loaded.SaveTo(path);
                var reloaded = PlaybackSettings.LoadFrom(path);
                Assert.AreEqual("Debug", reloaded.LogLevelFilter);
                Assert.IsFalse(File.ReadAllText(path).Contains("DebugLoggingEnabled"),
                    "the legacy toggle must not survive a save and override later selections");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [TestMethod]
        public void Settings_LogLevelFilterDefaultsToAll_AndRoundTrips()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-logsettings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, PlaybackSettings.FileName);
            try
            {
                Assert.AreEqual("All", new PlaybackSettings().LogLevelFilter);

                new PlaybackSettings { LogLevelFilter = "Error" }.SaveTo(path);
                Assert.AreEqual("Error", PlaybackSettings.LoadFrom(path).LogLevelFilter);

                File.WriteAllText(path, "{\"LogLevelFilter\":\"verbose\"}");
                Assert.AreEqual("All", PlaybackSettings.LoadFrom(path).LogLevelFilter,
                    "an unknown token falls back to All instead of breaking startup");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
