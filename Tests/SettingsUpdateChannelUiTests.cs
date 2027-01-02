using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Architecture.Application.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Settings page contract for the update rework: the update channel dropdown loads the saved
    /// value with both tracks, and the Project &amp; Support card exposes the official website, GitHub,
    /// Issues and sponsor links.
    /// </summary>
    [TestClass]
    public class SettingsUpdateChannelUiTests
    {
        private static void EnsureSettingsResources()
        {
            WpfTestHost.EnsureAppResources();
            var app = Application.Current!;
            var dicts = app.Resources.MergedDictionaries;
            bool Has(string needle) => dicts.Any(d => (d.Source?.OriginalString ?? "").Contains(needle));
            if (!dicts.Any(d => d.GetType().Name.Contains("XamlControlsResources")))
                dicts.Add(new ModernWpf.Controls.XamlControlsResources());
            if (!Has("MenuStyles.xaml"))
                dicts.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SrcBox;component/Styles/MenuStyles.xaml") });
            if (!Has("RecordingUiStyles.xaml"))
                dicts.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SrcBox;component/Styles/RecordingUiStyles.xaml") });
            if (!Has("Resources/Colors."))
                dicts.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SrcBox;component/Resources/Colors.Light.xaml") });
            if (!Has("Resources/Strings."))
                dicts.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SrcBox;component/Resources/Strings.zh-CN.xaml") });
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(SettingsUpdateChannelUiTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "LibmpvIptvClient.csproj"))) return dir.FullName;
            }
            return null;
        }

        [TestMethod]
        public void UpdateChannelCombo_HasStableAndPreviewItems()
        {
            WpfTestHost.Invoke(() =>
            {
                EnsureSettingsResources();
                // Default settings keep the initial selection at index 0: changing a ComboBox selection
                // on a window that was never shown upsets WPF's text-search binding in the headless host.
                var window = new SettingsWindow(new PlaybackSettings(), new[] { "Group A" });
                var combo = window.FindName("CbUpdateChannel") as ComboBox;
                Assert.IsNotNull(combo, "update channel dropdown must exist in the app card");
                Assert.AreEqual(2, combo!.Items.Count);
                Assert.AreEqual(UpdateChannelOptions.StableTag, ((ComboBoxItem)combo.SelectedItem).Tag);
                Assert.AreEqual(UpdateChannelOptions.StableTag, ((ComboBoxItem)combo.Items[0]).Tag);
                Assert.AreEqual(UpdateChannelOptions.PreviewTag, ((ComboBoxItem)combo.Items[1]).Tag);
                Assert.IsNotNull(window.FindName("BtnCheckUpdateInline"));
            });
        }

        [TestMethod]
        public void SettingsXaml_ProjectSupportCard_ExposesWebsiteGithubIssuesAndSponsor()
        {
            var root = FindRepoRoot();
            if (root == null) return;
            var xaml = File.ReadAllText(Path.Combine(root, "Windows", "Settings", "SettingsWindow.xaml"));

            StringAssert.Contains(xaml, "https://srcbox.top");
            StringAssert.Contains(xaml, "https://github.com/CGG888/SrcBox");
            StringAssert.Contains(xaml, "https://github.com/CGG888/SrcBox/issues");
            StringAssert.Contains(xaml, "https://mtoo.vip/sponsor");
            StringAssert.Contains(xaml, "UI_OfficialSite");
            StringAssert.Contains(xaml, "UI_Sponsor");
            StringAssert.Contains(xaml, "UI_GitHubHome");
            StringAssert.Contains(xaml, "UI_Feedback");
            StringAssert.Contains(xaml, "CbUpdateChannel");
        }

        [TestMethod]
        public void LanguageFiles_ProjectSupportLabels_UseRequestedWording()
        {
            var root = FindRepoRoot();
            if (root == null) return;
            var zh = File.ReadAllText(Path.Combine(root, "Resources", "Strings.zh-CN.xaml"));
            StringAssert.Contains(zh, "<sys:String x:Key=\"UI_GitHubHome\">GitHub</sys:String>");
            StringAssert.Contains(zh, "<sys:String x:Key=\"UI_Feedback\">Issues</sys:String>");
            StringAssert.Contains(zh, "<sys:String x:Key=\"UI_OfficialSite\">官网</sys:String>");
            StringAssert.Contains(zh, "<sys:String x:Key=\"UI_Sponsor\">赞助</sys:String>");
            StringAssert.Contains(zh, "<sys:String x:Key=\"Update_ChannelStable\">稳定版</sys:String>");
            StringAssert.Contains(zh, "<sys:String x:Key=\"Update_ChannelPreview\">预览版</sys:String>");
        }
    }
}
