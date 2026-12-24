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
            XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

            foreach (var name in new[] { "PlaybackStatusIndicator", "BottomStatusIndicator" })
            {
                var badge = xaml.Descendants(presentation + "Border")
                    .Single(e => (string?)e.Attribute(x + "Name") == name);
                Assert.AreEqual("{Binding PlaybackStatusBrush}", (string?)badge.Attribute("Background"), $"{name} must be filled with the playback status colour");

                var label = badge.Elements(presentation + "TextBlock").Single();
                Assert.AreEqual("White", (string?)label.Attribute("Foreground"), $"{name} must use a white label like the title bar");
            }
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
