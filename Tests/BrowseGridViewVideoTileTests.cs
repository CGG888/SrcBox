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

        private static IEnumerable<T> FindLogical<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
        {
            foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root))
            {
                if (child is T match) yield return match;
                if (child is System.Windows.DependencyObject dep)
                {
                    foreach (var nested in FindLogical<T>(dep)) yield return nested;
                }
            }
        }

        [TestMethod]
        public void VideoTile_SwitchesBetweenNativeSurface_AndFrozenSnapshot()
        {
            WpfTestHost.Invoke(() =>
            {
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
                var channels = Channels(6);
                grid.Configure(6, channels, BrowsePlaybackMode.Thumbnails, 3, false, videoOutput: true);

                var tileHost = grid.FindName("TileHost") as System.Windows.Controls.Panel;
                Assert.IsNotNull(tileHost, "the tile host must be reachable for inspection");
                var tileButton = tileHost!.Children.OfType<System.Windows.Controls.Button>().First();
                var host = FindLogical<System.Windows.Forms.Integration.WindowsFormsHost>(tileButton).First();
                var image = FindLogical<System.Windows.Controls.Image>(tileButton).First();
                Assert.IsNotNull(FindLogical<System.Windows.Controls.Border>(tileButton).FirstOrDefault(b => b.Child is System.Windows.Controls.TextBlock tb && tb.Text == "1"),
                    "the tile number badge must be reachable in the video area");
                var channel = channels[0];

                // Pending tiles have neither a native surface nor a snapshot on screen.
                Assert.AreEqual(System.Windows.Visibility.Collapsed, host.Visibility);
                Assert.AreEqual(System.Windows.Visibility.Collapsed, image.Visibility);

                grid.ApplyUpdate(new BrowseSlotUpdate
                {
                    SlotIndex = 0, Channel = channel, PlaylistIndex = 0, PlaylistCount = 6,
                    State = BrowseSlotState.Loading, Revision = 1
                });
                Assert.AreEqual(System.Windows.Visibility.Visible, host.Visibility, "loading must reveal the native video surface");
                Assert.AreEqual(System.Windows.Visibility.Collapsed, image.Visibility);

                grid.ApplyUpdate(new BrowseSlotUpdate
                {
                    SlotIndex = 0, Channel = channel, PlaylistIndex = 0, PlaylistCount = 6,
                    State = BrowseSlotState.Live, Revision = 2
                });
                Assert.AreEqual(System.Windows.Visibility.Visible, host.Visibility, "the live tile renders natively");
                Assert.AreEqual(System.Windows.Visibility.Collapsed, image.Visibility);

                // When the channel's turn ends, the session publishes the last frame and releases its
                // decoder. WPF overlays cannot cover an airspace host, so the frozen picture only
                // becomes visible once the host is collapsed.
                var pixels = new byte[2 * 2 * 4];
                pixels[0] = 0x11; pixels[1] = 0x22; pixels[2] = 0x33; pixels[3] = 0xFF;
                grid.ApplyUpdate(new BrowseSlotUpdate
                {
                    SlotIndex = 0, Channel = channel, PlaylistIndex = 0, PlaylistCount = 6,
                    State = BrowseSlotState.Frozen, Pixels = pixels, FrameWidth = 2, FrameHeight = 2, Revision = 3
                });
                Assert.AreEqual(System.Windows.Visibility.Collapsed, host.Visibility, "frozen tiles hide the native surface");
                Assert.AreEqual(System.Windows.Visibility.Visible, image.Visibility, "frozen tiles show the captured snapshot");
                var bitmap = image.Source as System.Windows.Media.Imaging.WriteableBitmap;
                Assert.IsNotNull(bitmap, "frozen pixels must be materialized into the tile bitmap");
                Assert.AreEqual(2, bitmap!.PixelWidth);
                Assert.AreEqual(2, bitmap.PixelHeight);
                var readback = new byte[16];
                bitmap.CopyPixels(readback, 8, 0);
                Assert.AreEqual(0x11, readback[0]);
                Assert.AreEqual(0x22, readback[1]);
                Assert.AreEqual(0x33, readback[2]);

                // The tile is recycled for a later channel: the old snapshot is dropped and the
                // native surface comes back for the new live channel.
                var nextChannel = new Channel { Name = "Later channel", Sources = channels[0].Sources };
                grid.ApplyUpdate(new BrowseSlotUpdate
                {
                    SlotIndex = 0, Channel = nextChannel, PlaylistIndex = 6, PlaylistCount = 12,
                    State = BrowseSlotState.Loading, Revision = 4
                });
                Assert.AreEqual(System.Windows.Visibility.Visible, host.Visibility);
                Assert.AreEqual(System.Windows.Visibility.Collapsed, image.Visibility);
                Assert.IsNull(image.Source, "the previous channel's snapshot must not leak onto the recycled tile");

                grid.ApplyUpdate(new BrowseSlotUpdate
                {
                    SlotIndex = 0, Channel = nextChannel, PlaylistIndex = 6, PlaylistCount = 12,
                    State = BrowseSlotState.Unavailable, Message = "no picture", Revision = 5
                });
                Assert.AreEqual(System.Windows.Visibility.Collapsed, host.Visibility, "a failed tile must not keep a black native surface");
                Assert.AreEqual(System.Windows.Visibility.Collapsed, image.Visibility);
            });
        }
    }
}
