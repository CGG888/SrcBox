using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Locks in the VOD panel layout contract: one shared refresh button per host, rail arrows
    /// that own their own grid columns instead of floating over the scroll viewport, and the
    /// tighter drawer tab style that leaves room for the refresh button in every language.
    /// </summary>
    [TestClass]
    public class VodRefreshAndRailLayoutTests
    {
        static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

        [DataTestMethod]
        [DataRow("Controls/Vod/VodDockView.xaml", "BtnRefreshVodDock")]
        [DataRow("Controls/Vod/VodDrawerPanel.xaml", "BtnRefreshVodDrawer")]
        public void RefreshButton_IsSharedAcrossBothHosts(string file, string name)
        {
            var xaml = Load(file);
            var button = xaml.Descendants(Presentation + "Button")
                .Single(e => (string?)e.Attribute(X + "Name") == name);

            Assert.AreEqual("{StaticResource VodRefreshButton}", (string?)button.Attribute("Style"), "both hosts must use the shared refresh style");
            Assert.AreEqual("{Binding RefreshCommand}", (string?)button.Attribute("Command"), "both hosts must dispatch through the shared refresh command");
            Assert.AreEqual("{Binding RefreshTooltip}", (string?)button.Attribute("ToolTip"), "the tooltip must follow the active tab");
            Assert.AreEqual("{Binding RefreshTooltip}", (string?)button.Attribute("AutomationProperties.Name"), "the accessible name must follow the active tab");
        }

        [DataTestMethod]
        [DataRow("Controls/Vod/VodDockView.xaml", "SiteFiltersScroll", "SiteFiltersScrollLeft", "SiteFiltersScrollRight")]
        [DataRow("Controls/Vod/VodDockView.xaml", "CategoryOptionsScroll", "CategoryOptionsScrollLeft", "CategoryOptionsScrollRight")]
        [DataRow("Controls/Vod/VodDockView.xaml", "SecondaryOptionsScroll", "SecondaryOptionsScrollLeft", "SecondaryOptionsScrollRight")]
        [DataRow("Controls/Vod/VodDockView.xaml", "CardsScroll", "CardsScrollLeft", "CardsScrollRight")]
        [DataRow("Controls/Vod/VodDockView.xaml", "HistoryScroll", "HistoryScrollLeft", "HistoryScrollRight")]
        [DataRow("Controls/Vod/VodDockView.xaml", "FavoritesScroll", "FavoritesScrollLeft", "FavoritesScrollRight")]
        [DataRow("Controls/Vod/VodDrawerPanel.xaml", "DrawerSiteScroll", "DrawerSiteScrollLeft", "DrawerSiteScrollRight")]
        [DataRow("Controls/Vod/VodDrawerPanel.xaml", "DrawerCategoryScroll", "DrawerCategoryScrollLeft", "DrawerCategoryScrollRight")]
        [DataRow("Controls/Vod/VodDrawerPanel.xaml", "DrawerSecondaryScroll", "DrawerSecondaryScrollLeft", "DrawerSecondaryScrollRight")]
        public void RailArrows_SitInTheirOwnColumnsBesideTheScrollViewer(string file, string viewportName, string leftName, string rightName)
        {
            var xaml = Load(file);
            var viewport = xaml.Descendants(Presentation + "ScrollViewer")
                .Single(e => (string?)e.Attribute(X + "Name") == viewportName);
            var left = xaml.Descendants(Presentation + "Button")
                .Single(e => (string?)e.Attribute(X + "Name") == leftName);
            var right = xaml.Descendants(Presentation + "Button")
                .Single(e => (string?)e.Attribute(X + "Name") == rightName);

            var row = viewport.Parent;
            Assert.IsNotNull(row);
            Assert.AreEqual("Grid", row!.Name.LocalName);
            Assert.AreSame(row, left.Parent, "rail arrows must be siblings of the scroll viewport");
            Assert.AreSame(row, right.Parent, "rail arrows must be siblings of the scroll viewport");
            Assert.AreEqual("1", (string?)viewport.Attribute("Grid.Column"), "the viewport owns the middle column");
            Assert.AreEqual("0", (string?)left.Attribute("Grid.Column"), "the left arrow owns its own rail column");
            Assert.AreEqual("2", (string?)right.Attribute("Grid.Column"), "the right arrow owns its own rail column");

            var columns = row.Elements(Presentation + "Grid.ColumnDefinitions")
                .Elements(Presentation + "ColumnDefinition")
                .Select(e => (string?)e.Attribute("Width"))
                .ToArray();
            Assert.AreEqual(3, columns.Length, "each rail row needs three columns: left rail, viewport, right rail");
            Assert.AreEqual("Auto", columns[0]);
            Assert.AreEqual("*", columns[1]);
            Assert.AreEqual("Auto", columns[2]);

            Assert.IsNull(left.Attribute("HorizontalAlignment"), "rail arrows must not float over the viewport");
            Assert.IsNull(right.Attribute("HorizontalAlignment"), "rail arrows must not float over the viewport");
            var leftMargin = (string?)left.Attribute("Margin");
            var rightMargin = (string?)right.Attribute("Margin");
            Assert.IsTrue(leftMargin == null || leftMargin == "0,0,0,4", "rail arrows must not carry a horizontal overlay margin");
            Assert.IsTrue(rightMargin == null || rightMargin == "0,0,0,4", "rail arrows must not carry a horizontal overlay margin");
            Assert.AreEqual("{DynamicResource Vod_Dock_ScrollLeft}", (string?)left.Attribute("ToolTip"));
            Assert.AreEqual("{DynamicResource Vod_Dock_ScrollRight}", (string?)right.Attribute("ToolTip"));
            Assert.AreEqual("{DynamicResource Vod_Dock_ScrollLeft}", (string?)left.Attribute("AutomationProperties.Name"));
            Assert.AreEqual("{DynamicResource Vod_Dock_ScrollRight}", (string?)right.Attribute("AutomationProperties.Name"));
        }

        [TestMethod]
        public void DrawerTabs_UseTheTighterStyleThatLeavesRoomForRefresh()
        {
            var drawer = Load("Controls/Vod/VodDrawerPanel.xaml");
            var tabs = drawer.Descendants(Presentation + "Button")
                .Where(b => new[] { "IsSearchView", "IsHistoryView", "IsCategoryView", "IsFavoritesView" }
                    .Any(flag => ((string?)b.Attribute("Tag"))?.Contains(flag, StringComparison.Ordinal) == true))
                .ToList();
            Assert.AreEqual(4, tabs.Count, "the drawer must keep all four VOD tabs");
            Assert.IsTrue(tabs.All(b => (string?)b.Attribute("Style") == "{StaticResource VodDrawerTabButton}"),
                "every drawer tab must use the tighter drawer tab style");

            var styles = Load("Controls/Vod/VodSharedStyles.xaml");
            var style = styles.Root!.Elements(Presentation + "Style")
                .Single(e => (string?)e.Attribute(X + "Key") == "VodDrawerTabButton");
            Assert.AreEqual("{StaticResource VodTabButton}", (string?)style.Attribute("BasedOn"));
            Assert.AreEqual("10,6", style.Elements(Presentation + "Setter")
                .Single(e => (string?)e.Attribute("Property") == "Padding")
                .Attribute("Value")?.Value);
        }

        [DataTestMethod]
        [DataRow("Resources/Strings.zh-CN.xaml")]
        [DataRow("Resources/Strings.zh-TW.xaml")]
        [DataRow("Resources/Strings.en-US.xaml")]
        [DataRow("Resources/Strings.ru-RU.xaml")]
        public void RefreshAndRailStrings_ArePresentInEveryLanguage(string file)
        {
            var xaml = Load(file);
            foreach (var key in new[]
            {
                "Vod_Dock_RefreshSearch", "Vod_Dock_RefreshHistory", "Vod_Dock_RefreshCategory", "Vod_Dock_RefreshFavorites",
                "Vod_Dock_ScrollLeft", "Vod_Dock_ScrollRight"
            })
            {
                var value = xaml.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "String" && (string?)e.Attribute(X + "Key") == key)
                    ?.Value;
                Assert.IsFalse(string.IsNullOrWhiteSpace(value), $"{file}: missing {key}");
            }
        }

        private static XDocument Load(string relative)
            => XDocument.Load(Path.Combine(RepoRoot(), relative));

        private static string RepoRoot()
        {
            var directory = new DirectoryInfo(Path.GetDirectoryName(typeof(VodRefreshAndRailLayoutTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && directory != null; i++, directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "LibmpvIptvClient.csproj"))) return directory.FullName;
            }
            throw new DirectoryNotFoundException("repository root not found");
        }
    }
}
