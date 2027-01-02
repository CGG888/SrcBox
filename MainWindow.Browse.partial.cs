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
                Logger.Info("[Browse] 已在浏览模式，按钮将退出浏览 action=exit source=open");
                _ = ExitBrowseAsync();
                return;
            }

            var groups = _shell.ChannelGroups.Select(g => g.Name).ToList();
            var dialog = new BrowseModeDialog(AppSettings.Current, groups) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                Logger.Debug("[Browse] 模式选择已取消 action=open");
                return;
            }
            int gridSize = dialog.SelectedGridSize == 6 ? 6 : 9;
            Logger.Info($"[Browse] 模式选择 grid={gridSize} scope='{dialog.SelectedScopeGroup}' groups={groups.Count} action=open");
            _ = StartBrowseAsync(gridSize, dialog.SelectedScopeGroup);
        }

        private List<Channel> ResolveBrowseChannels(string? scopeGroup)
        {
            var group = (scopeGroup ?? "").Trim();
            // Browse follows the channel list the user sees: duplicate playlist entries with the same
            // channel name are one channel with multiple sources, never several browse stops.
            var listed = _shell.ChannelListActions.BuildChannelFilterResult(
                _shell.Channels, "", group.Length > 0 ? group : null).Channels;
            if (listed.Count > 0)
            {
                var grouped = listed.Where(c => c != null).ToList();
                Logger.Debug($"[Browse] 解析浏览频道 group='{group}' count={grouped.Count} scope=group");
                return grouped;
            }
            if (group.Length > 0)
            {
                Logger.Warn($"[Browse] 浏览分组为空或不存在，回退到全部频道 group='{group}' action=fallback");
            }
            var all = _shell.ChannelListActions.BuildChannelFilterResult(_shell.Channels, "", null)
                .Channels.Where(c => c != null).ToList();
            Logger.Debug($"[Browse] 解析浏览频道 group='{group}' count={all.Count} scope=all");
            return all;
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
                if (_isBrowsing)
                {
                    Logger.Debug("[Browse] 启动请求忽略 reason=already-browsing");
                    return;
                }

                var snapshot = presetChannels?.Where(c => c != null).ToList() ?? ResolveBrowseChannels(scopeGroup);
                Logger.Debug($"[Browse] 准备浏览快照 channels={snapshot.Count} preset={presetChannels != null} group='{scopeGroup ?? ""}'");
                if (snapshot.Count == 0)
                {
                    Logger.Warn($"[Browse] 没有可浏览的频道 action=start outcome=aborted group='{scopeGroup ?? ""}'");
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
                Logger.Debug($"[Browse] 启动参数 mode={options.Mode} grid={gridSize} dwell={options.DwellSeconds}s channels={snapshot.Count} rotationAudio={audio.RotationAudible} rotationVolume={(audio.RotationAudible ? audio.RotationVolume : 0)} hoverAudio={options.Mode == BrowsePlaybackMode.LiveWall && audio.HoverAudible} hoverVolume={(options.Mode == BrowsePlaybackMode.LiveWall && audio.HoverAudible ? audio.HoverVolume : 0)} fallback={options.FallbackNotice} legacyPreview={options.LegacyPreview}");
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
                                if (!ReferenceEquals(_browseSession, videoSession) || !_isBrowsing)
                                {
                                    Logger.Debug("[Browse] 忽略过期的视频预览回退请求 reason=session-changed");
                                    return;
                                }
                                int fallbackGrid = _browseGridSize;
                                int fallbackDwell = _browseDwellSeconds;
                                Logger.Warn($"[Browse] 所有视频预览格均失败，回退缩略图预览 grid={fallbackGrid} channels={snapshot.Count} action=fallback");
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
                                    if (!ReferenceEquals(_browseSession, session) || !_isBrowsing)
                                    {
                                        Logger.Debug("[Browse] 忽略过期的实时墙回退请求 reason=session-changed");
                                        return;
                                    }
                                    Logger.Warn($"[Browse] 实时墙预览不可用，回退缩略图轮转 grid={_browseGridSize} channels={snapshot.Count} action=fallback");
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
                    Logger.Info($"[Browse] 已进入浏览模式 grid={gridSize} channels={session.ChannelCount} dwell={options.DwellSeconds}s mode={options.Mode} preview={(useVideoOutput ? "video-output" : "screenshot")} {audioLog}");
                }
                catch
                {
                    await ExitBrowseAsync(restorePlayback: true).ConfigureAwait(true);
                    throw;
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[Browse] 启动浏览失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }

        /// <summary>Signs a channel URL at load time so protected gateways can rotate their token.</summary>
        private static string? ResolveBrowseUrl(Channel channel)
        {
            try
            {
                var raw = channel?.Sources?.FirstOrDefault()?.Url;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    Logger.Debug($"[Browse] 频道没有可用播放地址 channel='{channel?.Name}' action=resolve outcome=empty");
                    return null;
                }
                var withExtra = UrlQueryHelper.AppendQuery(raw, AppSettings.Current?.HttpHeaders?.ExtraPlaybackQuery);
                var resolved = GatewayPlaybackPolicy.ResolveForChannel(channel, withExtra);
                if (resolved.IsBlocked || string.IsNullOrWhiteSpace(resolved.Url))
                {
                    Logger.Debug($"[Browse] 播放地址不可用 channel='{channel?.Name}' url={raw} action=resolve outcome=blocked");
                    return null;
                }
                return resolved.Url;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Browse] 解析播放地址异常 channel='{channel?.Name}' error={ex.GetType().Name} message={ex.Message}");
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
            if (channel == null)
            {
                Logger.Debug($"[Browse] 点击的格子没有频道 slot={index + 1} action=ignored");
                return;
            }
            try
            {
                await ExitBrowseAsync(restorePlayback: true).ConfigureAwait(true);
                if (_isBrowsing) return;
                Logger.Info($"[Browse] 选择频道播放 slot={index + 1} channel='{channel.Name}'");
                _shell.ChannelPlaybackActions.PlayChannel(channel);
            }
            catch (Exception ex)
            {
                Logger.Error($"[Browse] 选择频道播放失败 slot={index + 1} channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}");
            }
        }

        private void OnBrowseExternalPlaybackStarting(Channel channel)
        {
            if (!_isBrowsing) return;
            Logger.Info($"[Browse] 外部播放开始，退出浏览 channel='{channel?.Name}' action=exit");
            _ = ExitForExternalPlaybackAsync();
        }

        private async Task ExitForExternalPlaybackAsync()
        {
            if (!_isBrowsing) return;
            await ExitBrowseAsync(restorePlayback: false, restoreVideoHost: false).ConfigureAwait(true);
            try { VideoHost.Visibility = Visibility.Visible; } catch { }
            try { _shell.PlayerEngine?.SetMute(_browseSavedMuted); } catch { }
            if (_shell.IsPaused) _shell.IsPaused = false;
            Logger.Debug($"[Browse] 外部播放已接管，恢复视频区域与主播放器状态 paused={_shell.IsPaused} muted={_browseSavedMuted}");
        }

        private void OnBrowseChannelListChanged()
        {
            if (!_isBrowsing) return;
            Logger.Info("[Browse] 频道列表已变化，退出浏览 mode=channel-list-changed");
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
                Logger.Debug("[Browse] 退出请求忽略 reason=not-browsing");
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

            Logger.Info(restorePlayback ? "[Browse] 已退出浏览 mode=restore-playback" : "[Browse] 已退出浏览 mode=external-playback");
            _browseCleanupTask = CleanupBrowseSessionAsync(session, cts, task, hoverAudio);
            try { await _browseCleanupTask.ConfigureAwait(true); } catch { }
            if (restorePlayback)
            {
                // Wait until every preview decoder is gone before giving the main player its audio
                // back, so preview sound and a newly started channel can never overlap.
                try { _shell.PlayerEngine?.SetMute(_browseSavedMuted); } catch { }
                _shell.IsPaused = _browseSavedPaused;
                try { UpdateVideoInfoOverlayVisibility(); } catch { }
                Logger.Debug($"[Browse] 播放状态已恢复 paused={_browseSavedPaused} muted={_browseSavedMuted}");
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
                try { await task.ConfigureAwait(false); } catch (Exception ex) { Logger.Debug($"[Browse] 浏览工作线程结束 error={ex.GetType().Name} message={ex.Message}"); }
            }
            try { cts?.Dispose(); } catch { }
            try { session?.Dispose(); } catch (Exception ex) { Logger.Debug($"[Browse] 释放浏览会话异常 error={ex.GetType().Name} message={ex.Message}"); }
            try { hoverAudio?.Dispose(); } catch (Exception ex) { Logger.Debug($"[Browse] 释放悬停音频异常 error={ex.GetType().Name} message={ex.Message}"); }
            Logger.Debug("[Browse] 浏览会话清理完成");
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
                Logger.Info("[Browse] 浏览已强制停止 action=stop-blocking reason=window-closing");
            }
            try { _browseCleanupTask.Wait(TimeSpan.FromSeconds(3)); } catch { }
            try { _shell.PlayerEngine?.SetMute(_browseSavedMuted); } catch { }
            _shell.IsPaused = _browseSavedPaused;
            Logger.Debug($"[Browse] 关闭流程已恢复主播放器状态 paused={_browseSavedPaused} muted={_browseSavedMuted}");
        }
    }
}
