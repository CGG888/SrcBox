using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Controls;
using LibmpvIptvClient.Architecture.Presentation.View;
using LibmpvIptvClient.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// The channel card frame is painted by a ListBoxItem.IsSelected trigger. Single-click switch mode
    /// consumes the preview mouse-down before the ListBox can select the clicked row, so the selection must
    /// be mirrored from the playing channel; these tests pin that mirroring rule.
    /// </summary>
    [TestClass]
    public class ChannelListSelectionTests
    {
        [TestMethod]
        public void Sync_SelectsTheClickedChannelInTheList()
        {
            WpfTestHost.Invoke(() =>
            {
                var first = new Channel { Name = "CCTV-1" };
                var second = new Channel { Name = "CCTV-2" };
                var list = new ListBox { ItemsSource = new List<Channel> { first, second } };
                list.SelectedItem = first;

                ChannelListSelection.Sync(list, second);

                Assert.AreSame(second, list.SelectedItem);
            });
        }

        [TestMethod]
        public void Sync_ClearsStaleSelectionWhenTheChannelIsNotInTheList()
        {
            WpfTestHost.Invoke(() =>
            {
                var first = new Channel { Name = "CCTV-1" };
                var list = new ListBox { ItemsSource = new List<Channel> { first } };
                list.SelectedItem = first;

                ChannelListSelection.Sync(list, new Channel { Name = "CCTV-5" });

                Assert.IsNull(list.SelectedItem, "a filtered-out channel must not leave a stale frame behind");
            });
        }

        [TestMethod]
        public void Sync_ClearsSelectionWhenThereIsNoPlayingChannel()
        {
            WpfTestHost.Invoke(() =>
            {
                var first = new Channel { Name = "CCTV-1" };
                var list = new ListBox { ItemsSource = new List<Channel> { first } };
                list.SelectedItem = first;

                ChannelListSelection.Sync(list, null);

                Assert.IsNull(list.SelectedItem);
            });
        }

        [TestMethod]
        public void Sync_MatchesByReferenceNotByName()
        {
            WpfTestHost.Invoke(() =>
            {
                var listed = new Channel { Name = "CCTV-1" };
                var other = new Channel { Name = "CCTV-1" };
                var list = new ListBox { ItemsSource = new List<Channel> { listed } };
                list.SelectedItem = listed;

                ChannelListSelection.Sync(list, other);

                Assert.IsNull(list.SelectedItem, "a different instance with the same name must not take the frame");
            });
        }

        [TestMethod]
        public void Sync_IgnoresAMissingList()
        {
            ChannelListSelection.Sync(null, new Channel { Name = "CCTV-1" });
        }

        [TestMethod]
        public void Sync_IsIdempotentForTheAlreadySelectedChannel()
        {
            WpfTestHost.Invoke(() =>
            {
                var first = new Channel { Name = "CCTV-1" };
                var list = new ListBox { ItemsSource = new List<Channel> { first } };
                list.SelectedItem = first;
                int changes = 0;
                list.SelectionChanged += (_, __) => changes++;

                ChannelListSelection.Sync(list, first);
                ChannelListSelection.Sync(list, first);

                Assert.AreSame(first, list.SelectedItem);
                Assert.AreEqual(0, changes, "re-syncing the same channel must not raise SelectionChanged again");
            });
        }

        /// <summary>
        /// The click handler marks the preview mouse-down handled, so the ListBox cannot select the clicked
        /// row on its own. Both click paths and every other play entry point must therefore mirror the
        /// channel into the lists; these guards pin that wiring against a silent regression.
        /// </summary>
        [TestMethod]
        public void WindowWiring_SyncsSelectionOnClickAndOnCurrentChannelChange()
        {
            var lifecycle = File.ReadAllText(Path.Combine(RepoRoot(), "MainWindow.LifecycleAndEpg.partial.cs"));
            var events = File.ReadAllText(Path.Combine(RepoRoot(), "MainWindow.EventsAndStartup.partial.cs"));

            StringAssert.Contains(lifecycle, "SyncChannelListSelection(ch);",
                "the click path must move the frame itself, before playback decides whether it can start");
            StringAssert.Contains(lifecycle, "ChannelListSelection.Sync(ListChannels, channel);");
            StringAssert.Contains(lifecycle, "ChannelListSelection.Sync(ListFavorites, channel);");
            StringAssert.Contains(events, "e.PropertyName == nameof(MainShellViewModel.CurrentChannel)",
                "every other play path (auto play, history, web remote) must move the frame too");
        }

        static string RepoRoot()
        {
            var directory = new DirectoryInfo(Path.GetDirectoryName(typeof(ChannelListSelectionTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && directory != null; i++, directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "LibmpvIptvClient.csproj"))) return directory.FullName;
            }
            throw new DirectoryNotFoundException("repository root not found");
        }
    }
}
