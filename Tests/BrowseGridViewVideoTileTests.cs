using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Controls.Components;
using LibmpvIptvClient.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class BrowseGridViewVideoTileTests
    {
        private static System.Windows.ResourceDictionary LoadThemeDictionary()
            => new System.Windows.ResourceDictionary
            {
                Source = new System.Uri("pack://application:,,,/SrcBox;component/Resources/Colors.Dark.xaml", System.UriKind.Absolute)
            };

        private static List<Channel> Channels(int count)
            => Enumerable.Range(0, count).Select(i => new Channel
            {
                Name = $"Channel {i + 1}",
                Sources = new List<Source> { new Source { Url = $"http://127.0.0.1/stream/{i + 1}" } }
            }).ToList();

        [DataTestMethod]
        [DataRow(6)]
        [DataRow(9)]
        public void ConfigureVideoTiles_CreatesNativeSurfaces_WithoutReusingALogicalChild(int gridSize)
        {
            WpfTestHost.Invoke(() =>
            {
                // BrowseGridView resolves theme brushes while its XAML initializes. Merge the palette
                // only for construction, then move it to the control scope so other tests still see a
                // bare application without a pre-applied theme (see FullscreenOverlayPaletteTests).
                var app = System.Windows.Application.Current
                    ?? new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                var theme = LoadThemeDictionary();
                app.Resources.MergedDictionaries.Add(theme);
                BrowseGridView grid;
                try
                {
                    grid = new BrowseGridView();
                }
                finally
                {
                    app.Resources.MergedDictionaries.Remove(theme);
                }
                grid.Resources.MergedDictionaries.Add(theme);
                grid.Configure(gridSize, Channels(gridSize), BrowsePlaybackMode.Thumbnails, 3, false, videoOutput: true);
                for (int i = 0; i < gridSize; i++)
                {
                    Assert.AreNotEqual(System.IntPtr.Zero, grid.GetVideoSurfaceHandle(i), $"Tile {i + 1} has no native video surface.");
                }
                // A second configure (e.g. after returning from a fallback) must rebuild cleanly.
                grid.Configure(gridSize, Channels(gridSize), BrowsePlaybackMode.Thumbnails, 3, false, videoOutput: true);
                for (int i = 0; i < gridSize; i++)
                {
                    Assert.AreNotEqual(System.IntPtr.Zero, grid.GetVideoSurfaceHandle(i), $"Tile {i + 1} has no native video surface after reconfigure.");
                }
            });
        }
    }
}
