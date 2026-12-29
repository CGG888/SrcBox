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
        public void PlaybackNoticePopup_StaysOutOfNativeMoveLoopAndRecoversAfter()
        {
            var root = RepoRoot();
            var notice = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackNotice.partial.cs"));

            // Repositioning a separate native popup from inside Windows' modal move/size loop
            // stalls the loop and leaves mouse capture held after the pointer is released. Keep
            // the transient notice hidden while the loop is active and refresh it afterwards.
            StringAssert.Contains(notice, "WmEnterSizeMove = 0x0231");
            StringAssert.Contains(notice, "WmExitSizeMove = 0x0232");
            StringAssert.Contains(notice, "_playbackNoticeMoveLoopActive = true;");
            StringAssert.Contains(notice, "HidePlaybackNoticePopup();");
            StringAssert.Contains(notice, "_playbackNoticeMoveLoopActive = false;");
            StringAssert.Contains(notice, "Dispatcher.BeginInvoke(new Action(UpdatePlaybackNoticePopup)");
            StringAssert.Contains(notice, "if (!_playbackNoticeMoveLoopActive) RepositionPlaybackNoticePopup();");
            StringAssert.Contains(notice, "else if (msg == WmWindowPosChanged && !_playbackNoticeMoveLoopActive)");
            StringAssert.Contains(notice, "if (_playbackNoticeMoveLoopActive) return;");
            StringAssert.Contains(notice, "SetWindowPos(popupHandle, IntPtr.Zero");
            StringAssert.Contains(notice, "SwpNoZOrder | SwpNoActivate");
            // The popup must track the video area size on every sync so maximize/fullscreen exit
            // and drawer toggles never clip or detach the poster collage.
            StringAssert.Contains(notice, "void SyncPlaybackNoticeSize()");
            StringAssert.Contains(notice, "VideoArea.SizeChanged +=");
            StringAssert.Contains(notice, "_playbackNoticeMoveLoopActive = false;");
            Assert.AreEqual(0, CountOccurrences(notice, "CompositionTarget.Rendering"),
                "per-frame native repositioning inside the move loop keeps the mouse captured");
            Assert.AreEqual(0, CountOccurrences(notice, "MovePlaybackNoticePopup(proposed"),
                "the notice must not be moved synchronously from WM_MOVING");
            Assert.AreEqual(0, CountOccurrences(notice, "PlaybackNoticePopup.PlacementTarget = null"),
                "re-anchoring the popup while the window moves makes the buffering layer lag behind");
        }

        [TestMethod]
        public void PlaybackNotice_NeverInterceptsInput_AndFailuresRetryViaSurface()
        {
            var root = RepoRoot();
            var notice = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackNotice.partial.cs"));
            var xaml = File.ReadAllText(Path.Combine(root, "MainWindow.xaml"));
            var events = File.ReadAllText(Path.Combine(root, "MainWindow.EventsAndStartup.partial.cs"));

            StringAssert.Contains(notice, "PlaybackNoticeOverlay.IsHitTestVisible = false;");
            StringAssert.Contains(notice, "WsExTransparent");
            StringAssert.Contains(notice, "WsExNoActivate");
            StringAssert.Contains(notice, "WsExToolWindow");
            StringAssert.Contains(notice, "WmMouseActivate = 0x0021");
            StringAssert.Contains(notice, "MaNoActivate = 3");
            StringAssert.Contains(notice, "source.AddHook(PlaybackNoticePopupWindowProc)");
            StringAssert.Contains(notice, "SetWindowLong(popupHandle, GwlExStyle, wanted)");
            StringAssert.Contains(notice, "ApplyPlaybackNoticePassThrough()");
            StringAssert.Contains(notice, "PlaybackNoticeInputPolicy.ShouldRetryOnSurfaceClick(");
            Assert.AreEqual(0, CountOccurrences(notice, "IsHitTestVisible = !clickThrough"));
            Assert.AreEqual(0, CountOccurrences(notice, "ApplyPlaybackNoticeInputMode(false)"),
                "hiding the notice must never restore interactive styles that stall the player");
            StringAssert.Contains(notice, "e.PropertyName == nameof(MainShellViewModel.PlaybackNoticeKind)");
            StringAssert.Contains(events, "TryRetryFromPlaybackNotice()");
            StringAssert.Contains(xaml, "x:Name=\"PlaybackNoticeOverlay\" Background=\"#D9000000\" IsHitTestVisible=\"False\"");
            StringAssert.Contains(xaml, "<DataTrigger Binding=\"{Binding PlaybackNoticeKind}\" Value=\"Buffering\">");
            StringAssert.Contains(xaml, "<Setter Property=\"Visibility\" Value=\"Collapsed\"/>");
        }

        [TestMethod]
        public void OverlayGuard_IgnoresMissingOwnerOrPoints()
        {
            Assert.IsFalse(PlayerOverlayGuard.IsAnyPointCoveredByOtherProcess(null!, new Point(10, 10)));
            Assert.IsFalse(PlayerOverlayGuard.IsRectangleCoveredByOtherProcess(null!, new Rect(0, 0, 100, 40)));
            RunOnStaThread(() =>
            {
                var window = new Window();
                Assert.IsFalse(PlayerOverlayGuard.IsAnyPointCoveredByOtherProcess(window));
                Assert.IsFalse(PlayerOverlayGuard.IsRectangleCoveredByOtherProcess(window, Rect.Empty));
            });
        }

        [TestMethod]
        public void PausePlayPopup_PositionsNativelyAndStaysOutOfNativeMoveLoop()
        {
            var root = RepoRoot();
            var pause = File.ReadAllText(Path.Combine(root, "MainWindow.PauseOverlay.partial.cs"));
            var xaml = File.ReadAllText(Path.Combine(root, "MainWindow.xaml"));

            // WPF placement offsets drift under per-monitor DPI; the popup must be centered with
            // native screen pixels and hidden during Windows' modal move/resize loop.
            StringAssert.Contains(pause, "GetWindowRect(popupHandle, out var rect)");
            StringAssert.Contains(pause, "VideoArea.PointToScreen(new System.Windows.Point(");
            StringAssert.Contains(pause, "SetWindowPos(popupHandle, IntPtr.Zero, left, top, 0, 0,");
            StringAssert.Contains(pause, "SwpNoSize | SwpNoZOrder | SwpNoActivate");
            StringAssert.Contains(pause, "if (msg == WmEnterSizeMove)");
            StringAssert.Contains(pause, "PausePlayPopup.IsOpen = false;");
            StringAssert.Contains(pause, "if (msg == WmExitSizeMove)");
            StringAssert.Contains(pause, "Dispatcher.BeginInvoke(new Action(UpdatePausePlayPopup)");
            StringAssert.Contains(pause, "else if (msg == WmWindowPosChanged && !_pausePlayMoveLoopActive)");
            StringAssert.Contains(pause, "if (!_pausePlayMoveLoopActive && PausePlayPopup.IsOpen) MovePausePlayPopup();");
            Assert.AreEqual(0, CountOccurrences(pause, "CompositionTarget.Rendering"),
                "per-frame native repositioning inside the move loop keeps the mouse captured");
            StringAssert.Contains(xaml, "<Popup x:Name=\"PausePlayPopup\"");
            // The play glyph is a rounded Material Symbols triangle kept inside a centered 24x24
            // Viewbox so its built-in optical offset survives; the previous raw-geometry sizing
            // rendered a sharp, lopsided triangle inside the circle.
            StringAssert.Contains(xaml, "Material Symbols Rounded \"play_arrow\"");
            StringAssert.Contains(xaml, "<Viewbox Width=\"64\" Height=\"64\"");
            StringAssert.Contains(xaml, "<Canvas Width=\"24\" Height=\"24\">");
            StringAssert.Contains(xaml, "Data=\"M 8 17.175 L 8 6.825 C 8 6.542 8.1 6.304 8.3 6.112");

            // WPF converts Path.Data at runtime; make sure the normalized glyph parses and stays
            // inside its 24x24 grid.
            var match = System.Text.RegularExpressions.Regex.Match(
                xaml, "x:Name=\"Triangle\"[\\s\\S]*?Data=\"([^\"]+)\"");
            Assert.IsTrue(match.Success, "play glyph geometry not found");
            var geometry = System.Windows.Media.Geometry.Parse(match.Groups[1].Value);
            var bounds = geometry.Bounds;
            Assert.IsTrue(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= 24 && bounds.Bottom <= 24,
                $"play glyph bounds {bounds} must stay inside the 24x24 grid");
        }

        [TestMethod]
        public void VODLoadingPage_PosterCollageLivesInPlaybackNoticePopup()
        {
            var root = RepoRoot();
            var xaml = File.ReadAllText(Path.Combine(root, "MainWindow.xaml"));
            var shell = File.ReadAllText(Path.Combine(root, "Architecture", "Presentation", "Mvvm", "MainWindow", "MainShellViewModel.cs"));
            var vod = File.ReadAllText(Path.Combine(root, "MainWindow.Vod.partial.cs"));

            // A WPF Border inside the window is covered by the WinForms video host; the loading page
            // with its poster collage must use the Popup that renders above the video surface.
            Assert.AreEqual(0, CountOccurrences(xaml, "x:Name=\"VodBufferingOverlay\""),
                "the in-window VOD overlay is hidden behind the WinForms video host");
            StringAssert.Contains(xaml, "ItemsSource=\"{Binding VodDock.BackdropPosters}\"");
            StringAssert.Contains(xaml, "<DataTrigger Binding=\"{Binding PlaybackMode}\" Value=\"Vod\">");
            StringAssert.Contains(shell, "public void BeginVodBufferingNotice()");
            StringAssert.Contains(shell, "public void EndVodBufferingNotice()");
            StringAssert.Contains(shell, "var keepVodLoadingPage = _vodStartupBuffering");
            StringAssert.Contains(vod, "_shell.BeginVodBufferingNotice();");
            StringAssert.Contains(vod, "try { _shell.EndVodBufferingNotice(); } catch { }");

            // Switching titles must not leave the previous show's collage behind, and a poster
            // finishing download off the UI thread must be marshalled back through the dispatcher.
            var dockViewModel = File.ReadAllText(Path.Combine(root, "Architecture", "Presentation", "Mvvm", "Vod", "VodDockViewModel.cs"));
            StringAssert.Contains(dockViewModel, "_nowPlayingPoster = null;");
            StringAssert.Contains(dockViewModel, "BackdropPosters.Clear();");
            StringAssert.Contains(dockViewModel, "System.Windows.Application.Current?.Dispatcher");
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

        [TestMethod]
        public void RealtimeSubtitleSettings_ComboBoxUsesThemeAwareStyles()
        {
            var root = RepoRoot();
            var xaml = File.ReadAllText(Path.Combine(root, "Controls", "RealtimeTranslationSettingsView.xaml"));

            StringAssert.Contains(xaml, "x:Key=\"RtCombo\" TargetType=\"ComboBox\" BasedOn=\"{StaticResource DefaultComboBoxStyle}\"");
            StringAssert.Contains(xaml, "x:Key=\"RtComboItem\" TargetType=\"ComboBoxItem\" BasedOn=\"{StaticResource DefaultComboBoxItemStyle}\"");
            StringAssert.Contains(xaml, "Property=\"ItemContainerStyle\" Value=\"{StaticResource RtComboItem}\"");
            StringAssert.Contains(xaml, "Property=\"Foreground\" Value=\"{DynamicResource TextPrimaryBrush}\"");
            StringAssert.Contains(xaml, "Property=\"Background\" Value=\"{DynamicResource InputBackgroundBrush}\"");
            StringAssert.Contains(xaml, "Property=\"BorderBrush\" Value=\"{DynamicResource BorderBrushCommon}\"");
            StringAssert.Contains(xaml, "Property=\"IsHighlighted\" Value=\"True\"");
            StringAssert.Contains(xaml, "Value=\"{DynamicResource ButtonHoverBackgroundBrush}\"");
            StringAssert.Contains(xaml, "Property=\"IsSelected\" Value=\"True\"");
            StringAssert.Contains(xaml, "Value=\"{DynamicResource AccentSubtleBrush}\"");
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
