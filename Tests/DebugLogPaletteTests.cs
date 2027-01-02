using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// The debug log window had a native white title bar in the dark theme and mixed every level into one
    /// flat text box. These checks keep the fix in place: both palettes define the level colors, the
    /// window draws its own chrome with theme-aware brushes, the old debug-mode toggle stays gone, and
    /// the default load stays capped at the latest 500 entries.
    /// </summary>
    [TestClass]
    public class DebugLogPaletteTests
    {
        private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static readonly string[] LogKeys =
        {
            "LogTraceBrush", "LogDebugBrush", "LogInfoBrush", "LogWarnBrush",
            "LogErrorBrush", "LogFatalBrush", "LogBadgeBackgroundBrush",
            "LogRowHoverBrush", "LogRowSelectedBrush"
        };

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(DebugLogPaletteTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "LibmpvIptvClient.csproj"))) return dir.FullName;
            }
            return null;
        }

        private static string Source(string relativePath)
        {
            var root = FindRepoRoot();
            if (root == null) return "";
            var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }

        private static XDocument Theme(string theme)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Resources", $"Colors.{theme}.xaml");
            Assert.IsTrue(File.Exists(path), $"theme dictionary not found: {path}");
            return XDocument.Load(path);
        }

        private static XElement? Find(XDocument doc, string key)
            => doc.Root?.Elements().FirstOrDefault(e => (string?) e.Attribute(Xaml + "Key") == key);

        [TestMethod]
        public void BothThemesDefineEveryLogLevelColor()
        {
            var dark = Theme("Dark");
            var light = Theme("Light");
            foreach (var key in LogKeys)
            {
                var darkElement = Find(dark, key);
                var lightElement = Find(light, key);
                Assert.IsNotNull(darkElement, $"Colors.Dark.xaml must define {key}");
                Assert.IsNotNull(lightElement, $"Colors.Light.xaml must define {key}");
                Assert.AreEqual("SolidColorBrush", darkElement!.Name.LocalName, key);
                Assert.AreEqual("SolidColorBrush", lightElement!.Name.LocalName, key);
                Assert.IsFalse(string.IsNullOrWhiteSpace((string?) darkElement.Attribute("Color")), key);
                Assert.IsFalse(string.IsNullOrWhiteSpace((string?) lightElement.Attribute("Color")), key);
            }
        }

        [TestMethod]
        public void DebugWindow_UsesCustomChromeAndThemeAwareBrushes()
        {
            var xaml = Source("Windows/Others/DebugWindow.xaml");
            if (xaml.Length == 0) return; // not running from the source tree

            StringAssert.Contains(xaml, "shell:WindowChrome", "the debug window must draw its own title bar");
            StringAssert.Contains(xaml, "WindowStyle=\"None\"", "a native title bar would turn white in the dark theme");
            StringAssert.Contains(xaml, "Background=\"{DynamicResource TitleBarBrush}\"");
            StringAssert.Contains(xaml, "Background=\"{DynamicResource AppBackgroundBrush}\"");
            StringAssert.Contains(xaml, "{DynamicResource LogErrorBrush}");
            StringAssert.Contains(xaml, "{DynamicResource LogWarnBrush}");
            StringAssert.Contains(xaml, "x:Static diag:LogLevel.Warning", "log rows color their level badge by level");
        }

        [TestMethod]
        public void DebugWindow_HasNoDebugModeToggle()
        {
            var xaml = Source("Windows/Others/DebugWindow.xaml");
            var code = Source("Windows/Others/DebugWindow.xaml.cs");
            if (xaml.Length == 0 || code.Length == 0) return;

            Assert.IsFalse(xaml.Contains("UI_DebugMode"), "the debug-mode toggle was replaced by the level selection");
            Assert.IsFalse(code.Contains("DebugLoggingEnabled"), "the old toggle setting is gone");
            StringAssert.Contains(xaml, "UI_LogLevel", "the level dropdown is the single capture switch");
            StringAssert.Contains(code, "Logger.MinimumLevel = LogLevelSelection.ToCaptureMinimum",
                "picking a level must drive detailed capture without a separate toggle");
        }

        [TestMethod]
        public void DebugWindow_ShowsOnlyTheSelectedLevel_AndLoadsLatest500ByDefault()
        {
            var code = Source("Windows/Others/DebugWindow.xaml.cs");
            if (code.Length == 0) return;

            StringAssert.Contains(code, "LogViewFilter.Matches", "rows must go through the exact-level view filter");
            StringAssert.Contains(code, "LogLevelSelection.ToViewLevel", "the selected level is an exact view filter");
            StringAssert.Contains(code, "MaxVisibleEntries", "the window caps how many rows it keeps");
            StringAssert.Contains(code, "MaxVisibleEntries = 500", "default load is the latest 500 entries");
        }
    }
}
