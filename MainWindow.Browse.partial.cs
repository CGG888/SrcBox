using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Platform.Player;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient
{
    /// <summary>
    /// Browse mode lifecycle: prompt for 6/9 tiles, pause and mute the main player, rotate live
    /// previews inside the player area, then either restore playback or hand the chosen channel
    /// to the normal PlayChannel pipeline.
    /// </summary>
    public partial class MainWindow
    {
        private BrowseSession? _browseSession;
        private CancellationTokenSource? _browseCts;
        private Task? _browseTask;
        private Task _browseCleanupTask = Task.CompletedTask;
        private volatile bool _isBrowsing;
        private bool _browseHooksAttached;
        private bool _browseSavedMuted;
        private bool _browseSavedPaused;
        private Visibility _browseSavedVideoHostVisibility = Visibility.Visible;

        private void EnsureBrowseHooks()
        {
            if (_browseHooksAttached) return;
            _browseHooksAttached = true;
            BrowseGrid.ExitClicked += OnBrowseExitClicked;
            _shell.ChannelPlaybackActions.PlaybackStarting += OnBrowseExternalPlaybackStarting;
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e) => OpenBrowse();

        /// <summary>Entry point shared by the windowed title bar and the fullscreen top overlay.</summary>
        private void OpenBrowse()
        {
            if (_isBrowsing)
            {
                _ = ExitBrowseAsync();
                return;
            }

            var dialog = new BrowseModeDialog { Owner = this };
            if (dialog.ShowDialog() != true) return;
            int gridSize = dialog.SelectedGridSize == 6 ? 6 : 9;
            _ = StartBrowseAsync(gridSize);
        }

        private async Task StartBrowseAsync(int gridSize)
        {
            try
            {
                EnsureBrowseHooks();
                try { await _browseCleanupTask.ConfigureAwait(true); } catch { }
                if (_isBrowsing) return;

                var snapshot = (_shell.FilteredChannels is { Count: > 0 } filtered
                        ? filtered
                        : _shell.Channels)
                    .Where(c => c != null)
                    .ToList();
                if (snapshot.Count == 0)
                {
                    ModernMessageBox.Show(this,
                        Localizer.S("Browse_NoChannel", "暂无频道"),
                        Localizer.S("Browse_DialogTitle", "浏览频道"),
                        MessageBoxButton.OK);
                    return;
                }

                _browseSavedMuted = _shell.IsMuted;
                _browseSavedPaused = _shell.IsPaused;
                _browseSavedVideoHostVisibility = VideoHost.Visibility;

                var engine = new MpvBrowsePreviewEngine();
                var cts = new CancellationTokenSource();
                var session = new BrowseSession(snapshot, gridSize, engine, ResolveBrowseUrl);
                session.Updated += update =>
                {
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ReferenceEquals(_browseSession, session)) BrowseGrid.ApplyUpdate(update);
                        }));
                    }
                    catch { }
                };
                session.ActiveSlotChanged += index =>
                {
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ReferenceEquals(_browseSession, session)) BrowseGrid.SetActiveSlot(index);
                        }));
                    }
                    catch { }
                };

                _browseSession = session;
                _browseCts = cts;
                _isBrowsing = true;
                try
                {
                    _overlayManager.SetInteractiveOverlaysSuppressed(true);
                    HideVideoInfoOverlay();
                    BrowseGrid.Configure(gridSize, snapshot);
                    BrowseGrid.RefreshLocalization();
                    BrowseGrid.TileClicked -= OnBrowseTileClicked;
                    BrowseGrid.TileClicked += OnBrowseTileClicked;
                    BrowseGrid.Visibility = Visibility.Visible;
                    VideoHost.Visibility = Visibility.Collapsed;
                    _shell.IsMuted = true;
                    _shell.IsPaused = true;
                    _browseTask = Task.Run(() => session.RunAsync(cts.Token));
                    Logger.Info($"[Browse] started grid={gridSize} channels={session.ChannelCount} dwell={BrowseSession.DefaultDwellSeconds}s");
                }
                catch
                {
                    await ExitBrowseAsync(restorePlayback: true).ConfigureAwait(true);
                    throw;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Browse] start failed: {ex.Message}");
            }
        }

        /// <summary>Signs a channel URL at load time so protected gateways can rotate their token.</summary>
        private static string? ResolveBrowseUrl(Channel channel)
        {
            try
            {
                var raw = channel?.Sources?.FirstOrDefault()?.Url;
                if (string.IsNullOrWhiteSpace(raw)) return null;
                var withExtra = UrlQueryHelper.AppendQuery(raw, AppSettings.Current?.HttpHeaders?.ExtraPlaybackQuery);
                var resolved = GatewayPlaybackPolicy.ResolveForChannel(channel, withExtra);
                return resolved.IsBlocked || string.IsNullOrWhiteSpace(resolved.Url) ? null : resolved.Url;
            }
            catch
            {
                return null;
            }
        }

        private void OnBrowseExitClicked()
        {
            if (_isBrowsing) _ = ExitBrowseAsync();
        }

        private async void OnBrowseTileClicked(int index)
        {
            if (!_isBrowsing) return;
            // The tile's mapping changes as the rotation recycles cells. Read the UI's current
            // binding so a click always opens the channel whose picture is actually on screen.
            var channel = BrowseGrid.GetChannel(index);
            if (channel == null) return;
            try
            {
                await ExitBrowseAsync(restorePlayback: true).ConfigureAwait(true);
                if (_isBrowsing) return;
                Logger.Info($"[Browse] tile {index + 1} selected -> {channel.Name}");
                _shell.ChannelPlaybackActions.PlayChannel(channel);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Browse] tile select failed: {ex.Message}");
            }
        }

        private void OnBrowseExternalPlaybackStarting(Channel channel)
        {
            if (!_isBrowsing) return;
            _ = ExitForExternalPlaybackAsync();
        }

        private async Task ExitForExternalPlaybackAsync()
        {
            if (!_isBrowsing) return;
            bool restoreMute = _browseSavedMuted;
            await ExitBrowseAsync(restorePlayback: false, restoreVideoHost: false).ConfigureAwait(true);
            try { VideoHost.Visibility = Visibility.Visible; } catch { }
            _shell.IsMuted = restoreMute;
            if (_shell.IsPaused) _shell.IsPaused = false;
        }

        private void OnBrowseChannelListChanged()
        {
            if (!_isBrowsing) return;
            Logger.Info("[Browse] channel list changed; leaving browse mode");
            _ = ExitBrowseAsync();
        }

        /// <summary>
        /// Leaves browse mode. State and decode cancellation happen synchronously so the UI is
        /// responsive immediately; the returned task completes once the preview engine is disposed.
        /// </summary>
        private async Task ExitBrowseAsync(bool restorePlayback = true, bool restoreVideoHost = true)
        {
            if (!_isBrowsing)
            {
                try { await _browseCleanupTask.ConfigureAwait(true); } catch { }
                return;
            }

            _isBrowsing = false;
            var session = _browseSession;
            var cts = _browseCts;
            var task = _browseTask;
            _browseSession = null;
            _browseCts = null;
            _browseTask = null;
            try { cts?.Cancel(); } catch { }
            try { BrowseGrid.TileClicked -= OnBrowseTileClicked; } catch { }
            try { BrowseGrid.Visibility = Visibility.Collapsed; } catch { }
            try { _overlayManager.SetInteractiveOverlaysSuppressed(false); } catch { }
            if (restoreVideoHost)
            {
                try { VideoHost.Visibility = _browseSavedVideoHostVisibility; } catch { }
            }

            if (restorePlayback)
            {
                _shell.IsMuted = _browseSavedMuted;
                _shell.IsPaused = _browseSavedPaused;
            }

            Logger.Info(restorePlayback ? "[Browse] stopped; playback state restored" : "[Browse] stopped for external playback");
            _browseCleanupTask = CleanupBrowseSessionAsync(session, cts, task);
            try { await _browseCleanupTask.ConfigureAwait(true); } catch { }
            if (restorePlayback)
            {
                try { UpdateVideoInfoOverlayVisibility(); } catch { }
            }
        }

        private static async Task CleanupBrowseSessionAsync(BrowseSession? session, CancellationTokenSource? cts, Task? task)
        {
            if (task != null)
            {
                try { await task.ConfigureAwait(false); } catch (Exception ex) { Logger.Debug($"[Browse] worker ended: {ex.Message}"); }
            }
            try { cts?.Dispose(); } catch { }
            try { session?.Dispose(); } catch (Exception ex) { Logger.Debug($"[Browse] dispose: {ex.Message}"); }
        }

        /// <summary>Closing/tray path: no UI continuation may be awaited while the window is going away.</summary>
        private void StopBrowseBlocking()
        {
            if (_isBrowsing)
            {
                _isBrowsing = false;
                var session = _browseSession;
                var cts = _browseCts;
                var task = _browseTask;
                _browseSession = null;
                _browseCts = null;
                _browseTask = null;
                try { cts?.Cancel(); } catch { }
                try { BrowseGrid.TileClicked -= OnBrowseTileClicked; } catch { }
                try { BrowseGrid.Visibility = Visibility.Collapsed; } catch { }
                try { _overlayManager.SetInteractiveOverlaysSuppressed(false); } catch { }
                try { VideoHost.Visibility = _browseSavedVideoHostVisibility; } catch { }
                _shell.IsMuted = _browseSavedMuted;
                _shell.IsPaused = _browseSavedPaused;
                _browseCleanupTask = CleanupBrowseSessionAsync(session, cts, task);
            }
            try { _browseCleanupTask.Wait(TimeSpan.FromSeconds(3)); } catch { }
        }
    }
}
