using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Regression coverage for the top overlay (minimal/fullscreen title bar) menu:
    /// its Play submenu must expose the same multi-screen entries as the main window menu.
    /// </summary>
    [TestClass]
    public class TopOverlayMenuTests
    {
        static IEnumerable<MenuItem> Flatten(ItemCollection items)
        {
            foreach (var item in items)
            {
                if (item is MenuItem mi)
                {
                    yield return mi;
                    foreach (var child in Flatten(mi.Items))
                        yield return child;
                }
            }
        }

        static ContextMenu BuildMenu(Action<int>? openMultiScreen)
        {
            var vm = new MainWindowTopOverlayMenuViewModel();
            return vm.BuildMenu(
                openFile: null,
                openUrl: null,
                addM3uFile: null,
                addM3uUrl: null,
                editM3u: null,
                loadM3u: null,
                openSettings: null,
                exitApp: null,
                toggleFcc: null,
                toggleUdp: null,
                toggleEpg: null,
                toggleDrawer: null,
                toggleMinimal: null,
                toggleDeinterlace: null,
                isEpgChecked: false,
                isDrawerChecked: false,
                isMinimalChecked: false,
                openMultiScreen: openMultiScreen);
        }

        [TestMethod]
        public void BuildMenu_WithMultiScreenCallback_AddsMultiScreenSubmenuUnderPlay()
        {
            var requested = new List<int>();
            ContextMenu? menu = null;

            WpfTestHost.Invoke(() =>
            {
                menu = BuildMenu(count => requested.Add(count));
                var items = new List<MenuItem>(Flatten(menu.Items));

                var play = items.Find(mi => string.Equals(mi.Header?.ToString(), "播放", StringComparison.Ordinal));
                Assert.IsNotNull(play, "Top overlay menu must contain the Play submenu.");

                var multi = items.Find(mi => string.Equals(mi.Header?.ToString(), "多屏播放", StringComparison.Ordinal));
                Assert.IsNotNull(multi, "Top overlay Play submenu must expose the multi-screen entry.");
                Assert.AreSame(play, GetParentItem(menu, multi!), "Multi-screen entry must live under the Play submenu.");
                Assert.AreEqual(3, multi!.Items.Count, "Multi-screen submenu must offer 4/6/9 screens.");

                foreach (MenuItem child in multi.Items)
                    child.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            });

            CollectionAssert.AreEqual(new[] { 4, 6, 9 }, requested,
                "Invoking the multi-screen entries must open 4, 6 and 9 screen layouts.");
        }

        [TestMethod]
        public void BuildMenu_WithoutMultiScreenCallback_OmitsMultiScreenEntry()
        {
            WpfTestHost.Invoke(() =>
            {
                var menu = BuildMenu(null);
                var items = new List<MenuItem>(Flatten(menu.Items));
                Assert.IsNull(items.Find(mi => string.Equals(mi.Header?.ToString(), "多屏播放", StringComparison.Ordinal)),
                    "Multi-screen entry must stay hidden when the host does not provide a handler.");
            });
        }

        static MenuItem? GetParentItem(ItemsControl root, MenuItem target)
        {
            foreach (var item in root.Items)
            {
                if (item is MenuItem mi)
                {
                    foreach (var child in mi.Items)
                    {
                        if (ReferenceEquals(child, target)) return mi;
                    }
                    var nested = GetParentItem(mi, target);
                    if (nested != null) return nested;
                }
            }
            return null;
        }
    }
}
