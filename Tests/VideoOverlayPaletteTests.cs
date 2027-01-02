using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Surfaces that float over the video (video info bar, Tab media info panel, shortcuts panel, floating
    /// top / bottom bars) must keep the dark overlay palette in the light theme as well: the overlay
    /// background and its text have to look the same as in dark mode and stay readable over any video.
    /// </summary>
    [TestClass]
    public class VideoOverlayPaletteTests
    {
        private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static readonly string[] OverlayKeys =
        {
            "OverlayBackgroundBrush",
            "StatusIndicatorBackgroundBrush",
            "TopOverlayScrimBrush",
            "ShortcutsPanelBackgroundBrush",
            "ShortcutsDescTextBrush",
            "ShortcutsKeyTextBrush",
            "VideoInfoOverlayBackgroundBrush",
            "VideoInfoPrimaryTextBrush",
            "VideoInfoSecondaryTextBrush",
            "MediaInfoPanelBackgroundBrush",
            "MediaInfoPanelBorderBrush",
            "MediaInfoPrimaryTextBrush",
            "MediaInfoSecondaryTextBrush",
            "MediaInfoMutedTextBrush",
            "MediaInfoDividerBrush",
            "MediaInfoHintBackgroundBrush",
        };

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(VideoOverlayPaletteTests).Assembly.Location) ?? AppContext.BaseDirectory);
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

        private static string Describe(XElement element)
        {
            if (element.Name.LocalName == "LinearGradientBrush")
            {
                var stops = element.Elements().Where(e => e.Name.LocalName == "GradientStop")
                    .Select(e => $"{(string?) e.Attribute("Color")}@{(string?) e.Attribute("Offset")}");
                return element.Name.LocalName + ":" + string.Join(",", stops);
            }
            return element.Name.LocalName + ":" + (string?) element.Attribute("Color");
        }

        [TestMethod]
        public void LightTheme_VideoOverlayTokens_MatchTheDarkTheme()
        {
            var light = Theme("Light");
            var dark = Theme("Dark");
            foreach (var key in OverlayKeys)
            {
                var lightElement = Find(light, key);
                var darkElement = Find(dark, key);
                Assert.IsNotNull(darkElement, $"Colors.Dark.xaml must define {key}");
                Assert.IsNotNull(lightElement, $"Colors.Light.xaml must define {key}");
                Assert.AreEqual(Describe(darkElement!), Describe(lightElement!),
                    $"{key} floats over the video and must use the same dark overlay value in both themes");
            }
        }

        [TestMethod]
        public void FloatingVideoSurfaces_AlwaysApplyTheDarkOverlayPalette()
        {
            var shortcuts = Source("Windows/Settings/ShortcutsWindow.xaml.cs");
            if (shortcuts.Length == 0) return; // not running from the source tree
            StringAssert.Contains(shortcuts, "UseDarkPalette(this, true)",
                "the shortcuts panel floats over the video and must always use the dark overlay palette");

            var fullscreen = Source("MainWindow.Fullscreen.partial.cs");
            StringAssert.Contains(fullscreen, "UseDarkPalette(_overlayManager.OverlayWpf, true)",
                "the floating bottom bar must always use the dark overlay palette");
            StringAssert.Contains(fullscreen, "UseDarkPalette(_shell.WindowStateActions.TopOverlay, true)",
                "the floating top bar must always use the dark overlay palette");

            var overlayManager = Source("Architecture/Presentation/View/MainWindowOverlayManager.cs");
            StringAssert.Contains(overlayManager, "UseDarkPalette(_overlayWpf, true)",
                "a bottom bar created while windowed must use the dark overlay palette too");

            var startup = Source("MainWindow.EventsAndStartup.partial.cs");
            StringAssert.Contains(startup, "UseDarkPalette(topOverlay, true)",
                "the windowed minimal top bar floats over the video and must use the dark overlay palette");

            var mainXaml = Source("MainWindow.xaml");
            StringAssert.Contains(mainXaml, "x:Name=\"VideoInfoOverlay\" Background=\"{DynamicResource VideoInfoOverlayBackgroundBrush}\"");
            StringAssert.Contains(mainXaml, "Background=\"{DynamicResource MediaInfoPanelBackgroundBrush}\"");
        }

        [TestMethod]
        public void LightTheme_VideoOverlayTextIsReadableOnTheDarkBackground()
        {
            // The video top info bar paints its title white in XAML; its background/helper text tokens must
            // therefore stay light-on-dark in the light theme as well (the old light values were white-ish,
            // which made the white title invisible).
            var light = Theme("Light");
            var background = Describe(Find(light, "VideoInfoOverlayBackgroundBrush")!);
            Assert.IsTrue(background.Contains("#99000000"), background);
            var secondary = Describe(Find(light, "VideoInfoSecondaryTextBrush")!);
            Assert.IsTrue(secondary.Contains("#A6FFFFFF"), secondary);
            var mediaBackground = Describe(Find(light, "MediaInfoPanelBackgroundBrush")!);
            Assert.IsTrue(mediaBackground.Contains("#EB141418"), mediaBackground);
        }
    }
}
