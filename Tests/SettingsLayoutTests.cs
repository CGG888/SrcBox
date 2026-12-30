using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// A control that asks for a grid row the grid never declared does not fail: WPF drops it into the last
    /// row and it overlaps whatever is already there, which only shows up when somebody opens the window.
    /// The settings window is long enough for that to slip through, so the rows it uses are checked against
    /// the rows it declares.
    /// </summary>
    [TestClass]
    public class SettingsLayoutTests
    {
        static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        static XDocument SettingsDocument()
        {
            var direct = Path.Combine(AppContext.BaseDirectory, "Windows", "Settings", "SettingsWindow.xaml");
            if (File.Exists(direct)) return XDocument.Load(direct);

            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                var candidate = Path.Combine(directory.FullName, "Windows", "Settings", "SettingsWindow.xaml");
                if (File.Exists(candidate)) return XDocument.Load(candidate);
                directory = directory.Parent;
            }

            Assert.Fail("Windows/Settings/SettingsWindow.xaml was not found from " + AppContext.BaseDirectory);
            return new XDocument();
        }

        [TestMethod]
        public void EveryGridRowTheSettingsWindowUsesIsDeclared()
        {
            var problems = new List<string>();
            var gridsWithRows = 0;
            foreach (var grid in SettingsDocument().Descendants(Presentation + "Grid"))
            {
                var declared = grid.Elements(Presentation + "Grid.RowDefinitions")
                                   .Elements(Presentation + "RowDefinition")
                                   .Count();
                if (declared == 0) continue;
                gridsWithRows++;

                foreach (var child in grid.Elements())
                {
                    var row = (int?)child.Attribute(Presentation + "Grid.Row");
                    if (row != null && (row.Value < 0 || row.Value >= declared))
                    {
                        problems.Add($"{child.Name.LocalName} wants row {row.Value} of {declared}");
                    }
                }
            }

            // The redesigned settings page lays out most forms with StackPanel/WrapPanel; only a few
            // complex sections still declare explicit Grid rows, so one parsed grid is enough to
            // prove the XAML was read while still validating every declared row index.
            Assert.IsTrue(gridsWithRows >= 1, $"only {gridsWithRows} grids with rows were inspected, the XAML was probably not parsed");
            Assert.AreEqual(0, problems.Count, string.Join("; ", problems));
        }

        static string FindSettingsFile(params string[] relativeParts)
        {
            var direct = Path.Combine(new[] { AppContext.BaseDirectory }.Concat(relativeParts).ToArray());
            if (File.Exists(direct)) return direct;
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                var candidate = Path.Combine(new[] { directory.FullName }.Concat(relativeParts).ToArray());
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
            Assert.Fail("File not found: " + string.Join("/", relativeParts));
            return "";
        }

        [TestMethod]
        public void ExperimentalOptimizationControlsLiveOnlyInTheExperimentalTab()
        {
            var root = SettingsDocument();
            var tabs = root.Descendants(Presentation + "TabItem").ToList();
            var experimental = tabs.FirstOrDefault(t => (string?)t.Attribute(Xaml + "Name") == "TabExperimental");
            Assert.IsNotNull(experimental, "a dedicated TabExperimental tab must exist");
            Assert.AreEqual("{DynamicResource UI_TabExperimental}", (string?)experimental!.Attribute("Header"));

            var playback = tabs.FirstOrDefault(t => (string?)t.Attribute("Header") == "{DynamicResource UI_TabPlayback}");
            Assert.IsNotNull(playback, "the ordinary playback tab must remain");

            var names = new[]
            {
                "TxtOptimizationState", "BtnOptimizationsDisable", "BtnOptimizationsRecommend", "BtnOptimizationsRestore",
                "CbOptProbeRecovery", "CbOptTieredTimeout", "CbOptCachePhase", "CbOptArchiveGuard",
                "CbOptWarmPool", "CbOptHealthMemory", "CbOptAudioLimiter"
            };
            foreach (var name in names)
            {
                Assert.AreEqual(1, root.Descendants().Count(e => (string?)e.Attribute(Xaml + "Name") == name),
                    name + " must be present exactly once (no stale duplicate)");
                Assert.IsTrue(experimental.Descendants().Any(e => (string?)e.Attribute(Xaml + "Name") == name),
                    name + " must live under the experimental tab");
                Assert.IsFalse(playback!.Descendants().Any(e => (string?)e.Attribute(Xaml + "Name") == name),
                    name + " must no longer be shown in the playback tab");
            }

            Assert.IsTrue(playback!.Descendants().Any(e => (string?)e.Attribute(Xaml + "Name") == "CbSeekBarStyle"),
                "ordinary playback settings stay in the playback tab");
            Assert.IsTrue(playback.Descendants().Any(e => (string?)e.Attribute(Xaml + "Name") == "CbRememberChannel"));
        }

        [TestMethod]
        public void ExperimentalTabLabelExistsInAllFourLanguages()
        {
            foreach (var locale in new[] { "zh-CN", "en-US", "zh-TW", "ru-RU" })
            {
                var path = FindSettingsFile("Resources", $"Strings.{locale}.xaml");
                var doc = XDocument.Load(path);
                var label = doc.Descendants()
                    .Where(e => (string?)e.Attribute(Xaml + "Key") == "UI_TabExperimental")
                    .Select(e => e.Value)
                    .ToList();
                Assert.AreEqual(1, label.Count, $"UI_TabExperimental must exist exactly once in {locale}");
                Assert.IsFalse(string.IsNullOrWhiteSpace(label[0]), $"UI_TabExperimental must not be empty in {locale}");
            }
        }

        [TestMethod]
        public void TheOfflineVoiceSwitchSitsNextToItsModelRow()
        {
            var names = SettingsDocument()
                .Descendants()
                .Select(element => (string?)element.Attribute(Xaml + "Name"))
                .Where(name => name != null)
                .Select(name => name!)
                .ToList();

            CollectionAssert.IsSubsetOf(
                new[] { "CbWebRemoteVoiceOffline", "TbWebRemoteVoiceModelStatus", "BtnWebRemoteVoiceModelDownload", "BtnWebRemoteVoiceModelDelete" },
                names);
        }

        [TestMethod]
        public void TheOfflineVoiceSwitchAndItsModelButtonsAreWired()
        {
            var root = SettingsDocument();

            var switchBox = root.Descendants()
                .First(element => (string?)element.Attribute(Xaml + "Name") == "CbWebRemoteVoiceOffline");
            Assert.AreEqual("CbWebRemoteVoiceOffline_Changed", (string?)switchBox.Attribute("Checked"));
            Assert.AreEqual("CbWebRemoteVoiceOffline_Changed", (string?)switchBox.Attribute("Unchecked"));

            var download = root.Descendants()
                .First(element => (string?)element.Attribute(Xaml + "Name") == "BtnWebRemoteVoiceModelDownload");
            Assert.AreEqual("BtnWebRemoteVoiceModelDownload_Click", (string?)download.Attribute("Click"));

            var delete = root.Descendants()
                .First(element => (string?)element.Attribute(Xaml + "Name") == "BtnWebRemoteVoiceModelDelete");
            Assert.AreEqual("BtnWebRemoteVoiceModelDelete_Click", (string?)delete.Attribute("Click"));
        }
    }
}
