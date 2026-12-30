using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Application.Player;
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
        private IBrowseRunSession? _browseSession;
        private CancellationTokenSource? _browseCts;
        private Task? _browseTask;
        private Task _browseCleanupTask = Task.CompletedTask;
        private volatile bool _isBrowsing;
        private bool _browseHooksAttached;
        private bool _browseSavedMuted;
        private bool _browseSavedPaused;
        private Visibility _browseSavedVideoHostVisibility = Visibility.Visible;
        private int _browseGridSize;
        private int _browseDwellSeconds = BrowseSession.DefaultDwellSeconds;
        private IReadOnlyList<Channel> _browseChannels = Array.Empty<Channel>();
        private BrowseHoverAudioController? _browseHoverAudio;

        private sealed record BrowseLaunchOptions(
            BrowsePlaybackMode Mode,
            int DwellSeconds,
            BrowseAudioPlan Audio,
            bool FallbackNotice = false,
            bool LegacyPreview = false);

        private void EnsureBrowseHooks()
        {
            if (_browseHooksAttached) return;
            _browseHooksAttached = true;
            BrowseGrid.ExitClicked += OnBrowseExitClicked;
            BrowseGrid.TileHoverChanged += OnBrowseTileHoverChanged;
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

            var groups = _shell.ChannelGroups.Select(g => g.Name).ToList();
            var dialog = new BrowseModeDialog(AppSettings.Current, groups) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            int gridSize = dialog.SelectedGridSize == 6 ? 6 : 9;
            _ = StartBrowseAsync(gridSize, dialog.SelectedScopeGroup);
        }

        private List<Channel> ResolveBrowseChannels(string? scopeGroup)
        {
            var group = (scopeGroup ?? "").Trim();
            // Browse follows the channel list the user sees: duplicate playlist entries with the same
            // channel name are one channel with multiple sources, never several browse stops.
            var listed = _shell.ChannelListActions.BuildChannelFilterResult(
                _shell.Channels, "", group.Length > 0 ? group : null).Channels;
            if (listed.Count > 0) return listed.Where(c => c != null).ToList();
            if (group.Length > 0)
            {
                Logger.Warn($"[Browse] group '{group}' is empty or missing; falling back to all channels");
            }
            return _shell.ChannelListActions.BuildChannelFilterResult(_shell.Channels, "", null)
                .Channels.Where(c => c != null).ToList();
        }

        private async Task StartBrowseAsync(
            int gridSize,
            string? scopeGroup = null,
            IReadOnlyList<Channel>? presetChannels = null,
            BrowseLaunchOptions? presetOptions = null)
        {
            try
            {
                EnsureBrowseHooks();
                try { await _browseCleanupTask.ConfigureAwait(true); } catch { }
                if (_isBrowsing) return;

                var snapshot = presetChannels?.Where(c => c != null).ToList() ?? ResolveBrowseChannels(scopeGroup);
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

                var config = AppSettings.Current ?? new PlaybackSettings();
                var mode = config.BrowsePlayback == BrowsePlaybackMode.LiveWall
                    ? BrowsePlaybackMode.LiveWall
                    : BrowsePlaybackMode.Thumbnails;
                var options = presetOptions ?? new BrowseLaunchOptions(
                    mode,
                    Math.Clamp(config.BrowseDwellSeconds, 1, 30),
                    BrowseAudioPlan.For(config, mode));
                var audio = options.Audio;
                var cts = new CancellationTokenSource();
                IBrowseRunSession session;
                bool useVideoOutput = !options.LegacyPreview;
                if (useVideoOutput)
                {
                    // Configure first so every visible tile owns a native surface handle before its
                    // decoder is created. The video engines then draw straight into those handles.
                    _overlayManager.SetInteractiveOverlaysSuppressed(true);
                    HideVideoInfoOverlay();
                    BrowseGrid.Configure(gridSize, snapshot, options.Mode, options.DwellSeconds, options.FallbackNotice, videoOutput: true);
                    bool rotationAudio = options.Mode == BrowsePlaybackMode.Thumbnails && audio.RotationAudible;
                    bool playbackQuality = options.Mode == BrowsePlaybackMode.Thumbnails;
                    // Surface handles are captured on the UI thread once; the session asks the factory
                    // for an engine only when a tile actually plays. Rotation therefore creates one
                    // decoder per channel turn and disposes it right after the snapshot is taken.
                    var surfaces = new IntPtr[gridSize];
                    for (int i = 0; i < gridSize; i++)
                        surfaces[i] = BrowseGrid.GetVideoSurfaceHandle(i);
                    var videoSession = new BrowseVideoSession(
                        snapshot, gridSize,
                        slot =>
                        {
                            IntPtr surface = slot >= 0 && slot < surfaces.Length ? surfaces[slot] : IntPtr.Zero;
                            return new MpvVideoPreviewEngine(
                                surface,
                                audioEnabled: rotationAudio,
                                logTag: $"browse-video-{slot + 1}",
                                volume: rotationAudio ? audio.RotationVolume : 0,
                                playbackQuality: playbackQuality);
                        },
                        ResolveBrowseUrl, options.Mode,
                        dwellMs: options.DwellSeconds * 1000);
                    videoSession.FallbackSuggested += () =>
                    {
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(async () =>
                            {
                                if (!ReferenceEquals(_browseSession, videoSession) || !_isBrowsing) return;
                                int fallbackGrid = _browseGridSize;
                                int fallbackDwell = _browseDwellSeconds;
                                Logger.Warn("[Browse] video preview unavailable on every tile; falling back to screenshot previews");
                                await ExitBrowseAsync(restorePlayback: true).ConfigureAwait(true);
                                var fallbackConfig = AppSettings.Current ?? new PlaybackSettings();
                                await StartBrowseAsync(fallbackGrid, null, snapshot,
                                    new BrowseLaunchOptions(BrowsePlaybackMode.Thumbnails, fallbackDwell,
                                        BrowseAudioPlan.For(fallbackConfig, BrowsePlaybackMode.Thumbnails), true, LegacyPreview: true)).ConfigureAwait(true);
                            }));
                        }
                        catch { }
                    };
                    session = videoSession;
                }
                else if (options.Mode == BrowsePlaybackMode.LiveWall)
                {
                    int active = Math.Min(gridSize, snapshot.Count);
                    var engines = new List<IBrowsePreviewEngine>(active);
                    for (int i = 0; i < active; i++)
                        engines.Add(new MpvBrowsePreviewEngine(audioEnabled: false, logTag: $"browse-wall-{i + 1}"));
                    session = new BrowseLiveWallSession(snapshot, gridSize, engines, ResolveBrowseUrl, dwellMs: options.DwellSeconds * 1000);
                    if (session is BrowseLiveWallSession wall)
                    {
                        wall.FallbackSuggested += () =>
                        {
                            try
                            {
                                Dispatcher.BeginInvoke(new Action(async () =>
                                {
                                    if (!ReferenceEquals(_browseSession, session) || !_isBrowsing) return;
                                    Logger.Warn("[Browse] live wall unavailable; falling back to thumbnail rotation");
                                    int fallbackGrid = _browseGridSize;
                                    int fallbackDwell = _browseDwellSeconds;
                                    await ExitBrowseAsync(restorePlayback: true).ConfigureAwait(true);
                                    var fallbackConfig = AppSettings.Current ?? new PlaybackSettings();
                                    await StartBrowseAsync(fallbackGrid, null, snapshot,
                                        new BrowseLaunchOptions(BrowsePlaybackMode.Thumbnails, fallbackDwell,
                                            BrowseAudioPlan.For(fallbackConfig, BrowsePlaybackMode.Thumbnails), true)).ConfigureAwait(true);
                                }));
                            }
                            catch { }
                        };
                    }
                }
                else
                {
                    // Rotation is one decoder: when enabled it plays the single active channel's
                    // sound; pointer hover is never wired to this engine.
                    var engine = new MpvBrowsePreviewEngine(audioEnabled: audio.RotationAudible, logTag: "browse", volume: audio.RotationVolume);
                    session = new BrowseSession(snapshot, gridSize, engine, ResolveBrowseUrl, dwellMs: options.DwellSeconds * 1000);
                }
                session.Updated += update =>
                {
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!ReferenceEquals(_browseSession, session)) return;
                            BrowseGrid.ApplyUpdate(update);
                            _browseHoverAudio?.UpdateChannel(update.SlotIndex, update.Channel);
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
                try { UpdateMediaInfoPopup(); } catch { }
                _browseGridSize = gridSize;
                _browseDwellSeconds = options.DwellSeconds;
                _browseChannels = snapshot;
                // Live-wall pictures are always silent. Only this mode may lazily create the
                // separate audio-only decoder, and nothing else is allowed to mute another engine.
                if (options.Mode == BrowsePlaybackMode.LiveWall && audio.HoverAudible)
                {
                    var hoverEngine = new MpvBrowsePreviewEngine(audioEnabled: true, logTag: "browse-hover-audio", audioOnly: true, volume: audio.HoverVolume);
                    _browseHoverAudio = new BrowseHoverAudioController(
                        hoverEngine,
                        ResolveBrowseUrl,
                        gridSize);
                    for (int i = 0; i < gridSize; i++)
                        _browseHoverAudio.UpdateChannel(i, session.GetChannel(i));
                }
                try
                {
                    _overlayManager.SetInteractiveOverlaysSuppressed(true);
                    HideVideoInfoOverlay();
                    if (!useVideoOutput)
                        BrowseGrid.Configure(gridSize, snapshot, options.Mode, options.DwellSeconds, options.FallbackNotice);
                    BrowseGrid.RefreshLocalization();
                    BrowseGrid.TileClicked -= OnBrowseTileClicked;
                    BrowseGrid.TileClicked += OnBrowseTileClicked;
                    BrowseGrid.Visibility = Visibility.Visible;
                    VideoHost.Visibility = Visibility.Collapsed;
                    // Silence the normal player on its engine only. Toggling the shell's persisted mute
                    // preference would leak Browse's temporary silence into normal playback/settings.
                    _shell.PlayerEngine?.SetMute(true);
                    _shell.IsPaused = true;
                    _browseTask = Task.Run(() => session.RunAsync(cts.Token));
                    string audioLog = options.Mode == BrowsePlaybackMode.LiveWall
                        ? $"hoverAudio={audio.HoverAudible} hoverVolume={(audio.HoverAudible ? audio.HoverVolume : 0)}"
                        : $"rotationAudio={audio.RotationAudible} rotationVolume={(audio.RotationAudible ? audio.RotationVolume : 0)}";
                    Logger.Info($"[Browse] started grid={gridSize} channels={session.ChannelCount} dwell={options.DwellSeconds}s mode={options.Mode} preview={(useVideoOutput ? "video-output" : "screenshot")} {audioLog}");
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

        private void OnBrowseTileHoverChanged(int index, bool isHovered)
        {
            if (!_isBrowsing) return;
            if (isHovered) _browseHoverAudio?.SetHoveredSlot(index);
            else _browseHoverAudio?.ClearHoveredSlot(index);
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
            await ExitBrowseAsync(restorePlayback: false, restoreVideoHost: false).ConfigureAwait(true);
            try { VideoHost.Visibility = Visibility.Visible; } catch { }
            try { _shell.PlayerEngine?.SetMute(_browseSavedMuted); } catch { }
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
            try { UpdateMediaInfoPopup(); } catch { }
            var session = _browseSession;
            var cts = _browseCts;
            var task = _browseTask;
            var hoverAudio = _browseHoverAudio;
            _browseSession = null;
            _browseCts = null;
            _browseTask = null;
            _browseHoverAudio = null;
            try { cts?.Cancel(); } catch { }
            try { hoverAudio?.ClearHover(); } catch { }
            try { BrowseGrid.TileClicked -= OnBrowseTileClicked; } catch { }
            try { BrowseGrid.Visibility = Visibility.Collapsed; } catch { }
            try { _overlayManager.SetInteractiveOverlaysSuppressed(false); } catch { }
            if (restoreVideoHost)
            {
                try { VideoHost.Visibility = _browseSavedVideoHostVisibility; } catch { }
            }

            Logger.Info(restorePlayback ? "[Browse] stopped; playback state restored" : "[Browse] stopped for external playback");
            _browseCleanupTask = CleanupBrowseSessionAsync(session, cts, task, hoverAudio);
            try { await _browseCleanupTask.ConfigureAwait(true); } catch { }
            if (restorePlayback)
            {
                // Wait until every preview decoder is gone before giving the main player its audio
                // back, so preview sound and a newly started channel can never overlap.
                try { _shell.PlayerEngine?.SetMute(_browseSavedMuted); } catch { }
                _shell.IsPaused = _browseSavedPaused;
                try { UpdateVideoInfoOverlayVisibility(); } catch { }
            }
        }

        private static async Task CleanupBrowseSessionAsync(
            IBrowseRunSession? session,
            CancellationTokenSource? cts,
            Task? task,
            BrowseHoverAudioController? hoverAudio)
        {
            if (task != null)
            {
                try { await task.ConfigureAwait(false); } catch (Exception ex) { Logger.Debug($"[Browse] worker ended: {ex.Message}"); }
            }
            try { cts?.Dispose(); } catch { }
            try { session?.Dispose(); } catch (Exception ex) { Logger.Debug($"[Browse] dispose: {ex.Message}"); }
            try { hoverAudio?.Dispose(); } catch (Exception ex) { Logger.Debug($"[Browse] hover audio dispose: {ex.Message}"); }
        }

        /// <summary>Closing/tray path: no UI continuation may be awaited while the window is going away.</summary>
        private void StopBrowseBlocking()
        {
            if (_isBrowsing)
            {
                _isBrowsing = false;
                try { UpdateMediaInfoPopup(); } catch { }
                var session = _browseSession;
                var cts = _browseCts;
                var task = _browseTask;
                var hoverAudio = _browseHoverAudio;
                _browseSession = null;
                _browseCts = null;
                _browseTask = null;
                _browseHoverAudio = null;
                try { cts?.Cancel(); } catch { }
                try { hoverAudio?.ClearHover(); } catch { }
                try { BrowseGrid.TileClicked -= OnBrowseTileClicked; } catch { }
                try { BrowseGrid.Visibility = Visibility.Collapsed; } catch { }
                try { _overlayManager.SetInteractiveOverlaysSuppressed(false); } catch { }
                try { VideoHost.Visibility = _browseSavedVideoHostVisibility; } catch { }
                _browseCleanupTask = CleanupBrowseSessionAsync(session, cts, task, hoverAudio);
            }
            try { _browseCleanupTask.Wait(TimeSpan.FromSeconds(3)); } catch { }
            try { _shell.PlayerEngine?.SetMute(_browseSavedMuted); } catch { }
            _shell.IsPaused = _browseSavedPaused;
        }
    }
}
