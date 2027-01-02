using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowPlaybackTickManager
    {
        private readonly MainWindow _window;
        private readonly MainShellViewModel _shell;
        private readonly MainWindowOverlayManager _overlayManager;

        /// <summary>The stream the first-frame clock currently belongs to.</summary>
        private string _playbackUrl = "";
        /// <summary>Archive URL already sent to the post-failure HTTP status probe.</summary>
        private string _lastArchiveFailureProbeUrl = "";

        /// <summary>Sessions already opened for the current archive window (the first request counts as one).</summary>
        private int _archiveAttempts = 1;
        private readonly ProbeRecoveryTracker _probeRecovery = new ProbeRecoveryTracker();

        public MainWindowPlaybackTickManager(MainWindow window, MainShellViewModel shell, MainWindowOverlayManager overlayManager)
        {
            _window = window;
            _shell = shell;
            _overlayManager = overlayManager;
            _shell.PlaybackStallProbeRequested += OnPlaybackStallProbeRequested;
        }

        /// <summary>
        /// Probes the upstream endpoint off the UI thread when playback is stalled and the watchdog asks
        /// for a diagnosis, then reports back on the UI thread so the notice can name the likely cause.
        /// </summary>
        private void OnPlaybackStallProbeRequested(PlaybackStallProbeRequest request)
        {
            _ = Task.Run(async () =>
            {
                UpstreamProbeResult result;
                try
                {
                    result = await UpstreamReachabilityProbe.ProbeAsync(request.Url).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    result = new UpstreamProbeResult(UpstreamProbeOutcome.Inconclusive, "", 0, ex.GetType().Name);
                }

                try
                {
                    var dispatcher = _window.Dispatcher;
                    if (dispatcher == null || dispatcher.HasShutdownStarted) return;
                    dispatcher.BeginInvoke(new Action(() => _shell.ReportUpstreamProbeResult(request.Generation, result)));
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Playback] 回传上游探测结果失败: {ex.GetType().Name}");
                }
            });
        }

        public void Timer_Tick(object? sender, EventArgs e)
        {
            if (_window.PlayerInterop == null) return;
            try
            {
                try
                {
                    var w1 = _window.PlayerInterop.GetInt("width") ?? 0;
                    var h1 = _window.PlayerInterop.GetInt("height") ?? 0;
                    var fps1 = _window.PlayerInterop.GetDouble("estimated-vf-fps") ?? _window.PlayerInterop.GetDouble("fps") ?? 0;

                    // Every new stream restarts the clock. The start time used to be left at default(DateTime),
                    // so the warning below fired on any zap and reported the distance from year 1 (~63.9
                    // billion seconds), and the "first frame" flag stayed set from the previous channel.
                    var url = _shell.CurrentUrl ?? "";
                    if (!string.Equals(url, _playbackUrl, StringComparison.Ordinal))
                    {
                        _playbackUrl = url;
                        _window.FirstFrameLoggedForManager = false;
                        _archiveAttempts = 1;
                        _window.PlayStartTimeForManager = url.Length == 0 ? default : DateTime.Now;
                        if (url.Length > 0)
                        {
                            Logger.Info($"[Playback] 开始加载媒体 channel={_shell.CurrentChannel?.Name ?? ""} mode={_shell.PlaybackMode} endpoint={DescribeEndpoint(url)}");
                        }
                    }

                    if (!_window.FirstFrameLoggedForManager && w1 > 0 && h1 > 0)
                    {
                        var elapsedMs = _window.PlayStartTimeForManager == default
                            ? 0
                            : (DateTime.Now - _window.PlayStartTimeForManager).TotalMilliseconds;
                        Logger.Info($"[Playback] 首帧出现 channel={_shell.CurrentChannel?.Name ?? ""} mode={_shell.PlaybackMode} elapsed={elapsedMs:0}ms");
                        if (AppSettings.Current.Optimizations?.EnableWarmPoolTable == true
                            && elapsedMs > 0 && url.Length > 0)
                        {
                            LibmpvIptvClient.Services.WarmPoolService.RecordFirstFrame(url, elapsedMs, DateTime.UtcNow);
                        }
                        RecordLivePlaybackSuccess(url, elapsedMs);
                        _window.FirstFrameLoggedForManager = true;
                        LogMediaDetails(url);
                    }
                    if (_shell.PlayerEngine != null && w1 > 0 && h1 > 0 && url.Length > 0)
                        ObserveStablePlaybackOrRecoverAudio(url);

                    if (!_window.FirstFrameLoggedForManager && _window.PlayStartTimeForManager != default)
                    {
                        var waited = (DateTime.Now - _window.PlayStartTimeForManager).TotalSeconds;
                        var tieredTimeouts = AppSettings.Current.Optimizations?.EnableTieredTimeouts == true;
                        var limit = PlaybackStartRetryPolicy.WaitSeconds(AppSettings.Current.SourceTimeoutSec);

                        if (PlaybackStartRetryPolicy.ShouldRetryArchive(IsArchivePlayback(), _archiveAttempts, waited, AppSettings.Current.SourceTimeoutSec, tieredTimeouts))
                        {
                            // Ask the relay for the very same window again before calling the stream dead: the
                            // server regularly stays silent for the first session or two and then plays.
                            _archiveAttempts++;
                            Logger.Warn($"[Playback] 归档起播 {waited:0.#}s 未见画面，第 {_archiveAttempts}/{PlaybackStartRetryPolicy.MaxArchiveAttempts} 次请求 URL={url}");
                            // Re-issue the credential for the owner instead of replaying the raw URL.
                            try { _shell.ChannelPlaybackActions.RetryArchivePlayback(); }
                            catch (Exception ex) { Logger.Warn($"[Playback] 归档重试失败: {ex.GetType().Name}: {ex.Message}"); }
                            _window.PlayStartTimeForManager = DateTime.Now;
                        }
                        else if (waited > (tieredTimeouts && IsArchivePlayback()
                                     ? PlaybackStartRetryPolicy.TieredAttemptWaitSeconds(_archiveAttempts)
                                     : limit))
                        {
                            Logger.Warn($"[Playback] 起播超时未见画面 channel={_shell.CurrentChannel?.Name ?? ""} mode={_shell.PlaybackMode} waited={waited:0.#}s timePos={_window.PlayerInterop.GetTimePos() ?? 0:0.##} url={_shell.CurrentUrl}");
                            _window.FirstFrameLoggedForManager = true;
                            if (IsArchivePlayback()) DiagnoseArchiveFailure(url);
                        }
                    }
                }
                catch { }

                var tpos = _window.PlayerInterop.GetTimePos();
                var dur = _window.PlayerInterop.GetDuration();
                // Audio-only streams never report video width/height; advancing time still leaves
                // the opt-in opening cache phase so they are not kept on the 2s overlay forever.
                if (tpos.HasValue && tpos.Value > 0.1)
                    _shell.PlayerEngine?.SetPlaybackPhase(PlaybackPhase.Playing);
                _shell.HandlePlaybackTick(tpos, dur, _window.FirstFrameLoggedForManager);
                _window.RefreshMediaInfoPopupVisibility();
                _window.TickPauseResumeGuard(tpos);
            }
            catch { }
        }

        /// <summary>
        /// Opt-in T-07 diagnostic after an archive start exhausted its retries: probes the HTTP
        /// archive URL once, classifies 409 / 502-redirect-limit evidence and shows a one-shot
        /// specific notice. Normal successful playback sends no extra request; the probe only runs
        /// when EnableArchiveWindowGuard is on and only for failed HTTP/HTTPS archive attempts.
        /// </summary>
        private void DiagnoseArchiveFailure(string url)
        {
            try
            {
                if (AppSettings.Current.Optimizations?.EnableArchiveWindowGuard != true) return;
                if (string.IsNullOrWhiteSpace(url)) return;
                if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
                if (string.Equals(_lastArchiveFailureProbeUrl, url, StringComparison.Ordinal)) return;
                _lastArchiveFailureProbeUrl = url;
                var channel = _shell.CurrentChannel;
                var channelName = channel?.Name ?? "";
                var channelLogo = channel?.Logo ?? "";
                var requestedStart = _shell.ArchiveRequestedStart ?? default;
                var keepTimeshiftMode = _shell.PlaybackMode == PlaybackMode.Timeshift;
                var archiveTag = keepTimeshiftMode ? "[Timeshift]" : "[Replay]";
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var chain = LibmpvIptvClient.Services.HttpArchiveProbe.Describe(url, 2500);
                        var assessment = LibmpvIptvClient.Services.ArchiveFailureClassifier.Classify(chain);
                        Logger.Warn($"{archiveTag} 归档失败状态分类 channel={channelName} kind={assessment.Kind} reason={assessment.Reason} status=[{chain}]");
                        if (assessment.Kind == LibmpvIptvClient.Services.ArchiveFailureKind.SourceUnsupported)
                        {
                            if (channel != null)
                            {
                                LibmpvIptvClient.Services.ArchiveWindowMemory.RecordUnsupported(
                                    _shell.UserDataStore, channel, DateTime.UtcNow);
                            }
                            ShowArchiveFailureNotice(assessment.Kind, url, channelName, channelLogo);
                            return;
                        }
                        if (assessment.Kind != LibmpvIptvClient.Services.ArchiveFailureKind.OutOfRangeOrNoArchive)
                            return;

                        // Decision order: 409 is handled above and generic 502 never refreshes. A 502
                        // redirect-limit failure is an expired-signature candidate only when the same
                        // source has confirmed recent live playback; otherwise it is a source/gateway
                        // failure and must not narrow the learned archive window.
                        var hasRecentPlayable = LibmpvIptvClient.Services.ArchiveSignatureRetry.HasRecentPlayableEvidence(
                            _shell.UserDataStore, channel, DateTime.UtcNow);
                        if (!hasRecentPlayable)
                        {
                            Logger.Info($"{archiveTag} 502 越界证据但同源近期无可播证据，按源/网关故障处理 channel={channelName} reason=no_recent_playable_evidence");
                            return;
                        }

                        var retried = false;
                        if (channel != null && requestedStart != default)
                        {
                            var dispatcher = _window.Dispatcher;
                            if (dispatcher != null && !dispatcher.HasShutdownStarted)
                            {
                                try
                                {
                                    var operation = dispatcher.InvokeAsync(() =>
                                        _shell.ChannelPlaybackActions.TryRefreshArchiveAndRetryAsync(
                                            channel, requestedStart, url, keepTimeshiftMode));
                                    retried = await await operation;
                                }
                                catch (Exception ex)
                                {
                                    Logger.Warn($"{archiveTag} 刷新重试调度失败 channel={channelName}: {ex.GetType().Name}");
                                }
                            }
                        }
                        if (retried) return; // the refreshed attempt sends its own failure diagnosis

                        if (channel != null && requestedStart != default)
                        {
                            var depthHours = Math.Max(0, (DateTime.Now - requestedStart).TotalHours);
                            LibmpvIptvClient.Services.ArchiveWindowMemory.RecordRangeFailure(
                                _shell.UserDataStore, channel, depthHours, DateTime.UtcNow);
                        }
                        ShowArchiveFailureNotice(assessment.Kind, url, channelName, channelLogo);
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn($"{archiveTag} 归档失败状态探测异常 channel={channelName}: {ex.GetType().Name}");
                    }
                });
            }
            catch { }
        }

        /// <summary>Shows the one-shot localized archive failure notice when the failed URL is still current.</summary>
        private void ShowArchiveFailureNotice(
            LibmpvIptvClient.Services.ArchiveFailureKind kind, string expectedUrl, string channelName, string channelLogo)
        {
            try
            {
                var dispatcher = _window.Dispatcher;
                if (dispatcher == null || dispatcher.HasShutdownStarted) return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!string.Equals(_shell.CurrentUrl ?? "", expectedUrl, StringComparison.Ordinal)) return;
                        var unsupported = kind == LibmpvIptvClient.Services.ArchiveFailureKind.SourceUnsupported;
                        var key = unsupported ? "UI_Replay_Error_SourceUnsupported" : "UI_Replay_Error_OutOfRangeOrNoArchive";
                        var fallback = unsupported ? "当前源不支持回看" : "该时间点超出可回看范围或没有存档";
                        var message = LibmpvIptvClient.Helpers.ResxLocalizer.Get(key, fallback);
                        LibmpvIptvClient.Services.ToastService.ShowSimple(
                            LibmpvIptvClient.Services.ToastKind.Error,
                            channelName,
                            message,
                            channelLogo,
                            5000);
                    }
                    catch { }
                }));
            }
            catch { }
        }

        /// <summary>
        /// Opt-in CAP-HEALTH: records a real live-playback success (with first-frame latency) for
        /// the channel's current source. Archive/VOD URLs and non-matching sources are ignored.
        /// </summary>
        private void RecordLivePlaybackSuccess(string url, double elapsedMs)
        {
            if (AppSettings.Current.Optimizations?.EnableSourceHealthMemory != true) return;
            var channel = _shell.CurrentChannel;
            var liveSourceUrl = ResolveLiveSourceUrl(url);
            if (channel == null || liveSourceUrl == null) return;
            try
            {
                LibmpvIptvClient.Services.PlaybackHealthMemory.RecordSuccess(
                    _shell.UserDataStore,
                    UserDataStore.ComputeChannelKey(channel),
                    liveSourceUrl,
                    elapsedMs > 0 ? elapsedMs : (double?)null,
                    DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Source] 记录直播健康成功失败: {ex.GetType().Name}");
            }
        }

        /// <summary>
        /// Returns the raw source url when the current live playback really belongs to the
        /// channel's current source; null for archive/VOD or mismatched urls.
        /// </summary>
        private string? ResolveLiveSourceUrl(string url)
        {
            if (_shell.PlaybackMode != PlaybackMode.Live) return null;
            var channel = _shell.CurrentChannel;
            if (channel?.Tag is not Source source || string.IsNullOrWhiteSpace(source.Url)) return null;
            try
            {
                var current = _shell.SourceLoader.SanitizeUrl(source.Url);
                if (string.IsNullOrWhiteSpace(current) ||
                    !string.Equals(current, url, StringComparison.OrdinalIgnoreCase)) return null;
                return source.Url;
            }
            catch { return null; }
        }

        /// <summary>
        /// First video frame: leave the opt-in opening cache phase and, when CAP-PROBE is enabled,
        /// check whether the track list has audio. A missing track triggers at most one stable-probe
        /// and one safe-probe reload for the same URL; unknown track state never triggers a reload.
        /// </summary>
        private void ObserveStablePlaybackOrRecoverAudio(string url)
        {
            try
            {
                var engine = _shell.PlayerEngine;
                if (engine == null) return;
                engine.SetPlaybackPhase(PlaybackPhase.Playing);

                var enabled = AppSettings.Current.Optimizations?.EnableProbeRecovery == true;
                var eligible = _shell.PlaybackMode == PlaybackMode.Live || IsArchivePlayback();
                if (!enabled || !eligible || string.IsNullOrWhiteSpace(url))
                {
                    _probeRecovery.Reset();
                    return;
                }
                if (_probeRecovery.IsFinishedFor(url)) return;

                var audio = PlaybackTrackInspection.HasAudioTrack(engine);
                var nowUtc = DateTime.UtcNow;
                var liveSourceUrl = ResolveLiveSourceUrl(url);
                var stableWasIssued = _probeRecovery.HasIssuedStableRecovery(url);
                if (audio == true && stableWasIssued && liveSourceUrl != null)
                {
                    // The remembered stable tier actually produced audio: record the success so
                    // the next start for this channel + source can skip the silent fast tier.
                    PlaybackProbeMemory.RecordStableOutcome(
                        _shell.UserDataStore,
                        UserDataStore.ComputeChannelKey(_shell.CurrentChannel!),
                        liveSourceUrl,
                        success: true,
                        nowUtc);
                }

                var action = _probeRecovery.Observe(url, hasVideoFrame: true, hasAudioTrack: audio, nowUtc);
                if (action != ProbeRecoveryAction.None && liveSourceUrl != null)
                {
                    var channelKey = UserDataStore.ComputeChannelKey(_shell.CurrentChannel!);
                    if (action == ProbeRecoveryAction.Stable)
                        PlaybackProbeMemory.RecordSilentStart(_shell.UserDataStore, channelKey, liveSourceUrl, nowUtc);
                    else if (action == ProbeRecoveryAction.Safe)
                        PlaybackProbeMemory.RecordStableOutcome(_shell.UserDataStore, channelKey, liveSourceUrl, success: false, nowUtc);
                }
                if (action == ProbeRecoveryAction.None) return;

                var stable = action == ProbeRecoveryAction.Stable;
                var probeSize = stable ? ProbeRecoveryBudgets.StableProbeSize : ProbeRecoveryBudgets.SafeProbeSize;
                var analyze = stable ? ProbeRecoveryBudgets.StableAnalyzeDuration : ProbeRecoveryBudgets.SafeAnalyzeDuration;
                Logger.Warn($"[Probe] 首帧无音轨，使用{(stable ? "稳定" : "安全")}探测档重开一次 probe={probeSize} analyze={analyze} URL={url}");
                if (!_shell.ChannelPlaybackActions.RetryPlaybackWithProbe(probeSize, analyze))
                {
                    _probeRecovery.MarkDone();
                    Logger.Warn("[Probe] 当前会话不支持自动重开，已保持安全档状态");
                }
            }
            catch (Exception ex)
            {
                _probeRecovery.MarkDone();
                Logger.Warn($"[Probe] 无声恢复检查失败: {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>True while an archive window (replay or timeshift) is what the player was asked to open.</summary>
        private bool IsArchivePlayback()
            => _shell.PlaybackMode == PlaybackMode.Replay || _shell.PlaybackMode == PlaybackMode.Timeshift;

        private static string DescribeEndpoint(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            if (!UpstreamReachabilityProbe.TryGetEndpoint(url, out var host, out var port, out var scheme))
                return "(invalid-url)";
            return port > 0 ? $"{scheme}://{host}:{port}" : $"{scheme}://{host}";
        }

        /// <summary>
        /// Logs the first-frame video/audio details of the stream that just loaded. Runs once per load so
        /// the log shows the actual codecs, resolution, frame rate and bitrates instead of only "首帧出现".
        /// </summary>
        private void LogMediaDetails(string url)
        {
            try
            {
                var engine = _shell.PlayerEngine;
                if (engine == null) return;
                var snapshot = PlaybackMediaDetails.Capture(engine, engine.GetDuration());
                var summary = PlaybackMediaDetails.FormatSummary(snapshot);
                var channel = _shell.CurrentChannel?.Name ?? _shell.PlaybackInfoTitle ?? "";
                var program = _shell.CurrentPlayingProgram?.Title ?? "";
                Logger.Info($"[Player] 首次加载频道详情 channel={channel} program={program} mode={_shell.PlaybackMode} endpoint={DescribeEndpoint(url)} | {summary}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 记录媒体详情失败: {ex.GetType().Name}: {ex.Message}");
            }
        }

        public void OnTick(object? sender, EventArgs e)
        {
            if (_shell.IsTimeshiftActive)
            {
                try
                {
                    if (AppSettings.Current.Epg.StrictMatchByPlaybackTime && _window.EpgPanel.Visibility == Visibility.Visible && _shell.CurrentChannel != null)
                    {
                        var t = _shell.GetPlaybackLocalTime();
                        if (t.HasValue)
                        {
                            var suppress = _window.EpgManagerForManager?.IsAutoScrollSuppressed ?? false;
                            var seekedForUi = _shell.ConsumeTimeshiftSeekedForUi();
                            var allowAutoScroll = !suppress && seekedForUi;
                            var forceScroll = allowAutoScroll;
                            _window.EpgManagerForManager?.RefreshEpgListWithFocus(_shell.CurrentChannel, t.Value, forceScroll, allowAutoScroll);
                        }
                    }
                }
                catch { }
                return;
            }
            if (_window.PlayerInterop == null) return;
            var player = _shell.PlayerEngine;
            if (player == null) return;
            var tpos = player.GetTimePos();
            if (tpos.HasValue && tpos.Value > 0) _shell.ChannelPlaybackActions.CheckPlaybackStarted(tpos.Value);

            try
            {
                if (_shell.PlaybackMode == PlaybackMode.Live &&
                    _shell.CurrentPlayingProgram != null &&
                    AppSettings.Current.Epg.StrictMatchByPlaybackTime &&
                    _window.EpgPanel.Visibility == Visibility.Visible &&
                    _shell.CurrentChannel != null)
                {
                    var tt = _shell.GetPlaybackLocalTime();
                    if (tt.HasValue)
                    {
                        var suppress = _window.EpgManagerForManager?.IsAutoScrollSuppressed ?? false;
                        if (!suppress)
                        {
                            _window.EpgManagerForManager?.RefreshEpgListWithFocus(_shell.CurrentChannel, tt.Value, false, true);
                        }
                    }
                }
            }
            catch { }

            try
            {
                _shell.MediaInfo.Update(player);
                if (_overlayManager.OverlayWpf != null)
                {
                    _overlayManager.OverlayWpf.SetInfo(_shell.MediaInfo.InfoText);
                    _overlayManager.OverlayWpf.SetTags(_shell.MediaInfo.Tags.ToList());
                }
            }
            catch { }
        }
    }
}
