using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// The shortcuts help window must document the Tab video-info toggle and the mouse wheel over the
    /// EPG programme strip (pans the EPG progress bar left/right), with localized wording for all four
    /// languages, and the help must stay in sync with the real key/wheel handlers.
    /// </summary>
    [TestClass]
    public class ShortcutsHelpTests
    {
        private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(ShortcutsHelpTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "LibmpvIptvClient.csproj"))) return dir.FullName;
            }
            return null;
        }

        private static XDocument LoadShortcutsXaml(string root)
            => XDocument.Load(Path.Combine(root, "Windows", "Settings", "ShortcutsWindow.xaml"));

        private static XElement? RowFor(XDocument doc, string resourceKey)
        {
            return doc.Descendants(Presentation + "TextBlock")
                .FirstOrDefault(e => ((string?) e.Attribute("Text") ?? "").Contains($"{{DynamicResource {resourceKey}}}"));
        }

        [TestMethod]
        public void ShortcutsWindow_DocumentsTabVideoInfo_AndEpgWheelPanning()
        {
            var root = FindRepoRoot();
            if (root == null) return;
            var doc = LoadShortcutsXaml(root);

            var mediaInfo = RowFor(doc, "Shortcuts_MediaInfo");
            Assert.IsNotNull(mediaInfo, "Tab video info must be listed in the shortcuts help");
            Assert.AreEqual("4", (string?) mediaInfo!.Attribute("Grid.Row"));
            var interfaceGrid = mediaInfo.Parent;
            Assert.IsNotNull(interfaceGrid);
            Assert.AreEqual(6, interfaceGrid!.Elements(Presentation + "RowDefinition").Count() + CountInlineRowDefinitions(interfaceGrid),
                "the interface grid declares a row for the new Tab entry");
            Assert.IsTrue(mediaInfo.Parent!.Elements(Presentation + "TextBlock")
                    .Any(e => (string?) e.Attribute("Text") == "Tab" && (string?) e.Attribute("Grid.Row") == "4"),
                "the video info row must use the Tab key");

            var epgWheel = RowFor(doc, "Shortcuts_EpgWheel");
            Assert.IsNotNull(epgWheel, "mouse wheel over the EPG area must be listed in the shortcuts help");
            Assert.AreEqual("4", (string?) epgWheel!.Attribute("Grid.Row"));
            var keyLabel = epgWheel.Parent!.Elements(Presentation + "TextBlock")
                .FirstOrDefault(e => (string?) e.Attribute("Grid.Row") == "4" && (string?) e.Attribute("Grid.Column") == "0");
            Assert.IsNotNull(keyLabel);
            StringAssert.Contains((string?) keyLabel!.Attribute("Text") ?? "", "Shortcuts_WheelEpgArea");
            Assert.IsTrue(epgWheel.Parent!.Elements(Presentation + "RowDefinition").Count() + CountInlineRowDefinitions(epgWheel.Parent!) >= 5,
                "the playback grid declares a row for the new EPG wheel entry");
        }

        private static int CountInlineRowDefinitions(XElement grid)
        {
            // XAML uses either <Grid.RowDefinitions><RowDefinition/>...</Grid.RowDefinitions> or attribute-like shorthand;
            // the repository style uses the explicit element form, so this normally returns 0.
            return grid.Elements(Presentation + "Grid.RowDefinitions").Elements(Presentation + "RowDefinition").Count();
        }

        [TestMethod]
        public void ShortcutHelpKeys_ExistInAllFourLanguages_WithReadableWording()
        {
            var root = FindRepoRoot();
            if (root == null) return;
            var keys = new[]
            {
                "Shortcuts_MediaInfo",
                "Shortcuts_WheelEpgArea",
                "Shortcuts_EpgWheel",
                "Shortcuts_MouseWheel",
                "Shortcuts_EpgToggle",
                "Shortcuts_VolumeUp",
                "Shortcuts_VolumeDown",
                "Shortcuts_VolumeAdjust",
            };
            foreach (var language in new[] { "zh-CN", "en-US", "zh-TW", "ru-RU" })
            {
                var path = Path.Combine(root, "Resources", $"Strings.{language}.xaml");
                Assert.IsTrue(File.Exists(path), $"missing language file {language}");
                var text = File.ReadAllText(path);
                foreach (var key in keys)
                {
                    Assert.IsTrue(text.Contains($"x:Key=\"{key}\""), $"{language} is missing {key}");
                }
            }

            var zh = File.ReadAllText(Path.Combine(root, "Resources", "Strings.zh-CN.xaml"));
            StringAssert.Contains(zh, "<sys:String x:Key=\"Shortcuts_MediaInfo\">显示/隐藏视频信息</sys:String>");
            StringAssert.Contains(zh, "<sys:String x:Key=\"Shortcuts_WheelEpgArea\">滚轮（EPG 区域）</sys:String>");
            StringAssert.Contains(zh, "<sys:String x:Key=\"Shortcuts_EpgWheel\">左右移动 EPG 进度条</sys:String>");
            StringAssert.Contains(zh, "<sys:String x:Key=\"Shortcuts_MouseWheel\">滚轮（视频区域）</sys:String>");
            var en = File.ReadAllText(Path.Combine(root, "Resources", "Strings.en-US.xaml"));
            StringAssert.Contains(en, "<sys:String x:Key=\"Shortcuts_MediaInfo\">Show/hide video info</sys:String>");
            StringAssert.Contains(en, "<sys:String x:Key=\"Shortcuts_EpgWheel\">Move the EPG progress bar left/right</sys:String>");
        }

        [TestMethod]
        public void DocumentedShortcuts_MatchTheRealHandlers()
        {
            var root = FindRepoRoot();
            if (root == null) return;
            var actions = File.ReadAllText(Path.Combine(root, "Architecture", "Presentation", "Mvvm", "MainWindow", "MainWindowShortcutActionsViewModel.cs"));
            StringAssert.Contains(actions, "Key.Tab => modifiers == ModifierKeys.None ? MainWindowShortcutAction.ToggleMediaInfo",
                "Tab must still toggle the video info panel");

            var overlay = File.ReadAllText(Path.Combine(root, "Controls", "Components", "OverlayControls.xaml.cs"));
            StringAssert.Contains(overlay, "Timeline.HandleWheel(e)", "fullscreen overlay wheel over the EPG band must pan the timeline");

            var windowed = File.ReadAllText(Path.Combine(root, "Architecture", "Presentation", "View", "MainWindowWindowedInputManager.cs"));
            StringAssert.Contains(windowed, "TimelineWindowedForManager?.HandleWheel(e)",
                "windowed bottom bar wheel over the EPG band must pan the timeline");
        }
    }
}
