using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Xml.Linq;
using LibmpvIptvClient.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Floating player overlays belong to the player window's z-order. They must not be forced
    /// top-most from XAML, and popup overlays must be gated by foreground / z-order checks so
    /// they never appear above another application covering the player.
    /// </summary>
    [TestClass]
    public class PlayerOverlayZOrderTests
    {
        [DataTestMethod]
        [DataRow("TopOverlay.xaml")]
        [DataRow("OverlayControls.xaml")]
        [DataRow("ChannelNumberOverlay.xaml")]
        public void WindowOverlays_DoNotForceTopmostInXaml(string file)
        {
            var root = XDocument.Load(Path.Combine(RepoRoot(), "Controls", "Components", file)).Root;
            Assert.IsNotNull(root);
            var topmost = root!.Attributes().FirstOrDefault(a => a.Name.LocalName == "Topmost");
            Assert.IsNull(topmost, $"{file} must follow the player window's Topmost state instead of forcing it in XAML");
        }

        [TestMethod]
        public void OverlayManager_SynchronizesOverlayTopmostWithOwner()
        {
            var source = File.ReadAllText(Path.Combine(RepoRoot(), "Architecture", "Presentation", "View", "MainWindowOverlayManager.cs"));

            StringAssert.Contains(source, "public void SyncOverlayWindowTopmost()");
            StringAssert.Contains(source, "_overlayWpf.Topmost = _window.Topmost");
            StringAssert.Contains(source, "_channelNumberWpf.Topmost = _window.Topmost");
            StringAssert.Contains(source, "PlayerOverlayGuard.IsForegroundOwnedByOtherProcess()");
            Assert.AreEqual(0, CountOccurrences(source, "TopOverlay.Topmost = true"),
                "the top bar must copy the owner's Topmost state rather than forcing true");
        }

        [TestMethod]
        public void PopupOverlays_AreGatedByForegroundAndZOrderChecks()
        {
            var root = RepoRoot();
            var info = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackLayout.partial.cs"));
            var notice = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackNotice.partial.cs"));

            StringAssert.Contains(info, "!IsActive ||");
            StringAssert.Contains(info, "IsVideoInfoOverlayCoveredByOtherApp()");
            StringAssert.Contains(notice, "if (!IsActive) return false;");
            StringAssert.Contains(notice, "IsPlaybackNoticeCoveredByOtherApp()");
        }

        [TestMethod]
        public void PlaybackNoticePopup_FollowsThePlayerWindowSynchronously()
        {
            var root = RepoRoot();
            var notice = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackNotice.partial.cs"));

            // The buffering notice is a separate native window; it must follow the owner through
            // WM_MOVING / WM_SIZE and the per-frame fallback instead of waiting for a WPF layout
            // pass after the move has already been painted.
            StringAssert.Contains(notice, "WmMoving = 0x0216");
            StringAssert.Contains(notice, "WmEnterSizeMove = 0x0231");
            StringAssert.Contains(notice, "WmExitSizeMove = 0x0232");
            StringAssert.Contains(notice, "CompositionTarget.Rendering += OnPlaybackNoticeRendering");
            StringAssert.Contains(notice, "CompositionTarget.Rendering -= OnPlaybackNoticeRendering");
            StringAssert.Contains(notice, "SetWindowPos(popupHandle, IntPtr.Zero");
            StringAssert.Contains(notice, "SwpNoSize | SwpNoZOrder | SwpNoActivate");
            StringAssert.Contains(notice, "MovePlaybackNoticePopup(proposed.Left, proposed.Top)");
            Assert.AreEqual(0, CountOccurrences(notice, "PlaybackNoticePopup.PlacementTarget = null"),
                "re-anchoring the popup while the window moves makes the buffering layer lag behind");
        }

        [TestMethod]
        public void BufferingNotice_IsClickThroughWhileFailuresRemainInteractive()
        {
            var root = RepoRoot();
            var notice = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackNotice.partial.cs"));
            var xaml = File.ReadAllText(Path.Combine(root, "MainWindow.xaml"));

            StringAssert.Contains(notice, "PlaybackNoticeInputPolicy.IsClickThrough(_shell.PlaybackNoticeKind)");
            StringAssert.Contains(notice, "PlaybackNoticeOverlay.IsHitTestVisible = !clickThrough");
            StringAssert.Contains(notice, "WsExTransparent");
            StringAssert.Contains(notice, "SetWindowLong(popupHandle, GwlExStyle, wanted)");
            StringAssert.Contains(notice, "ApplyPlaybackNoticeInputMode(false)");
            StringAssert.Contains(notice, "e.PropertyName == nameof(MainShellViewModel.PlaybackNoticeKind)");
            StringAssert.Contains(xaml, "x:Name=\"PlaybackNoticeOverlay\" Background=\"#D9000000\" IsHitTestVisible=\"False\"");
            StringAssert.Contains(xaml, "<DataTrigger Binding=\"{Binding PlaybackNoticeKind}\" Value=\"Buffering\">");
            StringAssert.Contains(xaml, "<Setter Property=\"Visibility\" Value=\"Collapsed\"/>");
        }

        [TestMethod]
        public void OverlayGuard_IgnoresMissingOwnerOrPoints()
        {
            Assert.IsFalse(PlayerOverlayGuard.IsAnyPointCoveredByOtherProcess(null!, new Point(10, 10)));
            RunOnStaThread(() =>
            {
                var window = new Window();
                Assert.IsFalse(PlayerOverlayGuard.IsAnyPointCoveredByOtherProcess(window));
            });
        }

        static void RunOnStaThread(Action action)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw new AssertFailedException(failure.Message, failure);
        }

        static int CountOccurrences(string source, string value)
        {
            var count = 0;
            for (var index = source.IndexOf(value, StringComparison.Ordinal); index >= 0;
                 index = source.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            {
                count++;
            }
            return count;
        }

        static string RepoRoot()
        {
            var directory = new DirectoryInfo(Path.GetDirectoryName(typeof(PlayerOverlayZOrderTests).Assembly.Location) ?? AppContext.BaseDirectory);
            for (var i = 0; i < 10 && directory != null; i++, directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "LibmpvIptvClient.csproj"))) return directory.FullName;
            }
            throw new DirectoryNotFoundException("repository root not found");
        }
    }
}
