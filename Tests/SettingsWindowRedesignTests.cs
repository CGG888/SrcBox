using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Application.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Contract tests for the redesigned settings window: every tab and its named controls must still
    /// load, and the reusable window must refresh every field when settings change elsewhere.
    /// </summary>
    [TestClass]
    public class SettingsWindowRedesignTests
    {
        static void EnsureSettingsResources()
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

        [TestMethod]
        public void AllTabsAndCriticalControlsStillExistAfterRedesign()
        {
            WpfTestHost.Invoke(() =>
            {
                EnsureSettingsResources();
                var window = new SettingsWindow(new PlaybackSettings(), new[] { "Group A" });
                var tabs = (TabControl)window.FindName("NavTabs");
                Assert.AreEqual(11, tabs.Items.Count, "all settings tabs must remain");
                Assert.IsNotNull(window.FindName("TabVod"));
                Assert.IsNotNull(window.FindName("TabRealtimeSubtitle"));
                Assert.IsNotNull(window.FindName("TabNetwork"));
                Assert.IsNotNull(window.FindName("TabWebRemote"));
                Assert.IsNotNull(window.FindName("TabExperimental"));
                foreach (TabItem item in tabs.Items)
                {
                    Assert.IsNotNull(item.Tag, "every settings tab must carry an icon geometry");
                    Assert.IsInstanceOfType(item.Tag, typeof(Geometry), "tab icon tag must be a Geometry resource");
                }

                foreach (var name in new[]
                         {
                             "TbLiveReconnectWait", "TbCacheSecs", "CbOverlayDisplay", "OverlayHideDelayPanel",
                             "CbBrowseRotationAudio", "PanelBrowseRotationVolume", "PanelBrowseHoverVolume",
                             "CbTimeOverrideEnabled", "SpPlayseekRow", "CbPlayseekKey",
                             "CbChannelPreview", "TbChannelPreviewConcurrent", "EpgSettingsControl", "LogoSettingsControl",
                             "RecordingSettingsControl", "VodSettingsControl", "RealtimeTranslationControl",
                             "CbWebRemoteEnabled", "TbWebRemotePort", "CbWebRemoteVoiceOffline", "TbWebRemoteVoiceModelStatus",
                             "BtnWebRemoteVoiceModelDownload", "BtnWebRemoteVoiceModelDelete",
                             "TbWebRemoteVoicePackStatus", "GridWebRemoteAccess", "ImgWebRemoteQr",
                             "TxtOptimizationState", "BtnOptimizationsDisable", "CbOptAudioLimiter"
                         })
                {
                    Assert.IsNotNull(window.FindName(name), name + " must still exist in the settings window");
                }

                for (int i = 0; i < tabs.Items.Count; i++)
                {
                    tabs.SelectedIndex = i;
                    Assert.AreEqual(i, tabs.SelectedIndex);
                }
            });
        }

        [TestMethod]
        public void ExistingInteractionHandlersStillDriveControlVisibility()
        {
            WpfTestHost.Invoke(() =>
            {
                EnsureSettingsResources();
                var window = new SettingsWindow(new PlaybackSettings());

                var overlay = (ComboBox)window.FindName("CbOverlayDisplay");
                var delayPanel = (FrameworkElement)window.FindName("OverlayHideDelayPanel");
                overlay.SelectedIndex = 1; // AlwaysShow
                Assert.AreEqual(Visibility.Collapsed, delayPanel.Visibility, "hide-delay row hides when the overlay is always visible");
                overlay.SelectedIndex = 0; // Timed
                Assert.AreEqual(Visibility.Visible, delayPanel.Visibility, "hide-delay row returns for the timed overlay");

                var layout = (ComboBox)window.FindName("CbTimeLayout");
                var startKey = (FrameworkElement)window.FindName("CbStartKey");
                var playseekRow = (FrameworkElement)window.FindName("SpPlayseekRow");
                layout.SelectedIndex = 1; // playseek
                Assert.AreEqual(Visibility.Collapsed, startKey.Visibility);
                Assert.AreEqual(Visibility.Visible, playseekRow.Visibility);
                layout.SelectedIndex = 0; // start_end
                Assert.AreEqual(Visibility.Visible, startKey.Visibility);
                Assert.AreEqual(Visibility.Collapsed, playseekRow.Visibility);

                var rotationAudio = (CheckBox)window.FindName("CbBrowseRotationAudio");
                var rotationVolume = (UIElement)window.FindName("PanelBrowseRotationVolume");
                rotationAudio.IsChecked = false;
                Assert.IsFalse(rotationVolume.IsEnabled, "turning rotation audio off disables its volume row");
                rotationAudio.IsChecked = true;
                Assert.IsTrue(rotationVolume.IsEnabled);
            });
        }

        [TestMethod]
        public void ReloadFromSettings_RefreshesLiveReconnectWait()
        {
            WpfTestHost.Invoke(() =>
            {
                EnsureSettingsResources();
                var window = new SettingsWindow(new PlaybackSettings { LiveReconnectWaitSec = 30 });
                Assert.AreEqual("30", ((TextBox)window.FindName("TbLiveReconnectWait")).Text);

                window.ReloadFromSettings(new PlaybackSettings { LiveReconnectWaitSec = 75 });

                Assert.AreEqual("75", ((TextBox)window.FindName("TbLiveReconnectWait")).Text,
                    "reusing the settings window must refresh the reconnect wait field");
            });
        }
    }
}
