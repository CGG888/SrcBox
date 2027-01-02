using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Xml.Linq;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PlaybackStatusPaletteTests
    {
        private static readonly Dictionary<string, string> TitleBarReferenceColors = new()
        {
            ["StatusLiveBrush"] = "#FFE5484D",
            ["StatusReplayBrush"] = "#FF3B82F6",
            ["StatusTimeshiftBrush"] = "#FFD99A2B",
            ["StatusVodBrush"] = "#FF35C759",
            ["StatusRecordingBrush"] = "#FF9B7BD4",
            ["StatusLocalBrush"] = "#FF8E8E93"
        };

        [DataTestMethod]
        [DataRow("Colors.Dark.xaml")]
        [DataRow("Colors.Light.xaml")]
        public void PlaybackPalette_MatchesTheTitleBarReferenceInBothThemes(string file)
        {
            var colors = ReadPalette(file);
            foreach (var pair in TitleBarReferenceColors)
            {
                Assert.AreEqual(pair.Value, colors[pair.Key], $"{file}: {pair.Key} must use the title-bar reference colour");
            }

            Assert.AreEqual(colors["StatusLiveBrush"], colors["StatusLiveFillBrush"], $"{file}: live tint and fill must agree");
            Assert.AreEqual(colors["StatusReplayBrush"], colors["StatusReplayFillBrush"], $"{file}: replay tint and fill must agree");
            Assert.AreEqual(colors["StatusTimeshiftBrush"], colors["StatusTimeshiftFillBrush"], $"{file}: timeshift tint and fill must agree");
        }

        [DataTestMethod]
        [DataRow("Colors.Dark.xaml")]
        [DataRow("Colors.Light.xaml")]
        public void TimelineModeKeys_ResolveToExistingStatusResources(string file)
        {
            var colors = ReadPalette(file);
            foreach (TimelineSegmentMode mode in Enum.GetValues(typeof(TimelineSegmentMode)))
            {
                var key = TimeshiftTimeline.BrushKeyFor(mode);
                Assert.IsTrue(colors.ContainsKey(key), $"{file}: timeline mode {mode} points at missing resource {key}");
            }
        }

        [TestMethod]
        public void BookingMarkers_UseTheSharedGreenInBothThemes()
        {
            foreach (var file in new[] { "Colors.Dark.xaml", "Colors.Light.xaml" })
            {
                var colors = ReadPalette(file);
                Assert.AreEqual("#FF35C759", colors["StatusBookBrush"], $"{file}: booking markers must be green");
                Assert.AreEqual(colors["StatusVodBrush"], colors["StatusBookBrush"], $"{file}: booking and VOD share the palette green");
            }
        }

        [TestMethod]
        public void OverlayPlaybackStatus_RendersAsAFilledBadgeWithWhiteText()
        {
            WpfTestHost.EnsureAppResources();
            WpfTestHost.Invoke(() =>
            {
                var overlay = new OverlayControls();
                var badge = (System.Windows.Controls.Border)overlay.FindName("StatusIndicatorInner");
                var label = (System.Windows.Controls.TextBlock)overlay.FindName("TxtStatusInner");
                var statusBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));

                overlay.SetPlaybackStatus("Live", statusBrush);

                Assert.AreEqual(System.Windows.Visibility.Visible, badge.Visibility);
                Assert.AreSame(statusBrush, badge.Background, "the overlay badge must be filled with the playback status colour");
                Assert.AreEqual(Colors.White, ((SolidColorBrush)label.Foreground).Color, "the badge label must match the white title-bar label");

                overlay.SetPlaybackStatus("", statusBrush);
                Assert.AreEqual(System.Windows.Visibility.Collapsed, badge.Visibility);
            });
        }

        [TestMethod]
        public void WindowPlaybackStatusBadges_UseTheSameFilledTreatmentAsTheTitleBar()
        {
            var xaml = XDocument.Load(Path.Combine(RepoRoot(), "MainWindow.xaml"));
            var styles = XDocument.Load(Path.Combine(RepoRoot(), "Styles", "PlayerStyles.xaml"));
            XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

            foreach (var name in new[] { "PlaybackStatusIndicator", "BottomStatusIndicator" })
            {
                var badge = xaml.Descendants(presentation + "Border")
                    .Single(e => (string?)e.Attribute(x + "Name") == name);
                Assert.AreEqual("{Binding PlaybackStatusBrush}", (string?)badge.Attribute("Background"), $"{name} must be filled with the playback status colour");

                var label = badge.Elements(presentation + "TextBlock").Single();
                var foreground = (string?)label.Attribute("Foreground") ?? StyleSetterValue(styles, label, "Foreground");
                Assert.AreEqual("White", foreground, $"{name} must use a white label like the title bar");
            }
        }

        [TestMethod]
        public void PlaybackStatusBadges_ShareTheSameTitleBarMetricsInEveryHost()
        {
            var styles = XDocument.Load(Path.Combine(RepoRoot(), "Styles", "PlayerStyles.xaml"));
            var main = XDocument.Load(Path.Combine(RepoRoot(), "MainWindow.xaml"));
            var overlay = XDocument.Load(Path.Combine(RepoRoot(), "Controls", "Components", "OverlayControls.xaml"));
            XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

            var borderStyle = FindStyle(styles, "PlaybackStatusBadge");
            Assert.AreEqual("3", StyleSetterValue(borderStyle, "CornerRadius"));
            Assert.AreEqual("6,3", StyleSetterValue(borderStyle, "Padding"));
            Assert.AreEqual("Center", StyleSetterValue(borderStyle, "VerticalAlignment"));

            var labelStyle = FindStyle(styles, "PlaybackStatusBadgeLabel");
            Assert.AreEqual("11", StyleSetterValue(labelStyle, "FontSize"));
            Assert.AreEqual("SemiBold", StyleSetterValue(labelStyle, "FontWeight"));
            Assert.AreEqual("White", StyleSetterValue(labelStyle, "Foreground"));
            Assert.AreEqual("Center", StyleSetterValue(labelStyle, "VerticalAlignment"));

            var titleBadges = main.Descendants(presentation + "Border")
                .Where(e => (string?)e.Attribute("Background") == "{Binding PlaybackInfoModeBrush}")
                .ToList();
            Assert.AreEqual(2, titleBadges.Count, "the title bar and the video top overlay must both show the playback mode badge");
            foreach (var badge in titleBadges)
            {
                Assert.AreEqual("PlaybackStatusBadge", StyleKey(badge), "the mode badge must take its metrics from the shared border style");
                var label = badge.Elements(presentation + "TextBlock").Single();
                Assert.AreEqual("PlaybackStatusBadgeLabel", StyleKey(label), "the mode label must take its typography from the shared label style");
                Assert.IsNull(label.Attribute("FontSize"), "the mode label must not override the shared font size");
            }

            // Windowed bottom bar: in front of the play/pause button.
            var bottom = main.Descendants(presentation + "Border").Single(e => (string?)e.Attribute(x + "Name") == "BottomStatusIndicator");
            Assert.AreEqual("PlaybackStatusBadge", StyleKey(bottom));
            Assert.IsNull(bottom.Attribute("Height"), "the bottom badge must size to its text instead of the old fixed 32px height");
            Assert.IsNull(bottom.Attribute("Padding"), "the bottom badge must not override the shared padding");
            Assert.IsNull(bottom.Attribute("CornerRadius"), "the bottom badge must not override the shared corner radius");
            var bottomLabel = bottom.Elements(presentation + "TextBlock").Single();
            Assert.AreEqual("PlaybackStatusBadgeLabel", StyleKey(bottomLabel));
            Assert.IsNull(bottomLabel.Attribute("FontSize"), "the bottom label must not override the shared font size");
            Assert.IsNull(bottomLabel.Attribute("FontWeight"), "the bottom label must not override the shared font weight");

            // Fullscreen overlay controls: in front of the play/pause button.
            var overlayBadge = overlay.Descendants(presentation + "Border").Single(e => (string?)e.Attribute(x + "Name") == "StatusIndicatorInner");
            Assert.AreEqual("StatusIndicatorStyle", StyleKey(overlayBadge));
            var overlayStyle = overlay.Root!.Elements(presentation + "Window.Resources")
                .Elements(presentation + "Style")
                .Single(e => (string?)e.Attribute(x + "Key") == "StatusIndicatorStyle");
            Assert.AreEqual("{StaticResource PlaybackStatusBadge}", (string?)overlayStyle.Attribute("BasedOn"), "the overlay badge must inherit the shared border style");
            Assert.IsNull(StyleSetterValue(overlayStyle, "CornerRadius"), "the overlay badge must not override the shared corner radius");
            Assert.IsNull(StyleSetterValue(overlayStyle, "Padding"), "the overlay badge must not override the shared padding");
            var overlayLabel = overlayBadge.Elements(presentation + "TextBlock").Single();
            Assert.AreEqual("PlaybackStatusBadgeLabel", StyleKey(overlayLabel));
            Assert.IsNull(overlayLabel.Attribute("FontSize"), "the overlay label must not override the shared font size");
            Assert.IsNull(overlayLabel.Attribute("FontWeight"), "the overlay label must not override the shared font weight");
        }

        [TestMethod]
        public void PlaybackModeBrushes_ShareTheTitleBarAndLegacyIndicatorPalette()
        {
            WpfTestHost.Invoke(() =>
            {
                var app = System.Windows.Application.Current
                    ?? new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                var palette = new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/SrcBox;component/Resources/Colors.Dark.xaml", UriKind.Absolute)
                };
                app.Resources.MergedDictionaries.Add(palette);
                try
                {
                    var shell = new MainShellViewModel();
                    var expectedKeys = new Dictionary<PlaybackMode, string>
                    {
                        [PlaybackMode.Live] = "StatusLiveBrush",
                        [PlaybackMode.Replay] = "StatusReplayBrush",
                        [PlaybackMode.Timeshift] = "StatusTimeshiftBrush",
                        [PlaybackMode.Vod] = "StatusVodBrush",
                        [PlaybackMode.RecordingPlayback] = "StatusRecordingBrush",
                        [PlaybackMode.LocalFile] = "StatusLocalBrush"
                    };

                    foreach (var pair in expectedKeys)
                    {
                        shell.PlaybackMode = pair.Key;
                        shell.RefreshPlaybackInfo();
                        var expected = (SolidColorBrush)palette[pair.Value];
                        var titleBarBrush = shell.PlaybackInfoModeBrush as SolidColorBrush;
                        Assert.IsNotNull(titleBarBrush, $"{pair.Key}: title bar has no solid status brush");
                        Assert.AreEqual(expected.Color, titleBarBrush!.Color, $"{pair.Key}: title bar colour drifted");

                        var indicatorBrush = shell.ResolvePlaybackStatusBrush(shell.ResolvePlaybackStatusBrushKind(pair.Key)) as SolidColorBrush;
                        Assert.IsNotNull(indicatorBrush, $"{pair.Key}: indicator has no solid status brush");
                        Assert.AreEqual(expected.Color, indicatorBrush!.Color, $"{pair.Key}: title bar and indicators must share one colour");
                    }
                }
                finally
                {
                    app.Resources.MergedDictionaries.Remove(palette);
                }
            });
        }

        [TestMethod]
        public void EpgProgram_ExposesLanguageIndependentSlotStates()
        {
            var now = DateTime.Now;
            var live = new EpgProgram { Start = now.AddMinutes(-5), End = now.AddMinutes(5) };
            var replayable = new EpgProgram { Start = now.AddMinutes(-90), End = now.AddMinutes(-30) };
            var expired = new EpgProgram { Start = now.AddDays(-8).AddMinutes(-30), End = now.AddDays(-8) };
            var scheduled = new EpgProgram { Start = now.AddMinutes(30), End = now.AddMinutes(60) };

            Assert.IsTrue(live.IsLiveSlot);
            Assert.IsFalse(live.IsReplayableSlot);
            Assert.IsTrue(replayable.IsReplayableSlot);
            Assert.IsFalse(replayable.IsLiveSlot);
            Assert.AreEqual(EpgProgramTimeState.Expired, expired.TimeState);
            Assert.IsTrue(scheduled.IsScheduledSlot);
            Assert.IsFalse(scheduled.IsLiveSlot);
        }

        private static Dictionary<string, string> ReadPalette(string file)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Resources", file);
            Assert.IsTrue(File.Exists(path), $"palette not found: {path}");
            return XDocument.Load(path).Root!.Elements()
                .Where(e => e.Name.LocalName == "SolidColorBrush")
                .ToDictionary(
                    e => e.Attributes().First(a => a.Name.LocalName == "Key").Value,
                    e => e.Attributes().First(a => a.Name.LocalName == "Color").Value);
        }

        private static XElement FindStyle(XDocument styles, string key)
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var style = styles.Root!.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "Style" && (string?)e.Attribute(x + "Key") == key);
            Assert.IsNotNull(style, $"shared style {key} is missing");
            return style!;
        }

        private static string? StyleSetterValue(XElement style, string property)
            => style.Elements()
                .Where(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == property)
                .Select(e => (string?)e.Attribute("Value"))
                .FirstOrDefault();

        private static string? StyleSetterValue(XDocument styles, XElement element, string property)
        {
            var key = StyleKey(element);
            if (key == null) return null;
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var style = styles.Root?.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "Style" && (string?)e.Attribute(x + "Key") == key);
            return style == null ? null : StyleSetterValue(style, property);
        }

        private static string? StyleKey(XElement element)
        {
            const string prefix = "{StaticResource ";
            var reference = (string?)element.Attribute("Style");
            if (reference == null || !reference.StartsWith(prefix, StringComparison.Ordinal) || !reference.EndsWith("}", StringComparison.Ordinal))
                return null;
            return reference.Substring(prefix.Length, reference.Length - prefix.Length - 1).Trim();
        }

        private static string RepoRoot()
        {
            var directory = new DirectoryInfo(Path.GetDirectoryName(typeof(PlaybackStatusPaletteTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && directory != null; i++, directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "LibmpvIptvClient.csproj"))) return directory.FullName;
            }
            throw new DirectoryNotFoundException("repository root not found");
        }
    }
}
