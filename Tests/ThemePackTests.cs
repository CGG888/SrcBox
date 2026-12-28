using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Xml.Linq;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ThemePackTests
    {
        static Dictionary<string, string> ReadBrushKeys(string relativePath)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Resources", relativePath);
            Assert.IsTrue(File.Exists(path), $"palette not found: {path}");
            return XDocument.Load(path).Root!.Elements()
                .Where(e => e.Name.LocalName == "SolidColorBrush" || e.Name.LocalName == "LinearGradientBrush")
                .ToDictionary(
                    e => e.Attributes().First(a => a.Name.LocalName == "Key").Value,
                    e => e.Name.LocalName);
        }

        [TestMethod]
        public void AllThemePacks_DefineExactlyTheSameResourceKeys()
        {
            var darkKeys = ReadBrushKeys("Colors.Dark.xaml").Keys.OrderBy(k => k).ToList();
            var lightKeys = ReadBrushKeys("Colors.Light.xaml").Keys.OrderBy(k => k).ToList();
            CollectionAssert.AreEqual(darkKeys, lightKeys, "Classic dark/light keys must match");

            foreach (var file in new[]
                     {
                         "Themes/Screenbox.Dark.xaml", "Themes/Screenbox.Light.xaml",
                         "Themes/Cinema.Dark.xaml", "Themes/Cinema.Light.xaml"
                     })
            {
                var keys = ReadBrushKeys(file).Keys.OrderBy(k => k).ToList();
                CollectionAssert.AreEqual(darkKeys, keys, $"{file} must provide the complete Classic key contract");
            }
        }

        [TestMethod]
        public void NewThemePacks_KeepPlaybackStatusSemantics()
        {
            foreach (var file in new[]
                     {
                         "Themes/Screenbox.Dark.xaml", "Themes/Screenbox.Light.xaml",
                         "Themes/Cinema.Dark.xaml", "Themes/Cinema.Light.xaml"
                     })
            {
                var path = Path.Combine(AppContext.BaseDirectory, "Resources", file);
                var colors = XDocument.Load(path).Root!.Elements()
                    .Where(e => e.Name.LocalName == "SolidColorBrush")
                    .ToDictionary(
                        e => e.Attributes().First(a => a.Name.LocalName == "Key").Value,
                        e => e.Attributes().First(a => a.Name.LocalName == "Color").Value);
                Assert.AreEqual(colors["StatusLiveBrush"], colors["StatusLiveFillBrush"], $"{file}: live tint/fill");
                Assert.AreEqual(colors["StatusReplayBrush"], colors["StatusReplayFillBrush"], $"{file}: replay tint/fill");
                Assert.AreEqual(colors["StatusTimeshiftBrush"], colors["StatusTimeshiftFillBrush"], $"{file}: timeshift tint/fill");
                Assert.AreEqual(colors["StatusVodBrush"], colors["StatusBookBrush"], $"{file}: booking and VOD share a colour");
            }
        }

        [TestMethod]
        public void DefaultTheme_ReusesExistingDictionariesWithoutDuplicatingClassic()
        {
            Assert.AreEqual("Classic", new PlaybackSettings().ThemePack);
            Assert.AreEqual("Resources/Colors.Dark.xaml", ThemePackCatalog.GetDictionaryPath(ThemePackCatalog.Classic, false));
            Assert.AreEqual("Resources/Colors.Light.xaml", ThemePackCatalog.GetDictionaryPath(ThemePackCatalog.Classic, true));
            Assert.IsFalse(File.Exists(Path.Combine(AppContext.BaseDirectory, "Resources", "Themes", "Classic.Dark.xaml")),
                "the default theme must not be duplicated as a new Classic dictionary");
            Assert.IsFalse(File.Exists(Path.Combine(AppContext.BaseDirectory, "Styles", "Packs", "Classic.xaml")),
                "the default theme must not add a Classic style pack");
        }

        [TestMethod]
        public void ThemePackCatalog_NormalizesAndMapsDictionaryPaths()
        {
            Assert.AreEqual("Classic", ThemePackCatalog.Normalize(null));
            Assert.AreEqual("Classic", ThemePackCatalog.Normalize("unknown"));
            Assert.AreEqual("Screenbox", ThemePackCatalog.Normalize("screenbox"));
            Assert.AreEqual("Cinema", ThemePackCatalog.Normalize("Cinema"));

            Assert.AreEqual("Resources/Colors.Dark.xaml", ThemePackCatalog.GetDictionaryPath("Classic", false));
            Assert.AreEqual("Resources/Colors.Light.xaml", ThemePackCatalog.GetDictionaryPath("Classic", true));
            Assert.AreEqual("Resources/Themes/Screenbox.Dark.xaml", ThemePackCatalog.GetDictionaryPath("Screenbox", false));
            Assert.AreEqual("Resources/Themes/Screenbox.Light.xaml", ThemePackCatalog.GetDictionaryPath("Screenbox", true));
            Assert.AreEqual("Resources/Themes/Cinema.Dark.xaml", ThemePackCatalog.GetDictionaryPath("Cinema", false));
            Assert.AreEqual("Resources/Themes/Cinema.Light.xaml", ThemePackCatalog.GetDictionaryPath("Cinema", true));
        }

        [TestMethod]
        public void AppearanceViewModel_MapsThemePackIndexes()
        {
            var vm = new SettingsAppearanceViewModel();
            Assert.AreEqual(0, vm.ResolveThemePackIndex("Classic"));
            Assert.AreEqual(1, vm.ResolveThemePackIndex("Screenbox"));
            Assert.AreEqual(2, vm.ResolveThemePackIndex("Cinema"));
            Assert.AreEqual(0, vm.ResolveThemePackIndex("bad"));
            Assert.AreEqual("Classic", vm.ResolveThemePackByIndex(0));
            Assert.AreEqual("Screenbox", vm.ResolveThemePackByIndex(1));
            Assert.AreEqual("Cinema", vm.ResolveThemePackByIndex(2));
            Assert.AreEqual("Classic", vm.ResolveThemePackByIndex(99));
        }

        [TestMethod]
        public void ThemePackStyleOverrides_AreEmbeddedAndLoadable()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                foreach (var path in new[] { "Styles/Packs/Screenbox.xaml", "Styles/Packs/Cinema.xaml" })
                {
                    var dictionary = new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/SrcBox;component/{path}", UriKind.Absolute)
                    };
                    foreach (var key in new[] { "ChipButton", "AccentButtonStyle", "UiCard", "UiTextBox", "ThickSlider", "UnifiedThickSlider" })
                        Assert.IsTrue(dictionary.Contains(key), $"{path} must override {key}");
                }
            });
        }

        [TestMethod]
        public void LayoutMode_DefaultsToClassicAndMapsIndexes()
        {
            Assert.AreEqual("Classic", new PlaybackSettings().LayoutMode);
            Assert.AreEqual("Classic", LayoutModeCatalog.Normalize(null));
            Assert.AreEqual("Classic", LayoutModeCatalog.Normalize("unknown"));
            Assert.AreEqual("Screenbox", LayoutModeCatalog.Normalize("screenbox"));
            Assert.AreEqual("Cinema", LayoutModeCatalog.Normalize("cinema"));
            Assert.IsFalse(LayoutModeCatalog.IsBcLayout("Classic"));
            Assert.IsTrue(LayoutModeCatalog.IsBcLayout("Screenbox"));

            Assert.IsNull(LayoutModeCatalog.GetChromeSpec("Classic"), "Classic must not write local chrome values");
            var screenbox = LayoutModeCatalog.GetChromeSpec("Screenbox");
            Assert.IsNotNull(screenbox);
            Assert.AreEqual(48, screenbox!.Value.TitleBarHeight);
            Assert.AreEqual(10, screenbox.Value.BottomBarCornerRadius);
            var cinema = LayoutModeCatalog.GetChromeSpec("Cinema");
            Assert.IsNotNull(cinema);
            Assert.AreEqual(44, cinema!.Value.TitleBarHeight);
            Assert.AreEqual(18, cinema.Value.TitleBarCornerRadius);
            Assert.AreEqual(18, cinema.Value.BottomBarCornerRadius);
            Assert.IsTrue(cinema.Value.BottomBarOverlaysVideo, "Cinema floats the dock over the video stage");
            Assert.IsFalse(screenbox!.Value.BottomBarOverlaysVideo, "Screenbox keeps the docked bottom bar");

            Assert.IsNull(LayoutPanelRules.For("Classic"), "Classic panels must keep zero margins/radius");
            var sbPanels = LayoutPanelRules.For("Screenbox")!.Value;
            Assert.AreEqual(12, sbPanels.EpgMargin.Left);
            Assert.AreEqual(16, sbPanels.EpgCornerRadius);
            Assert.AreEqual(12, sbPanels.VodDockMargin.Left);
            var cnPanels = LayoutPanelRules.For("Cinema")!.Value;
            Assert.AreEqual(18, cnPanels.EpgMargin.Left);
            Assert.AreEqual(24, cnPanels.DrawerCornerRadius);

            Assert.IsNull(LayoutResponsiveRules.For("Classic", 800), "Classic never applies responsive chrome overrides");
            var sbNarrow = LayoutResponsiveRules.For("Screenbox", 900)!.Value;
            var sbWide = LayoutResponsiveRules.For("Screenbox", 1400)!.Value;
            Assert.AreEqual(48, sbNarrow.NavRailWidth, "collapsed Screenbox rail matches the demo's 48px strip");
            Assert.AreEqual(48, sbWide.NavRailWidth);
            Assert.AreEqual(220, sbNarrow.NavRailExpandedWidth, "narrow windows use the demo's <=1100px expanded rail");
            Assert.AreEqual(288, sbWide.NavRailExpandedWidth, "wide windows use the demo's 288px open navigation");
            var cnNarrow = LayoutResponsiveRules.For("Cinema", 900)!.Value;
            var cnWide = LayoutResponsiveRules.For("Cinema", 1400)!.Value;
            Assert.AreEqual(8, cnNarrow.TitleBarMargin.Left);
            Assert.AreEqual(18, cnWide.TitleBarMargin.Left);
            Assert.AreEqual(8, cnNarrow.BottomBarMargin.Left);
            Assert.AreEqual(18, cnWide.BottomBarMargin.Left);

            var vm = new SettingsAppearanceViewModel();
            Assert.AreEqual(0, vm.ResolveLayoutIndex("Classic"));
            Assert.AreEqual(1, vm.ResolveLayoutIndex("Screenbox"));
            Assert.AreEqual(2, vm.ResolveLayoutIndex("Cinema"));
            Assert.AreEqual(0, vm.ResolveLayoutIndex("bad"));
            Assert.AreEqual("Classic", vm.ResolveLayoutByIndex(0));
            Assert.AreEqual("Screenbox", vm.ResolveLayoutByIndex(1));
            Assert.AreEqual("Cinema", vm.ResolveLayoutByIndex(2));
            Assert.AreEqual("Classic", vm.ResolveLayoutByIndex(99));
        }

        [TestMethod]
        public void AppearanceProfile_PairsThemePackAndLayoutForBc()
        {
            Assert.AreEqual("Classic", AppearanceProfile.Resolve(null, null));
            Assert.AreEqual("Classic", AppearanceProfile.Resolve("Classic", "Classic"));
            Assert.AreEqual("Screenbox", AppearanceProfile.Resolve("Screenbox", "Screenbox"));
            Assert.AreEqual("Cinema", AppearanceProfile.Resolve("Cinema", "Cinema"));
            // Legacy half-set values are folded into the matching combined appearance.
            Assert.AreEqual("Screenbox", AppearanceProfile.Resolve("Screenbox", "Classic"));
            Assert.AreEqual("Cinema", AppearanceProfile.Resolve("Classic", "Cinema"));
            // Layout wins when both are non-Classic and conflict.
            Assert.AreEqual("Screenbox", AppearanceProfile.Resolve("Cinema", "Screenbox"));
            Assert.IsTrue(AppearanceProfile.IsBc("Screenbox", "Classic"));
            Assert.IsFalse(AppearanceProfile.IsBc("Classic", "Classic"));
        }

        [TestMethod]
        public void SettingsWindow_CouplesThemePackAndLayoutSelection()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                var xamlPath = Path.Combine(dir.FullName, "Windows", "Settings", "SettingsWindow.xaml");
                if (!File.Exists(xamlPath)) continue;
                var xaml = File.ReadAllText(xamlPath);
                StringAssert.Contains(xaml, "SelectionChanged=\"CbThemePack_SelectionChanged\"");
                StringAssert.Contains(xaml, "SelectionChanged=\"CbLayoutMode_SelectionChanged\"");
                var code = File.ReadAllText(Path.Combine(dir.FullName, "Windows", "Settings", "SettingsWindow.xaml.cs"));
                StringAssert.Contains(code, "SyncAppearanceSelection(CbThemePack, CbLayoutMode)");
                StringAssert.Contains(code, "SyncAppearanceSelection(CbLayoutMode, CbThemePack)");
                StringAssert.Contains(code, "AppearanceProfile.Resolve(current.ThemePack, current.LayoutMode)");
                var app = File.ReadAllText(Path.Combine(dir.FullName, "App.xaml.cs"));
                StringAssert.Contains(app, "AppearanceProfile.Resolve(", "ApplyTheme must resolve the combined B/C appearance");
                return;
            }
            Assert.Fail("SettingsWindow.xaml not found");
        }

        [TestMethod]
        public void BcModuleSkin_DefinesDemoModuleStylesAndAppliesThemOnlyToBc()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                var xamlPath = Path.Combine(dir.FullName, "MainWindow.xaml");
                if (!File.Exists(xamlPath)) continue;
                var xaml = File.ReadAllText(xamlPath);
                foreach (var key in new[]
                         {
                             "BcTabItemScreenbox", "BcTabItemCinema",
                             "BcChipButtonScreenbox", "BcChipButtonCinema",
                             "BcInputScreenbox", "BcInputCinema"
                         })
                    StringAssert.Contains(xaml, $"x:Key=\"{key}\"", $"missing B/C module style {key}");
                foreach (var name in new[] { "TxtDrawerTitle", "TxtEpgTitle", "EpgDateChip", "DrawerHeaderPanel", "EpgHeaderPanel" })
                    StringAssert.Contains(xaml, $"x:Name=\"{name}\"", $"module header must be addressable: {name}");
                var layout = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Layout.partial.cs"));
                StringAssert.Contains(layout, "void ApplyModuleSkin(string mode)");
                StringAssert.Contains(layout, "ApplyModuleSkin(mode);");
                StringAssert.Contains(layout, "BcTabItemScreenbox");
                StringAssert.Contains(layout, "BcInputCinema");
                StringAssert.Contains(layout, "if (!isScreenbox && !isCinema) return;",
                    "module skin must be a no-op for the default Classic layout");
                return;
            }
            Assert.Fail("MainWindow.xaml not found");
        }

        [TestMethod]
        public void BcModules_ChannelWallTimelineAndSettingsChrome_AreBcScoped()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                var xamlPath = Path.Combine(dir.FullName, "MainWindow.xaml");
                if (!File.Exists(xamlPath)) continue;
                var xaml = File.ReadAllText(xamlPath);
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxShell\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPageHome\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPageChannels\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPageGuide\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPageFavorites\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPageHistory\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPageRecordings\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPageSettings\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPageAbout\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxGlobalSearch\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxPlayerTopBar\"");
                StringAssert.Contains(xaml, "x:Name=\"NavBtnAbout\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxChannelWall\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxChannelWallList\"");
                StringAssert.Contains(xaml, "ItemsSource=\"{Binding FilteredChannels}\"", "card wall must share the filtered channel source");
                StringAssert.Contains(xaml, "x:Key=\"ScreenboxChannelCard\"");
                StringAssert.Contains(xaml, "x:Name=\"CinemaEpgTimelineHost\"");
                StringAssert.Contains(xaml, "x:Name=\"CinemaEpgGrid\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxEpgPage\"");
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxEpgList\"");
                StringAssert.Contains(xaml, "helpers:ImageExtensions.RemoteUrl=\"{Binding Logo}\"",
                    "B channel wall cards must load channel logos");
                StringAssert.Contains(xaml, "PreviewMouseLeftButtonDown=\"ScreenboxEpgList_PreviewMouseLeftButtonDown\"");
                var layout = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Layout.partial.cs"));
                StringAssert.Contains(layout, "BuildCinemaEpgTimeline");
                StringAssert.Contains(layout, "ScreenboxGroupChip_Click");
                StringAssert.Contains(layout, "ShowScreenboxShellPage");
                StringAssert.Contains(layout, "RefreshScreenboxHomePage");
                StringAssert.Contains(layout, "ShowScreenboxChannelWall");
                StringAssert.Contains(layout, "ToggleCinemaEpgTimeline");
                StringAssert.Contains(layout, "ShowScreenboxEpgPage");
                StringAssert.Contains(layout, "ToggleScreenboxVodPage");
                StringAssert.Contains(layout, "ApplyScreenboxVodPageLayout");
                var lifecycle = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.LifecycleAndEpg.partial.cs"));
                StringAssert.Contains(lifecycle, "ChannelListSelection.Sync(ScreenboxChannelWallList, channel)",
                    "wall selection must stay in sync with the existing list");

                var settingsXaml = File.ReadAllText(Path.Combine(dir.FullName, "Windows", "Settings", "SettingsWindow.xaml"));
                StringAssert.Contains(settingsXaml, "x:Key=\"SettingsTabScreenbox\"");
                StringAssert.Contains(settingsXaml, "x:Key=\"SettingsTabCinema\"");
                StringAssert.Contains(settingsXaml, "x:Name=\"RootBorder\"");
                var settingsCode = File.ReadAllText(Path.Combine(dir.FullName, "Windows", "Settings", "SettingsWindow.xaml.cs"));
                StringAssert.Contains(settingsCode, "ApplyAppearanceChrome(current)");
                StringAssert.Contains(settingsCode, "SettingsTabCinema");
                var manager = File.ReadAllText(Path.Combine(dir.FullName, "Architecture", "Presentation", "View", "MainWindowSettingsManager.cs"));
                StringAssert.Contains(manager, "if (!layoutChanged)", "layout changes must not live-swap only the palette");
                return;
            }
            Assert.Fail("MainWindow.xaml not found");
        }

        [TestMethod]
        public void ScreenboxNavRail_IsPresentButCollapsedByDefault()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "MainWindow.xaml");
                if (!File.Exists(candidate)) continue;
                var xaml = File.ReadAllText(candidate);
                StringAssert.Contains(xaml, "x:Name=\"ScreenboxNavRail\"");
                var at = xaml.IndexOf("x:Name=\"ScreenboxNavRail\"", StringComparison.Ordinal);
                var end = xaml.IndexOf('>', at);
                StringAssert.Contains(xaml.Substring(at, end - at), "Visibility=\"Collapsed\"",
                    "the BC navigation rail must stay hidden for the default Classic layout");
                Assert.IsTrue(xaml.Contains("x:Name=\"EpgPanelShell\""), "EPG page shell must exist");
                StringAssert.Contains(xaml, "Visibility=\"{Binding Visibility, ElementName=EpgPanel}\"",
                    "EPG shell must mirror the existing panel visibility without changing its logic");
                var pillAt = xaml.IndexOf("x:Name=\"CinemaRibbonPills\"", StringComparison.Ordinal);
                Assert.IsTrue(pillAt >= 0, "Cinema ribbon pills must exist");
                var pillEnd = xaml.IndexOf('>', pillAt);
                StringAssert.Contains(xaml.Substring(pillAt, pillEnd - pillAt), "Visibility=\"Collapsed\"",
                    "the Cinema pills must stay hidden for the default Classic layout");

                // Demo interaction parity hooks (B: collapsible nav rail; C: auto-collapsing dock).
                StringAssert.Contains(xaml, "x:Name=\"BtnScreenboxNavToggle\"", "Screenbox rail needs the demo's collapse toggle");
                StringAssert.Contains(xaml, "Click=\"ScreenboxNavToggle_Click\"", "toggle must be wired to the rail handler");
                StringAssert.Contains(xaml, "x:Name=\"NavLblBrowse\"", "rail labels must be addressable for collapse");
                StringAssert.Contains(xaml, "x:Key=\"ScreenboxNavItem\"", "rail items need the icon+label template");
                StringAssert.Contains(xaml, "x:Key=\"CinemaPill\"", "Cinema pills must be content-sized, not 24px wide");
                StringAssert.Contains(xaml, "x:Name=\"Indicator\"", "Screenbox active item needs the demo's accent indicator bar");
                var toggleAt = xaml.IndexOf("x:Name=\"BtnScreenboxNavToggle\"", StringComparison.Ordinal);
                var toggleEnd = xaml.IndexOf('>', toggleAt);
                StringAssert.Contains(xaml.Substring(toggleAt, toggleEnd - toggleAt), "Visibility=\"Collapsed\"",
                    "the hamburger must stay hidden for the default Classic layout");
                StringAssert.Contains(xaml, "x:Name=\"VideoStageHost\"", "rail width must offset the video stage");
                StringAssert.Contains(xaml, "x:Name=\"PillBtnEpg\"", "Cinema pill must expose its active state");
                StringAssert.Contains(xaml, "Binding=\"{Binding IsChecked, ElementName=CbEpg}\"",
                    "Cinema pill active state mirrors the existing panel toggle without new state");
                StringAssert.Contains(xaml, "x:Name=\"BottomButtonRow\"", "Cinema collapsed dock hides the existing button row");
                var layout = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Layout.partial.cs"));
                StringAssert.Contains(layout, "CollapseCinemaDock", "Cinema dock auto-collapse logic must exist");
                StringAssert.Contains(layout, "SetScreenboxNavActive", "Screenbox nav active highlight must exist");
                StringAssert.Contains(layout, "ApplyScreenboxNavOffset", "Screenbox rail must reserve stage width");
                return;
            }
            Assert.Fail("MainWindow.xaml not found");
        }

        [TestMethod]
        public void ThemePackDictionaries_AreEmbeddedAndLoadable()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                foreach (var path in new[]
                         {
                             "Resources/Themes/Screenbox.Dark.xaml", "Resources/Themes/Screenbox.Light.xaml",
                             "Resources/Themes/Cinema.Dark.xaml", "Resources/Themes/Cinema.Light.xaml"
                         })
                {
                    var dictionary = new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/SrcBox;component/{path}", UriKind.Absolute)
                    };
                    Assert.IsTrue(dictionary.Contains("AppBackgroundBrush"), $"{path} must load as a WPF resource dictionary");
                    Assert.IsTrue(dictionary.Contains("AccentBrush"), $"{path} must contain AccentBrush");
                }
            });
        }
    }
}
