using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using LibmpvIptvClient.Services.Vod;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow
{
    public class MainWindowChannelPlaybackActionsViewModel : ViewModelBase
    {
        private readonly MainShellViewModel _shell;
        private readonly DispatcherTimer _sourceTimeoutTimer;
        // True after one failed degrade attempt while the channel probe was still running;
        // allows a single delayed retry so freshly probed fallbacks can be picked up.
        private bool _degradeRetried;
        /// <summary>Set while an explicit probe override is being applied so remembered tiers never replace it.</summary>
        private bool _skipRememberedProbeTier;
        /// <summary>One-shot: the next live load is a probe recovery retry and must not start new prefetching.</summary>
        private bool _suppressPrefetchOnce;
        /// <summary>Opt-in T-07 one-shot guard: the current archive request already refreshed the playlist and retried.</summary>
        private bool _archiveSignatureRetried;
        /// <summary>Opt-in S2-11 confirmed archive request cache (same channel/source/start minute within 5 minutes).</summary>
        private readonly LibmpvIptvClient.Services.ArchiveRequestDedup _archiveRequestDedup = new();
        /// <summary>Key of the archive request waiting for first playback confirmation.</summary>
        private string _pendingArchiveRequestKey = "";
        /// <summary>Channel/start of the archive request waiting for playback confirmation (window learning).</summary>
        private Channel? _pendingArchiveChannel;
        private DateTime _pendingArchiveStart;
        // True after the one-shot rebuild retry for a single-source (multicast) channel, so a dead
        // stream is not reloaded forever (issue #50). Reset on every user/auto channel switch.
        private bool _singleSourceRetryDone;

        // ---- Fast zap (方案 A: playlist prefetch + debounce) ----
        // Collapse burst key presses while a zap is still loading; the latest intent is
        // applied once the current zap actually shows its first frame.
        private Channel? _queuedZap;
        private DateTime _queuedZapAt;
        private DateTime _lastZapAt = DateTime.MinValue;
        // URL of the neighbor to prefetch once the current zap shows its first frame.
        private string? _pendingAnchorUrl;
        private const double ZapCoalesceMs = 400;      // burst key presses within this window collapse into one queue slot
        private const double ZapQueueExpiryMs = 2000;  // a queued zap older than this is discarded (user moved on)
        private const double ZapMinApplyGapMs = 350;   // minimum gap between two actually-applied zaps
        // Auto-release the neighbor prefetch after this idle time so we do not hold a
        // second ONU/modem stream line forever (zap fast-path stays for bursts only).
        private const double ZapAnchorHoldMs = 15000;
        private readonly DispatcherTimer _anchorReleaseTimer;
        // One-shot verification after a playlist-next fast zap: if mpv did not actually move
        // to the target entry we fall back to a direct load instead of waiting 5s for the
        // source timeout.
        private const double ZapVerifyMs = 700;
        private readonly DispatcherTimer _zapVerifyTimer;
        private Channel? _zapVerifyChannel;
        private string? _zapVerifyUrl;
        private long? _zapVerifyPosBefore;
        private bool _zapVerifyActive;
        // ---- /Fast zap ----

        public event Action? RequestEpgRefresh;
        public event Action? RequestHistoryRefresh;
        public event Action<Channel, DateTime?>? RequestEpgReload;
        public event Action? RequestVideoShow;
        /// <summary>Raised right after the channel becomes current (before the stream is loaded) so the
        /// window can restore that channel's own playback preferences, such as the picture ratio.</summary>
        public event Action<Channel>? PlaybackStarting;

        public MainWindowChannelPlaybackActionsViewModel(MainShellViewModel shell)
        {
            _shell = shell;
            _sourceTimeoutTimer = new DispatcherTimer();
            _sourceTimeoutTimer.Tick += OnSourceTimeout;
            _anchorReleaseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ZapAnchorHoldMs) };
            _anchorReleaseTimer.Tick += (_, _) =>
            {
                _anchorReleaseTimer.Stop();
                try { _shell.PlayerEngine?.AnchorPrefetch(null); } catch { }
            };
            _zapVerifyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ZapVerifyMs) };
            _zapVerifyTimer.Tick += OnZapVerifyTick;
        }

        /// <summary>Set while the live reconnect loop owns the reload: the startup timeout must not
        /// auto-degrade to another source behind the reconnect wait.</summary>
        public bool SuppressAutoDegrade { get; set; }

        public void PlayChannel(Channel ch, IEnumerable<EpgProgram>? epgItems = null, bool viaZap = false, bool reconnecting = false)
        {
            if (_shell.PlayerEngine == null || ch == null || _shell.UserDataStore == null) return;

            var startReason = reconnecting ? "reconnect"
                : viaZap ? "fast-zap"
                : ReferenceEquals(ch, _shell.CurrentChannel) ? "auto-retry" : "user-switch";
            var suppressPrefetchOnce = _suppressPrefetchOnce;
            _suppressPrefetchOnce = false;
            _pendingArchiveRequestKey = "";
            _pendingArchiveChannel = null;
            _pendingArchiveStart = default;
            _archiveSignatureRetried = false;
            _shell.ArchiveRequestedStart = null;
            _shell.PlayerEngine.SetPlaybackBufferMode(PlaybackBufferMode.Live);

            // Restore the stream variant the user picked for this channel before (the call itself skips
            // the channel that is already playing, so an automatic degrade is never undone here).
            _shell.ApplyRememberedChannelSource(ch);

            var entrySource = ch.Tag as Source;
            var entrySourceCount = ch.Sources?.Count ?? 0;
            if (entrySource != null && entrySourceCount == 0) entrySourceCount = 1;
            var entrySourceIndex = entrySource != null && ch.Sources != null ? ch.Sources.IndexOf(entrySource) + 1 : (entrySource != null ? 1 : 0);
            var entryRoute = "unknown";
            try
            {
                var entryUrl = entrySource != null ? _shell.SourceLoader.SanitizeUrl(entrySource.Url) : "";
                if (!string.IsNullOrWhiteSpace(entryUrl))
                    entryRoute = LibmpvIptvClient.Services.StreamRouteClassifier.Classify(entryUrl).Kind.ToString();
            }
            catch { }
            Logger.Debug($"[Live] 准备直播播放 reason={startReason} channel={ch.Name} channelId={ch.Id} source={entrySourceIndex}/{entrySourceCount} mode=Live route={entryRoute} viaZap={viaZap} reconnecting={reconnecting}");
            var playSw = System.Diagnostics.Stopwatch.StartNew();

            // A non-zap switch (click / history / web-remote / auto-degrade / resume) cancels
            // any pending fast-zap intent and its prefetch anchor. Any play restarts the
            // anchor auto-release window (a new anchor is (re)armed when the first frame shows).
            _anchorReleaseTimer.Stop();
            _zapVerifyTimer.Stop();
            _zapVerifyActive = false;
            if (!viaZap)
            {
                _queuedZap = null;
                _pendingAnchorUrl = null;
            }

            try
            {
                _shell.PlayerEngine.EnsureReadyForLoad();
                _shell.ClearRecordingPlayingIndicator();
                if (_shell.IsTimeshiftActive) _shell.IsTimeshiftActive = false;

                var syncResult = _shell.ChannelPlaybackSyncActions.SyncChannelPlaybackAndEpg(
                    _shell.Channels,
                    ch,
                    _shell.CurrentPlayingProgram,
                    epgItems,
                    _shell.EpgSelectionSyncActions.ClearPlaying);
                _shell.CurrentPlayingProgram = syncResult.CurrentPlayingProgram;
                
                if (syncResult.ShouldRefreshEpg)
                {
                    RequestEpgRefresh?.Invoke();
                }
            }
            catch { }

            if (ch.Tag is Source src)
            {
                _shell.IsPaused = false;
                var url = _shell.SourceLoader.SanitizeUrl(src.Url);
                // Fail closed before touching playback state: a protected gateway source is only
                // playable with its owner's usable credential for the bound origin.
                var preflight = GatewayPlaybackPolicy.ResolveForChannel(ch, ApplyExtraPlaybackQuery(url));
                if (preflight.IsBlocked)
                {
                    Logger.Warn($"[Live] 播放被拦截 reason=protected_gateway_credential channel={ch.Name} channelId={ch.Id} stage=preflight");
                    return;
                }

                if (!suppressPrefetchOnce)
                {
                    try
                    {
                        var neighbors = new List<string> { url };
                        if (_shell.CurrentSources != null && _shell.CurrentSources.Count > 0)
                        {
                            foreach (var s in _shell.CurrentSources)
                                if (!string.IsNullOrWhiteSpace(s?.Url)) neighbors.Add(s.Url);
                        }
                        DnsPrefetcher.PrefetchForUrls(neighbors);
                        // Unauthenticated HTTP HEAD must never touch a protected gateway origin.
                        if (!GatewayPlaybackPolicy.IsProtectedChannel(ch))
                            ConnectionPreheater.PreheatForUrls(neighbors);
                    }
                    catch { }
                }

                string streamType = "Unicast";
                if (_shell.SourceLoader.IsMulticast(url)) streamType = "Multicast";
                else if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) streamType = "LocalFile";
                else if (src.Name.Contains("组播")) streamType = "Multicast(Proxy)";
                else if (src.Name.Contains("单播")) streamType = "Unicast(Proxy)";

                Logger.Info($"[Live] 开始播放 channel={ch.Name} channelId={ch.Id} type={streamType} source={entrySourceIndex}/{entrySourceCount} reason={startReason} mode=Live route={entryRoute} viaZap={viaZap} reconnecting={reconnecting} url={url}");
                try
                {
                    // Read-only CAP-SRC-ROUTE observation: never changes the legacy IsMulticast/FCC/UDP routing.
                    var route = LibmpvIptvClient.Services.StreamRouteClassifier.Classify(url);
                    Logger.Debug(
                        $"[Live] 直播路由 channel={ch.Name} kind={route.Kind} protocol={route.Protocol} multicastAddr={route.IsMulticastAddress} legacyMulticast={streamType == "Multicast"} reason={route.Reason}");
                }
                catch { }

                try
                {
                    // Cache budget, cache-pause and readahead are resolved per playback mode by
                    // PlaybackCacheProfiles inside the player load. Only live-specific flags belong here.
                    _shell.PlayerEngine.SetPropertyString("force-seekable", "yes");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Live] 设置 mpv 属性失败 channel={ch.Name} property=force-seekable: {ex.Message}");
                }

                _shell.CurrentChannel = ch;
                try { PlaybackStarting?.Invoke(ch); } catch { }
                _shell.ArchiveWindowEnd = null;   // live playback has no archive window behind the meter
                _shell.CurrentSources = _shell.SourceLoader.BuildSourcesForChannel(ch, _shell.Channels);
                _shell.CurrentUrl = url;

                _sourceTimeoutTimer.Stop();
                _degradeRetried = false;
                _singleSourceRetryDone = false;
                if (reconnecting)
                {
                    Logger.Debug($"[Live] 重连重新加载 channel={ch.Name} channelId={ch.Id} source={entrySourceIndex}/{entrySourceCount} attempt={_shell.LiveReconnect.Attempts} wait={_shell.LiveReconnect.WaitSeconds}s holding={_shell.IsLiveReconnectHolding}");
                }
                // The reconnect loop owns its own attempt deadline; a reconnect reload must not arm
                // the startup-timeout auto-degrade behind it (nor while the reconnect wait is active).
                if (!reconnecting && !SuppressAutoDegrade && !_shell.IsLiveReconnectHolding)
                {
                    _sourceTimeoutTimer.Interval = TimeSpan.FromSeconds(Math.Max(1, AppSettings.Current.SourceTimeoutSec));
                    _sourceTimeoutTimer.Start();
                }

                // Never append neighbour channels while reloading for a reconnect: the reload must
                // contain only the original channel so mpv cannot advance to another channel.
                var isMulticastWithFcc = !reconnecting
                    && !suppressPrefetchOnce
                    && AppSettings.Current.FccPrefetchCount > 0
                    && _shell.SourceLoader.IsMulticast(url);
                if (viaZap)
                {
                    var resolved = GatewayPlaybackPolicy.ResolveForChannel(ch, url);
                    if (resolved.IsBlocked) { AbortBlockedPlayback(ch); return; }
                    var playbackUrl = resolved.Url;
                    // Fast zap: if the target is exactly the neighbor mpv already prefetched,
                    // switch through the playlist (near-instant, no network wait).
                    bool zapHit = _shell.PlayerEngine.SwitchToPrefetchedNext(playbackUrl);
                    if (!zapHit)
                    {
                        Logger.Debug($"[Live] fast-zap 未命中预取，回退直接加载 channel={ch.Name} path={(isMulticastWithFcc ? "fcc" : "direct")}");
                        if (isMulticastWithFcc)
                        {
                            ApplyRememberedProbeTier(ch);
                            _shell.PlayerEngine.LoadWithPrefetch(playbackUrl, BuildFccNeighborUrls(ch));
                        }
                        else
                        {
                            resolved = GatewayPlaybackPolicy.ResolveForChannel(ch, ApplyExtraPlaybackQuery(url));
                            if (resolved.IsBlocked) { AbortBlockedPlayback(ch); return; }
                            ApplyRememberedProbeTier(ch);
                            _shell.PlayerEngine.Play(resolved.Url);
                        }
                    }
                    else
                    {
                        Logger.Debug($"[Live] fast-zap 命中预取直接切换 channel={ch.Name} url={url}");
                        // Arm a one-shot verification: playlist-next could silently fail, and
                        // we do not want to wait for the 5s source timeout in that case.
                        _zapVerifyChannel = ch;
                        _zapVerifyUrl = playbackUrl;
                        _zapVerifyPosBefore = _shell.PlayerEngine.GetPropertyLong("playlist-pos");
                        _zapVerifyActive = true;
                        _zapVerifyTimer.Stop();
                        _zapVerifyTimer.Start();
                    }
                    // Prefetch the NEXT neighbor once this channel actually shows a picture.
                    _pendingAnchorUrl = ResolveZapAnchorUrl(ch);
                }
                else if (isMulticastWithFcc)
                {
                    var resolved = GatewayPlaybackPolicy.ResolveForChannel(ch, url);
                    if (resolved.IsBlocked) { AbortBlockedPlayback(ch); return; }
                    ApplyRememberedProbeTier(ch);
                    _shell.PlayerEngine.LoadWithPrefetch(resolved.Url, BuildFccNeighborUrls(ch));
                }
                else
                {
                    var resolved = GatewayPlaybackPolicy.ResolveForChannel(ch, ApplyExtraPlaybackQuery(url));
                    if (resolved.IsBlocked) { AbortBlockedPlayback(ch); return; }
                    ApplyRememberedProbeTier(ch);
                    _shell.PlayerEngine.Play(resolved.Url);
                }

                // Channel-scoped health probe (NO full-list scan): only the playing channel's
                // own sources are checked, in the background with a small delay so mpv startup
                // is never contended (respects EnableSourceHealthScan + 1~100 concurrency).
                if (!reconnecting)
                {
                    try { LibmpvIptvClient.Services.SourceHealthService.Instance.ProbeChannelSourcesAsync(ch, _shell.UserDataStore); } catch { }
                }

                if (!reconnecting)
                {
                    try
                    {
                        var key = UserDataStore.ComputeKey(ch, url);
                        _shell.UserDataStore.AddOrUpdateHistory(new HistoryItem
                        {
                            Key = key,
                            Name = ch.Name,
                            Logo = ch.Logo,
                            Group = ch.Group,
                            SourceUrl = url,
                            PlayType = "live"
                        });
                        RequestHistoryRefresh?.Invoke();
                    }
                    catch { }
                }

                try
                {
                    Logger.Debug($"[Live] 请求显示视频画面 channel={ch.Name} mode=Live");
                    RequestVideoShow?.Invoke();
                    _shell.DispatchPlaybackEvent(new StartLivePlayback(
                        ch.TvgId ?? ch.Id ?? ch.Name ?? "",
                        _shell.CurrentPlayingProgram,
                        url));
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Live] 请求显示视频画面失败 channel={ch.Name}: {ex.Message}");
                }

                RequestEpgReload?.Invoke(ch, null);
                Logger.Debug($"[Live] 起播指令完成 channel={ch.Name} reason={startReason} elapsed={playSw.ElapsedMilliseconds}ms");
            }
            else
            {
                Logger.Warn($"[Live] PlayChannel 跳过 channel={ch.Name} channelId={ch.Id} reason=tag_not_source tagType={(ch.Tag == null ? "null" : ch.Tag.GetType().Name)}");
            }
        }

        private void OnSourceTimeout(object? sender, EventArgs e)
        {
            _sourceTimeoutTimer.Stop();
            if (SuppressAutoDegrade || _shell.IsLiveReconnectHolding)
            {
                Logger.Debug($"[Source] 直播重连等待中，暂不自动换源 channel={_shell.CurrentChannel?.Name ?? ""} holding={_shell.IsLiveReconnectHolding}");
                return;
            }
            if (_shell.PlayerEngine == null || _shell.CurrentChannel == null || _shell.CurrentSources == null) return;

            var t = _shell.PlayerEngine.GetTimePos();
            if (t.HasValue && t.Value > 0) return;

            // Opt-in CAP-HEALTH: no picture before the source timeout is a real playback failure.
            RecordCurrentSourcePlaybackFailure("startup_timeout", steady: false);

            // Issue #50: a channel with a single source (typically a udp multicast group) used to be
            // dropped silently here. Reload once instead: the first attempt can fail while the socket
            // of the previously tuned group on a shared port (5140) is still draining.
            if (_shell.CurrentSources.Count <= 1)
            {
                RetrySingleSourceOnce();
                return;
            }

            var currentUrl = _shell.SourceLoader.SanitizeUrl(_shell.CurrentChannel.Tag is Source src ? src.Url : "");

            var sources = _shell.CurrentSources;
            var priorIndex = sources.IndexOf(_shell.CurrentChannel.Tag ?? sources[0]);
            // Log all source health statuses
            var healthSummary = string.Join("; ", sources
                .Select(s => $"{s.Name ?? ShortenUrl(s.Url)}(healthy={s.IsHealthy},reachable={s.IsReachable},latency={s.LatencyMs}ms,fail={s.FailureCount})"));
            Logger.Warn($"[Source] 起播超时自动降级 channel={_shell.CurrentChannel.Name} current={priorIndex + 1}/{sources.Count} timeout={Math.Max(1, AppSettings.Current.SourceTimeoutSec)}s health=[{healthSummary}]");

            // Try to find the first healthy source, preferring the one after the current.
            // With the opt-in health memory, sources inside an active failure cooldown are skipped
            // even when a stale HEAD probe still marks them healthy.
            Source? healthySource = null;
            var channelKey = LibmpvIptvClient.Services.UserDataStore.ComputeChannelKey(_shell.CurrentChannel);
            var nowUtc = DateTime.UtcNow;
            var skipped = new List<string>();
            bool Eligible(Source s)
            {
                if (s == null) return false;
                if (!s.IsHealthy)
                {
                    var skip = $"{s.Name ?? ShortenUrl(s.Url)}=unhealthy";
                    if (!skipped.Contains(skip)) skipped.Add(skip);
                    return false;
                }
                if (AppSettings.Current.Optimizations?.EnableSourceHealthMemory != true) return true;
                if (LibmpvIptvClient.Services.PlaybackHealthMemory.IsCoolingDown(_shell.UserDataStore, channelKey, s.Url, nowUtc))
                {
                    var skip = $"{s.Name ?? ShortenUrl(s.Url)}=cooldown";
                    if (!skipped.Contains(skip)) skipped.Add(skip);
                    return false;
                }
                return true;
            }

            // First pass: healthy sources after current index
            for (int i = 1; i < sources.Count; i++)
            {
                var idx = (priorIndex + i) % sources.Count;
                if (Eligible(sources[idx]))
                {
                    healthySource = sources[idx];
                    break;
                }
            }

            // Fallback: any healthy source
            healthySource ??= sources.FirstOrDefault(Eligible);

            if (healthySource != null)
            {
                var healthyIndex = sources.IndexOf(healthySource);
                var logMsg = healthySource.Url != currentUrl
                    ? $"[Source] 健康感知换源 channel={_shell.CurrentChannel.Name} from={ShortenUrl(currentUrl)} to={ShortenUrl(healthySource.Url ?? healthySource.Name)} source={healthyIndex + 1}/{sources.Count} skipped=[{string.Join(",", skipped)}]"
                    : $"[Source] 健康检查通过，继续当前源 channel={_shell.CurrentChannel.Name} source={healthyIndex + 1}/{sources.Count}";
                Logger.Warn(logMsg);
                _shell.CurrentChannel.Tag = healthySource;
                MarkRecoveringLoad();
                PlayChannel(_shell.CurrentChannel);
            }
            else
            {
                // The channel probe (started when playback began) may still be in flight —
                // fallback results may not be written yet. Retry once after the probe timeout
                // so a freshly discovered healthy fallback is not missed.
                if (!_degradeRetried &&
                    LibmpvIptvClient.Services.SourceHealthService.Instance.IsProbePending(_shell.CurrentChannel))
                {
                    _degradeRetried = true;
                    var retrySec = Math.Max(1, AppSettings.Current.SourceHealthProbeTimeoutSec) + 1;
                    _sourceTimeoutTimer.Interval = TimeSpan.FromSeconds(retrySec);
                    _sourceTimeoutTimer.Start();
                    Logger.Warn($"[Source] 探测仍在进行，延后自动降级 channel={_shell.CurrentChannel.Name} retry={retrySec}s sources={sources.Count} skipped=[{string.Join(",", skipped)}]");
                    return;
                }
                Logger.Warn($"[Source] 所有源均不可用，停止换源 channel={_shell.CurrentChannel.Name} sources={sources.Count} skipped=[{string.Join(",", skipped)}]");
            }
        }

        /// <summary>
        /// One-shot rebuild for a single-source multicast channel that produced no frame (issue #50):
        /// stop the current stream and load it again. The retry is guarded so a channel that is
        /// really dead does not reload in a loop; the guard is cleared when a frame shows or the
        /// user switches again. A full mpv instance rebuild is not done here because mpv init is
        /// synchronous on the UI thread (see #46/#51).
        /// </summary>
        private void RetrySingleSourceOnce()
        {
            if (_singleSourceRetryDone) return;
            if (_shell.PlayerEngine == null) return;
            var ch = _shell.CurrentChannel;
            var url = _shell.CurrentUrl;
            if (ch == null || string.IsNullOrWhiteSpace(url)) return;
            if (!_shell.SourceLoader.IsMulticast(url)) return;

            Logger.Warn(
                $"[Source] 单源直播未出画面，重建一次 channel={ch.Name} source=1/{Math.Max(1, _shell.CurrentSources.Count)} attempt=1 url={url} reason=single_source_retry");
            try
            {
                // Stop first so mpv closes the old demuxer/socket before the new group is joined;
                // the reload path then does playlist-clear + "loadfile replace" as well.
                _shell.PlayerEngine.Stop();
                MarkRecoveringLoad();
                PlayChannel(ch);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Source] 单源重建失败 channel={ch.Name}: {ex.Message}");
            }
            finally
            {
                // PlayChannel resets the flag, so re-arm the guard after the reload.
                _singleSourceRetryDone = true;
            }
        }

        /// <summary>
        /// Opt-in CAP-HEALTH: records a failed live playback attempt for the channel's current
        /// source so health scoring and degrade cooldowns see actual playback evidence.
        /// </summary>
        private void RecordCurrentSourcePlaybackFailure(string reason, bool steady)
        {
            if (AppSettings.Current.Optimizations?.EnableSourceHealthMemory != true) return;
            var channel = _shell.CurrentChannel;
            if (channel?.Tag is not Source source || string.IsNullOrWhiteSpace(source.Url)) return;
            try
            {
                LibmpvIptvClient.Services.PlaybackHealthMemory.RecordFailure(
                    _shell.UserDataStore,
                    LibmpvIptvClient.Services.UserDataStore.ComputeChannelKey(channel),
                    source.Url,
                    reason,
                    steady,
                    DateTime.UtcNow);
            }
            catch { }
        }

        private static string ShortenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "(空)";
            // Logs keep the full source address: the host alone cannot tell same-host feed variants apart.
            return url;
        }

        /// <summary>Stops the live playback timers after a protected source was blocked.</summary>
        private void AbortBlockedPlayback(Channel? ch)
        {
            _sourceTimeoutTimer.Stop();
            _zapVerifyTimer.Stop();
            _zapVerifyActive = false;
            _zapVerifyUrl = null;
            _zapVerifyChannel = null;
            _pendingAnchorUrl = null;
            _anchorReleaseTimer.Stop();
            _queuedZap = null;
            Logger.Warn($"[Live] 播放被拦截 reason=protected_gateway_credential channel={ch?.Name ?? ""} channelId={ch?.Id ?? ""}");
        }

        /// <summary>
        /// Opt-in cache overlay recovery: marks the next live load as Recovering and suppresses new
        /// DNS / connection / FCC prefetching for that recovery load only.
        /// </summary>
        private void MarkRecoveringLoad()
        {
            if (AppSettings.Current.Optimizations?.EnableCachePhaseOverlay != true) return;
            _suppressPrefetchOnce = true;
            try { _shell.PlayerEngine?.SetPlaybackPhase(PlaybackPhase.Recovering); } catch { }
        }

        /// <summary>
        /// Opt-in CAP-PROBE source memory: when this channel + source previously needed the stable
        /// probe tier and recovered consistently, request that tier for this load only.
        /// </summary>
        private void ApplyRememberedProbeTier(Channel? ch)
        {
            if (_skipRememberedProbeTier) return;
            if (AppSettings.Current.Optimizations?.EnableProbeRecovery != true) return;
            if (ch?.Tag is not Source src || string.IsNullOrWhiteSpace(src.Url)) return;
            var engine = _shell.PlayerEngine;
            if (engine == null) return;
            try
            {
                var channelKey = UserDataStore.ComputeChannelKey(ch);
                if (!LibmpvIptvClient.Services.PlaybackProbeMemory.ShouldStartWithStableProbe(
                        _shell.UserDataStore, channelKey, src.Url, DateTime.UtcNow))
                    return;
                engine.SetProbeOverride(
                    LibmpvIptvClient.Architecture.Application.Player.ProbeRecoveryBudgets.StableProbeSize,
                    LibmpvIptvClient.Architecture.Application.Player.ProbeRecoveryBudgets.StableAnalyzeDuration);
                Logger.Debug($"[Probe] 按源记忆直走稳定探测档 channel={ch.Name} source={ShortenUrl(src.Url)}");
            }
            catch { }
        }

        public void CheckPlaybackStarted(double timePos)
        {
            if (timePos <= 0) return;
            if ((_shell.PlaybackMode == PlaybackMode.Replay || _shell.PlaybackMode == PlaybackMode.Timeshift)
                && (_pendingArchiveRequestKey.Length > 0 || _pendingArchiveChannel != null))
            {
                if (_pendingArchiveRequestKey.Length > 0)
                {
                    _archiveRequestDedup.Confirm(_pendingArchiveRequestKey, DateTime.UtcNow);
                    _pendingArchiveRequestKey = "";
                }
                if (_pendingArchiveChannel != null && _pendingArchiveStart != default)
                {
                    var depth = Math.Max(0, (DateTime.Now - _pendingArchiveStart).TotalHours);
                    LibmpvIptvClient.Services.ArchiveWindowMemory.RecordSuccess(
                        _shell.UserDataStore, _pendingArchiveChannel, depth, DateTime.UtcNow);
                }
                _pendingArchiveChannel = null;
                _pendingArchiveStart = default;
            }
            _sourceTimeoutTimer.Stop();
            _degradeRetried = false;
            _singleSourceRetryDone = false;
            // Zero-traffic health confirmation: the channel's current source really plays,
            // so mark it healthy without spending an HTTP probe / ONU stream slot.
            try
            {
                if (_shell.CurrentChannel?.Tag is Source s && !string.IsNullOrWhiteSpace(s.Url))
                {
                    var cur = _shell.SourceLoader.SanitizeUrl(s.Url);
                    if (cur != null && string.Equals(cur, _shell.CurrentUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        LibmpvIptvClient.Services.SourceHealthService.Instance.MarkPlaybackHealthy(_shell.CurrentChannel);
                    }
                }
            }
            catch { }

            // Fast zap housekeeping (single shot per first frame):
            // 1) anchor the next neighbor prefetch now that this channel is really playing;
            // 2) apply the latest queued zap intent if the user kept pressing ↑/↓ while loading.
            // Only meaningful while we are still on the live zap target's URL (not catchup/replay).
            try
            {
                var onLiveZapTarget = _shell.CurrentChannel?.Tag is Source zt &&
                                      !string.IsNullOrWhiteSpace(zt.Url) &&
                                      string.Equals(_shell.SourceLoader.SanitizeUrl(zt.Url), _shell.CurrentUrl, StringComparison.OrdinalIgnoreCase);

                if (onLiveZapTarget && _pendingAnchorUrl != null)
                {
                    var anchor = _pendingAnchorUrl;
                    _pendingAnchorUrl = null;
                    _shell.PlayerEngine?.AnchorPrefetch(anchor);
                    _anchorReleaseTimer.Stop();
                    _anchorReleaseTimer.Start(); // drop the extra stream line if zapping stops
                    Logger.Debug($"[Live] fast-zap 预取锚点已设置 channel={_shell.CurrentChannel?.Name ?? ""}");
                }
                if (onLiveZapTarget && _queuedZap != null)
                {
                    var q = _queuedZap;
                    var age = (DateTime.Now - _queuedZapAt).TotalMilliseconds;
                    if (age > ZapQueueExpiryMs)
                    {
                        _queuedZap = null; // stale intent: the user has moved on
                        Logger.Debug($"[Live] fast-zap 丢弃过期排队 channel={q.Name} age={age:0}ms limit={ZapQueueExpiryMs:0}ms");
                    }
                    else if (q == _shell.CurrentChannel)
                    {
                        _queuedZap = null; // already there
                        Logger.Debug($"[Live] fast-zap 排队目标已是当前频道 channel={q.Name}");
                    }
                    else if ((DateTime.Now - _lastZapAt).TotalMilliseconds >= ZapMinApplyGapMs)
                    {
                        _queuedZap = null;
                        _lastZapAt = DateTime.Now;
                        Logger.Info($"[Live] fast-zap 应用排队切换 channel={q.Name} age={age:0}ms");
                        PlayChannel(q, null, viaZap: true);
                    }
                    // else: KEEP it queued — this method runs every playback tick, so the
                    // pending zap is applied as soon as the minimum gap has elapsed. Never
                    // drop the user's intent just because the gap was too small.
                }
            }
            catch { }
        }

        /// <summary>
        /// One-shot check after a playlist-next fast zap. If mpv did not actually move to the
        /// target entry (silent failure), immediately do a direct load instead of stalling
        /// until the source-timeout degrade kicks in.
        /// </summary>
        private void OnZapVerifyTick(object? sender, EventArgs e)
        {
            _zapVerifyTimer.Stop();
            if (!_zapVerifyActive) return;
            _zapVerifyActive = false;
            try
            {
                var ch = _zapVerifyChannel;
                var url = _zapVerifyUrl;
                var engine = _shell.PlayerEngine;
                if (ch == null || string.IsNullOrWhiteSpace(url) || engine == null) return;

                var path = engine.GetPropertyString("path");
                long? posAfter = null;
                bool switched;
                if (!string.IsNullOrWhiteSpace(path) &&
                    string.Equals(path.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    switched = true;
                }
                else
                {
                    // Fallback signal: the playlist position advanced past the pre-command value.
                    posAfter = engine.GetPropertyLong("playlist-pos");
                    switched = _zapVerifyPosBefore.HasValue && posAfter.HasValue &&
                               posAfter.Value > _zapVerifyPosBefore.Value;
                }

                if (!switched)
                {
                    Logger.Warn($"[Live] fast-zap 校验失败，回退直接加载 channel={ch.Name} url={url} posBefore={_zapVerifyPosBefore?.ToString() ?? ""} posAfter={posAfter?.ToString() ?? ""} reason=playlist_not_switched");
                    ApplyRememberedProbeTier(ch);
                    if (AppSettings.Current.FccPrefetchCount > 0 && _shell.SourceLoader.IsMulticast(url))
                        engine.LoadWithPrefetch(url, BuildFccNeighborUrls(ch));
                    else
                        engine.Play(url);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Live] fast-zap 校验异常 channel={_zapVerifyChannel?.Name ?? ""} url={_zapVerifyUrl ?? ""}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>
        /// ↑/↓ channel zap entry point. Burst key presses while a zap is still loading are
        /// collapsed into one queue slot; the latest target is applied when the current zap
        /// shows its first frame. Neighbor prefetch makes consecutive zaps near-instant.
        /// </summary>
        public void RequestZapSwitch(Channel target)
        {
            if (_shell.PlayerEngine == null || target == null || _shell.UserDataStore == null) return;
            var now = DateTime.Now;
            var gapMs = (now - _lastZapAt).TotalMilliseconds;
            var hasPreviousZap = _lastZapAt != DateTime.MinValue;
            if (hasPreviousZap && gapMs < ZapCoalesceMs)
            {
                // Still loading (or just requested) — remember the newest intent.
                _queuedZap = target;
                _queuedZapAt = now;
                Logger.Debug($"[Live] fast-zap 合并排队 channel={target.Name} gap={gapMs:0}ms coalesce={ZapCoalesceMs:0}ms");
                return;
            }
            _lastZapAt = now;
            _queuedZap = null;
            Logger.Debug($"[Live] fast-zap 请求切换 channel={target.Name} gap={(hasPreviousZap ? $"{gapMs:0}ms" : "first")}");
            PlayChannel(target, null, viaZap: true);
        }

        /// <summary>
        /// Channel order used both by ↑/↓ zapping and by neighbor prefetch. The filtered list
        /// (search/group view) is authoritative when available so the prefetched entry always
        /// matches the next zap target; falls back to the full channel list.
        /// </summary>
        private System.Collections.Generic.IReadOnlyList<Channel> GetZapOrderList()
        {
            var filtered = _shell.FilteredChannels;
            if (filtered != null && filtered.Count > 0) return filtered;
            return _shell.Channels;
        }

        private static int IndexOfChannel(System.Collections.Generic.IReadOnlyList<Channel>? list, Channel ch)
        {
            if (list == null) return -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], ch)) return i;
            }
            return -1;
        }

        /// <summary>URL of the channel right after `ch` in the zap order, used as the next prefetch target (only plain network URLs).</summary>
        private string? ResolveZapAnchorUrl(Channel ch)
        {
            try
            {
                var list = GetZapOrderList();
                if (list == null || list.Count <= 1) return null;
                var idx = IndexOfChannel(list, ch);
                if (idx < 0) return null;
                var next = list[(idx + 1) % list.Count];
                if (next == null || ReferenceEquals(next, ch)) return null;
                if (next.Tag is not Source s || string.IsNullOrWhiteSpace(s.Url)) return null;
                var u = _shell.SourceLoader.SanitizeUrl(s.Url);
                if (string.IsNullOrWhiteSpace(u)) return null;
                var lo = u.ToLowerInvariant();
                if (!(lo.StartsWith("http") || lo.StartsWith("udp://") || lo.StartsWith("rtp://") || lo.StartsWith("rtsp://")))
                    return null;
                var resolved = GatewayPlaybackPolicy.ResolveForChannel(next, u);
                return resolved.IsBlocked || string.IsNullOrWhiteSpace(resolved.Url) ? null : resolved.Url;
            }
            catch { return null; }
        }

        /// <summary>Neighbor URLs used by the multicast FCC preload path — same order as ↑/↓ zapping.</summary>
        private List<string> BuildFccNeighborUrls(Channel ch)
        {
            var list = new List<string>();
            try
            {
                var order = GetZapOrderList();
                var idx = IndexOfChannel(order, ch);
                if (idx < 0)
                {
                    // Channel not in the current view (e.g. filtered out) — fall back to the full list.
                    order = _shell.Channels;
                    idx = IndexOfChannel(order, ch);
                }
                if (idx < 0 || order == null) return list;

                var count = Math.Max(0, AppSettings.Current.FccPrefetchCount);
                for (int i = 1; i <= count; i++)
                {
                    var n = idx + i;
                    if (n >= 0 && n < order.Count)
                    {
                        var next = order[n];
                        if (next?.Tag is Source nextSrc && !string.IsNullOrWhiteSpace(nextSrc.Url))
                        {
                            var u = _shell.SourceLoader.SanitizeUrl(nextSrc.Url);
                            if (string.IsNullOrWhiteSpace(u)) continue;
                            var resolved = GatewayPlaybackPolicy.ResolveForChannel(next, u);
                            // Never prefetch a protected neighbor unsigned.
                            if (!resolved.IsBlocked && !string.IsNullOrWhiteSpace(resolved.Url))
                            {
                                if (AppSettings.Current.Optimizations?.EnableWarmPoolTable == true
                                    && LibmpvIptvClient.Services.WarmPoolService.IsUrlCoolingDown(resolved.Url, DateTime.UtcNow))
                                {
                                    // A neighbor that just failed warm-up stays out of the FCC candidate
                                    // list until its shared cooldown expires.
                                    continue;
                                }
                                list.Add(resolved.Url);
                                if (AppSettings.Current.Optimizations?.EnableWarmPoolTable == true)
                                    LibmpvIptvClient.Services.WarmPoolService.RecordUsed("fcc:" + resolved.Url, "fcc", resolved.Url, "fcc-neighbor", DateTime.UtcNow);
                            }
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        public void PlayCatchup(Channel ch, EpgProgram prog)
        {
            if (_shell.PlayerEngine == null) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (prog != null && !AllowArchiveStart(ch, prog.Start, keepTimeshiftMode: false)) return;
            var archiveRequestKey = "";
            if (prog != null && ShouldSkipDuplicateArchiveRequest(ch, prog.Start, keepTimeshiftMode: false, out archiveRequestKey)) return;
            _archiveSignatureRetried = false;
            if (prog != null) _shell.ArchiveRequestedStart = prog.Start;

            _shell.PlayerEngine.SetPlaybackBufferMode(PlaybackBufferMode.Replay);
            _shell.ClearRecordingPlayingIndicator();
            _shell.PlayerEngine.EnsureReadyForLoad();
            
            var url = ResolveArchiveUrl(ch);
            if (string.IsNullOrEmpty(url))
            {
                Logger.Warn($"[Replay] 无法回看：未解析到回看地址 channel={ch?.Name ?? ""} program={prog.Title} start={prog.Start:yyyy-MM-dd HH:mm:ss} reason=no_archive_template");
                return;
            }

            try
            {
                if (_shell.IsTimeshiftActive) _shell.IsTimeshiftActive = false;
                
                url = ProcessUrlPlaceholders(url, prog.Start, prog.End, AppSettings.Current.Replay.AppendEpgTime);
                try { url = LibmpvIptvClient.Services.UrlTimeRewriter.RewriteIfEnabled(AppSettings.Current, url, prog.Start, prog.End, false); } catch { }

                Logger.Info($"[Replay] 开始回看 channel={ch?.Name ?? ""} program={prog.Title} window={prog.Start:HH:mm}-{prog.End:HH:mm} start={prog.Start:yyyy-MM-dd HH:mm:ss} url={url}");
                url = ApplyExtraPlaybackQuery(url);
                var resolved = GatewayPlaybackPolicy.ResolveForChannel(ch, url);
                if (resolved.IsBlocked)
                {
                    Logger.Warn($"[Replay] 回看被拦截 reason=protected_gateway_credential channel={ch?.Name ?? ""} program={prog.Title} stage=gateway_resolve");
                    return;
                }
                var playbackUrl = resolved.Url;
                RememberArchiveOwner(ch, url);
                ProbeArchiveUrl(playbackUrl);
                _shell.PlayerEngine.Play(playbackUrl);
                if (archiveRequestKey.Length > 0) _pendingArchiveRequestKey = archiveRequestKey;
                _pendingArchiveChannel = ch;
                _pendingArchiveStart = prog.Start;
                _shell.CurrentUrl = url;
                RequestVideoShow?.Invoke();
                
                // Update playing status (requires access to current EPG list items, passed via callback or stored in VM)
                // For now, we assume the View handles the EPG list refresh via event if needed, or we pass items.
                // But `EpgSelectionSyncActions.SetPlaying` takes items.
                // Let's trigger a refresh request that View handles by updating binding source.
                
                _shell.CurrentPlayingProgram = prog;

                // Range of the progress bar until the next request; the programme end is what the relay
                // was asked for, so the meter keeps describing that window.
                _shell.ArchiveWindowEnd = prog.End;

                try
                {
                    _shell.DispatchPlaybackEvent(new StartReplayPlayback(
                        ch.TvgId ?? ch.Id ?? ch.Name ?? "",
                        prog,
                        url));
                }
                catch { }

                _shell.CurrentEpgDate = prog.Start.Date;
                RequestEpgReload?.Invoke(ch, prog.Start);
                
                try
                {
                    var key = ch != null ? UserDataStore.ComputeKey(ch, url) : (prog.Title + "|" + url);
                    _shell.UserDataStore.AddOrUpdateHistory(new HistoryItem
                    {
                        Key = key,
                        Name = ch?.Name ?? prog.Title,
                        Logo = ch?.Logo ?? "",
                        Group = ch?.Group ?? "",
                        SourceUrl = url,
                        PlayType = "catchup"
                    });
                    RequestHistoryRefresh?.Invoke();
                }
                catch { }
                Logger.Debug($"[Replay] 回看起播指令完成 channel={ch?.Name ?? ""} program={prog.Title} elapsed={sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                Logger.Error($"[Replay] 回看起播失败 channel={ch?.Name ?? ""} program={prog.Title} elapsed={sw.ElapsedMilliseconds}ms: {ex.Message}");
            }
        }

        public void PlayUrlGeneric(string url, string playTypeLabel)
            => PlayUrlGeneric(url, playTypeLabel, historyKey: null, historyName: null);

        /// <summary>
        /// Plays a URL taken from history. The credential is issued for the channel that owns the
        /// URL (resolved from the persisted history key/name or from the channel list), never for
        /// whichever channel happens to be current. Protected URLs without a resolvable owner are
        /// rejected by <see cref="GatewayPlaybackPolicy.ResolveForChannel"/>.
        /// </summary>
        public void PlayUrlGeneric(string url, string playTypeLabel, string? historyKey, string? historyName)
        {
            if (_shell.PlayerEngine == null || string.IsNullOrWhiteSpace(url)) return;

            url = ApplyExtraPlaybackQuery(url);
            var owner = ResolveHistoryOwnerChannel(url, historyKey, historyName);
            if (GatewayPlaybackPolicy.IsProtectedChannel(owner) && !ChannelCanOwnProtectedHistoryUrl(owner!, url))
            {
                Logger.Warn($"[Playback] 历史播放被拦截 reason=url_owner_mismatch type={playTypeLabel} channel={owner?.Name ?? ""}");
                return;
            }
            var resolved = GatewayPlaybackPolicy.ResolveForChannel(owner, url);
            if (resolved.IsBlocked)
            {
                Logger.Warn($"[Playback] 历史播放被拦截 reason=protected_gateway_credential type={playTypeLabel} channel={owner?.Name ?? ""}");
                return;
            }
            bool isReplay = playTypeLabel == "回放" || playTypeLabel == LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Playback", "回放") || playTypeLabel == "catchup";
            bool isTimeshift = playTypeLabel == "时移" || playTypeLabel == LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Timeshift", "时移") || playTypeLabel == "timeshift";
            var modeTag = isTimeshift ? "[Timeshift]" : isReplay ? "[Replay]" : "[Live]";
            Logger.Info($"{modeTag} 开始播放历史记录 type={playTypeLabel} channel={_shell.CurrentChannel?.Name ?? owner?.Name ?? ""} url={url}");
            _shell.PlayerEngine.SetPlaybackBufferMode(isTimeshift ? PlaybackBufferMode.Timeshift
                : isReplay ? PlaybackBufferMode.Replay
                : PlaybackBufferMode.Live);
            _shell.PlayerEngine.Play(resolved.Url);
            _shell.CurrentUrl = url;
            RememberArchiveOwner(owner, url);

            if (isTimeshift)
            {
                _shell.DispatchPlaybackEvent(new StartTimeshiftPlayback(
                    _shell.CurrentChannel?.TvgId ?? _shell.CurrentChannel?.Id ?? _shell.CurrentChannel?.Name ?? "",
                    DateTime.Now,
                    _shell.CurrentPlayingProgram,
                    url));
            }
            else if (isReplay)
            {
                var replayProgram = _shell.CurrentPlayingProgram;
                if (replayProgram == null && _shell.CurrentChannel != null && _shell.EpgService != null)
                {
                    try
                    {
                        var t = _shell.GetPlaybackLocalTime();
                        if (t.HasValue)
                        {
                            replayProgram = _shell.EpgService.GetProgramAt(_shell.CurrentChannel.TvgId, t.Value, _shell.CurrentChannel.Name);
                        }
                    }
                    catch { }
                }
                _shell.DispatchPlaybackEvent(new StartReplayPlayback(
                    _shell.CurrentChannel?.TvgId ?? _shell.CurrentChannel?.Id ?? _shell.CurrentChannel?.Name ?? "",
                    replayProgram,
                    url));
            }
            else
            {
                _shell.DispatchPlaybackEvent(new StartLivePlayback(
                    _shell.CurrentChannel?.TvgId ?? _shell.CurrentChannel?.Id ?? _shell.CurrentChannel?.Name ?? "",
                    _shell.CurrentPlayingProgram,
                    url));
            }

            if (isReplay) { _shell.IsTimeshiftActive = false; }
            if (isTimeshift) { _shell.IsTimeshiftActive = true; }

            _shell.IsPaused = false;
        }

        private static bool ChannelOwnsUrl(Channel channel, string sanitizedUrl)
        {
            static bool Same(string? a, string? b)
                => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
                   && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

            if (Same(channel.Tag is Source tagSource ? tagSource.Url : null, sanitizedUrl)) return true;
            if (channel.Sources == null) return false;
            foreach (var s in channel.Sources)
            {
                if (s != null && Same(s.Url, sanitizedUrl)) return true;
            }
            return false;
        }

        /// <summary>
        /// A protected history URL must be the channel's live resource or a path produced by its
        /// configured archive format. A key/name match alone never authorizes a gateway token.
        /// </summary>
        internal static bool ChannelCanOwnProtectedHistoryUrl(Channel channel, string url)
        {
            if (ChannelOwnsUrl(channel, url)) return true;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var target)) return false;
            foreach (var sourceUrl in channel.Sources.Select(s => s.Url)
                         .Append(channel.Tag is Source tag ? tag.Url : null))
            {
                if (Uri.TryCreate(sourceUrl, UriKind.Absolute, out var live) && SameHttpResource(live, target))
                    return true;
            }
            var replay = AppSettings.Current.Replay;
            var timeshift = AppSettings.Current.Timeshift;
            var template = ArchiveUrlBuilder.ResolveArchiveUrl(
                channel,
                channel.Tag,
                replay.Enabled ? replay.UrlFormat : null,
                timeshift.Enabled ? timeshift.UrlFormat : null,
                AppSettings.Current.HttpHeaders?.Rtp2httpdTimezoneEnabled == true);
            if (string.IsNullOrWhiteSpace(template)) return false;
            // Time placeholders only affect query values in supported formats. Replace them before
            // parsing so braces cannot make an otherwise safe template URI fail Uri.TryCreate.
            var skeleton = System.Text.RegularExpressions.Regex.Replace(template!, "\\{[^{}]+\\}", "x");
            return Uri.TryCreate(skeleton, UriKind.Absolute, out var archive) && SameHttpResource(archive, target);
        }

        private static bool SameHttpResource(Uri expected, Uri actual)
            => (expected.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || expected.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
               && (actual.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                   || actual.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
               && expected.Scheme.Equals(actual.Scheme, StringComparison.OrdinalIgnoreCase)
               && string.Equals(expected.Host, actual.Host, StringComparison.OrdinalIgnoreCase)
               && expected.Port == actual.Port
               && string.Equals(expected.AbsolutePath, actual.AbsolutePath, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Finds the channel a history URL belongs to. Returns null when it cannot be determined
        /// unambiguously; ordinary URLs still play in that case, protected URLs fail closed.
        /// </summary>
        private Channel? ResolveHistoryOwnerChannel(string sanitizedUrl, string? historyKey, string? historyName)
        {
            var channels = _shell.Channels;
            if (channels == null || channels.Count == 0) return null;
            var candidates = channels.Where(c => c != null).ToList();
            var name = (historyName ?? "").Trim();
            var hasName = name.Length > 0;

            if (!string.IsNullOrWhiteSpace(historyKey))
            {
                var key = historyKey.Trim();
                var byKey = candidates.Where(c => string.Equals(UserDataStore.ComputeChannelKey(c), key, StringComparison.OrdinalIgnoreCase)).ToList();
                if (byKey.Count == 1) return byKey[0];
                if (byKey.Count > 1)
                {
                    // Duplicate stable ids (e.g. same tvg-id from several lists): narrow by name
                    // and then by URL ownership; only a unique remaining candidate is accepted.
                    var narrowed = hasName ? byKey.Where(c => string.Equals((c.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList() : byKey;
                    if (narrowed.Count == 1) return narrowed[0];
                    var byUrlKey = narrowed.Where(c => ChannelOwnsUrl(c, sanitizedUrl)).ToList();
                    if (byUrlKey.Count == 1) return byUrlKey[0];
                    return null;
                }
            }

            if (hasName)
            {
                var named = candidates.Where(c => string.Equals((c.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (named.Count == 1) return named[0];
                if (named.Count > 1)
                {
                    var byUrlName = named.Where(c => ChannelOwnsUrl(c, sanitizedUrl)).ToList();
                    if (byUrlName.Count == 1) return byUrlName[0];
                    if (byUrlName.Count > 1 && byUrlName.Select(c => c.OwnerSourceId ?? "").Distinct(StringComparer.Ordinal).Count() == 1)
                        return byUrlName[0];
                    return null;
                }
            }

            // No usable history metadata: fall back to the channel that lists this exact URL.
            var owners = candidates.Where(c => ChannelOwnsUrl(c, sanitizedUrl)).ToList();
            if (owners.Count == 1) return owners[0];
            if (owners.Count > 1 && owners.Select(c => c.OwnerSourceId ?? "").Distinct(StringComparer.Ordinal).Count() == 1)
                return owners[0];
            return null;
        }

        /// <summary>
        /// Plays an aggregated VOD episode. The live retry/zap timers are stopped first, because they
        /// would otherwise treat the episode as a live stream and retry the last channel URL.
        /// </summary>
        /// <summary>True when the last VOD load was started through the configured HTTP proxy.</summary>
        public bool LastVodProxyUsed { get; private set; }

        public void PlayVodUrl(string url, string title, int episodeNumber)
            => PlayVodUrl(url, title, episodeNumber, allowProxy: true);

        /// <summary>
        /// Plays a VOD URL. <paramref name="allowProxy"/> is false on the automatic direct retry after
        /// a proxied attempt failed to start, so a working direct source is never blocked by the proxy.
        /// </summary>
        public void PlayVodUrl(string url, string title, int episodeNumber, bool allowProxy)
        {
            if (_shell.PlayerEngine == null || string.IsNullOrWhiteSpace(url)) return;

            _sourceTimeoutTimer.Stop();
            _zapVerifyTimer.Stop();

            // VOD uses its own mpv profile (buffering instead of dropping frames) and must not inherit
            // the IPTV proxy parameters: applying them rewrites the CDN URL (and some CDNs then 404).
            // EnsureReadyForLoad clears a leftover pause/eof (e.g. the previous episode was paused) so the
            // new episode really starts instead of waiting for the user to press pause/play.
            _pendingArchiveChannel = null;
            _pendingArchiveStart = default;
            _archiveSignatureRetried = false;
            _shell.ArchiveRequestedStart = null;
            _shell.PlayerEngine.SetPlaybackBufferMode(PlaybackBufferMode.Vod);
            _shell.PlayerEngine.EnsureReadyForLoad();
            string? playbackProxy = null;
            if (allowProxy && VodPlaybackProxy.TryResolve(AppSettings.Current.Vod, out var proxyUrl))
                playbackProxy = proxyUrl;
            LastVodProxyUsed = playbackProxy != null;
            _shell.PlayerEngine.PlayVod(url, playbackProxy);
            Logger.Debug($"[Vod] 播放器加载点播地址 title={title} episode={episodeNumber} proxy={playbackProxy != null} allowProxy={allowProxy} url={url}");
            _shell.CurrentUrl = url;
            _shell.CurrentPlayingProgram = null;
            _shell.IsPaused = false;
            _shell.DispatchPlaybackEvent(new StartVodPlayback(url, title ?? string.Empty, episodeNumber));
        }

        public void PlayCatchupAt(Channel ch, DateTime start) => PlayCatchupAt(ch, start, keepTimeshiftMode: false);

        /// <summary>
        /// Seeks inside an archive stream by re-requesting the catchup URL with a new start time.
        /// When <paramref name="keepTimeshiftMode"/> is true the timeshift session stays active
        /// (progress bar, arrow keys and entering timeshift all use that variant).
        /// </summary>
        public void PlayCatchupAt(Channel ch, DateTime start, bool keepTimeshiftMode)
        {
            if (_shell.PlayerEngine == null) return;
            if (!AllowArchiveStart(ch, start, keepTimeshiftMode)) return;
            if (ShouldSkipDuplicateArchiveRequest(ch, start, keepTimeshiftMode, out var archiveRequestKey)) return;
            _archiveSignatureRetried = false;
            _shell.ArchiveRequestedStart = start;
            var plan = BuildArchiveStartPlan(ch, start, keepTimeshiftMode);
            if (plan == null) return;
            ExecuteArchiveStart(ch, start, keepTimeshiftMode, plan, archiveRequestKey);
        }

        /// <summary>Immutable snapshot of everything resolved for one archive start (no player side effects).</summary>
        sealed class ArchiveStartPlan
        {
            public string RawUrl = "";
            public string PlaybackUrl = "";
            public DateTime End;
            public EpgProgram? TargetProgram;
            public EpgProgram? PreviousProgram;
        }

        /// <summary>
        /// Resolves the archive start URL and its programme window exactly like PlayCatchupAt does,
        /// without touching playback state so a refreshed playlist URL can be compared first.
        /// </summary>
        ArchiveStartPlan? BuildArchiveStartPlan(Channel ch, DateTime start, bool keepTimeshiftMode)
        {
            var archiveTag = keepTimeshiftMode ? "[Timeshift]" : "[Replay]";
            var url = ResolveArchiveUrl(ch);
            if (string.IsNullOrEmpty(url))
            {
                Logger.Warn($"{archiveTag} 无法起播：未解析到归档地址 channel={ch?.Name ?? ""} start={start:yyyy-MM-dd HH:mm:ss} keepTimeshift={keepTimeshiftMode} reason=no_archive_template");
                try
                {
                    var message = LibmpvIptvClient.Helpers.ResxLocalizer.Get("UI_Replay_Error_SourceUnsupported", "当前源不支持回看");
                    LibmpvIptvClient.Services.ToastService.ShowSimple(
                        LibmpvIptvClient.Services.ToastKind.Error, ch?.Name ?? "SrcBox", message, ch?.Logo, 4000);
                }
                catch { }
                return null;
            }

            // Keep the surrounding program when the EPG has no entry for that instant: wiping it
            // used to drop the EPG highlight and made the progress bar fall back to the remaining
            // stream length after every seek.
            var previousProgram = _shell.CurrentPlayingProgram;
            DateTime end = previousProgram != null && previousProgram.End > start ? previousProgram.End : DateTime.Now;
            EpgProgram? targetProgram = null;
            try
            {
                if (_shell.EpgService != null)
                {
                    var programs = _shell.EpgService.GetPrograms(ch.TvgId, ch.TvgName, ch.Name);
                    if (programs != null && programs.Count > 0)
                    {
                        var prog = programs.FirstOrDefault(p => p.Start <= start && p.End > start);
                        if (prog != null)
                        {
                            targetProgram = prog;
                            end = prog.End; // Use actual program end time, not current time
                        }
                    }
                }
            }
            catch { }

            // A timeshift request must cover everything from the seek point up to the live edge: bounding it
            // to the programme that contains the start made playback freeze at the next programme boundary,
            // which is exactly why timeshift could not roll across programmes. Replay keeps its programme
            // window, because its meter and labels describe one programme.
            if (keepTimeshiftMode) end = DateTime.Now;

            // The catch-up url carries a [start, end] window. A seek that lands in the last second
            // of a programme collapses it to about a second and the relay answers with a stream that
            // ends immediately, so playback stopped a few seconds after the seek. Keep it usable.
            var floorEnd = start.AddSeconds(60);
            if (end < floorEnd) end = floorEnd < DateTime.Now ? floorEnd : DateTime.Now;
            // A seek at the live edge can leave the clamp above with an end before the start, which
            // the relay reads as an empty window; never hand it a reversed range.
            if (end <= start) end = start.AddSeconds(60);

            url = ProcessUrlPlaceholders(url, start, end, AppSettings.Current.Timeshift.AppendEpgTime);
            try { url = LibmpvIptvClient.Services.UrlTimeRewriter.RewriteIfEnabled(AppSettings.Current, url, start, end, keepTimeshiftMode || _shell.IsTimeshiftActive); } catch { }
            url = ApplyExtraPlaybackQuery(url);
            var resolved = GatewayPlaybackPolicy.ResolveForChannel(ch, url);
            if (resolved.IsBlocked)
            {
                Logger.Warn($"{archiveTag} 归档起播被拦截 reason=protected_gateway_credential channel={ch.Name} stage=gateway_resolve");
                return null;
            }
            Logger.Debug($"{archiveTag} 归档窗口已确定 channel={ch.Name} start={start:yyyy-MM-dd HH:mm:ss} end={end:yyyy-MM-dd HH:mm:ss} keepTimeshift={keepTimeshiftMode} targetProgram={targetProgram?.Title ?? ""} urlResolved=true");
            return new ArchiveStartPlan
            {
                RawUrl = url,
                PlaybackUrl = resolved.Url,
                End = end,
                TargetProgram = targetProgram,
                PreviousProgram = previousProgram
            };
        }

        void ExecuteArchiveStart(Channel ch, DateTime start, bool keepTimeshiftMode, ArchiveStartPlan plan, string archiveRequestKey)
        {
            var archiveTag = keepTimeshiftMode ? "[Timeshift]" : "[Replay]";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var url = plan.RawUrl;
                Logger.Info($"{archiveTag} {(keepTimeshiftMode ? "开始时移" : "开始回看")} channel={ch.Name} start={start:yyyy-MM-dd HH:mm:ss} end={plan.End:yyyy-MM-dd HH:mm:ss} url={url}");
                ExecuteArchiveStartCore(ch, start, keepTimeshiftMode, plan, archiveRequestKey);
                Logger.Debug($"{archiveTag} 起播指令完成 channel={ch.Name} start={start:yyyy-MM-dd HH:mm:ss} elapsed={sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                Logger.Warn($"{archiveTag} 归档起播失败 channel={ch?.Name ?? ""} start={start:yyyy-MM-dd HH:mm:ss} elapsed={sw.ElapsedMilliseconds}ms: {ex.GetType().Name}: {ex.Message}");
            }
        }

        void ExecuteArchiveStartCore(Channel ch, DateTime start, bool keepTimeshiftMode, ArchiveStartPlan plan, string archiveRequestKey)
        {
            var archiveTag = keepTimeshiftMode ? "[Timeshift]" : "[Replay]";
            _shell.MarkTimeshiftSeeked();
            RememberArchiveOwner(ch, plan.RawUrl);
            ProbeArchiveUrl(plan.PlaybackUrl);
            _shell.PlayerEngine!.SetPlaybackBufferMode(keepTimeshiftMode ? PlaybackBufferMode.Timeshift : PlaybackBufferMode.Replay);
            _shell.PlayerEngine.Play(plan.PlaybackUrl);
            if (archiveRequestKey.Length > 0) _pendingArchiveRequestKey = archiveRequestKey;
            _pendingArchiveChannel = ch;
            _pendingArchiveStart = start;
            _shell.CurrentUrl = plan.RawUrl;
            Logger.Debug($"{archiveTag} 起播状态更新 channel={ch.Name} stage=after-play program={_shell.CurrentPlayingProgram?.Title ?? "null"}");
            _shell.CurrentPlayingProgram = plan.TargetProgram ?? plan.PreviousProgram;
            Logger.Debug($"{archiveTag} 当前播放节目已更新 channel={ch.Name} stage=after-assignment program={_shell.CurrentPlayingProgram?.Title ?? "null"}");
            if (!keepTimeshiftMode) _shell.IsTimeshiftActive = false;
            RequestVideoShow?.Invoke();

            if (keepTimeshiftMode)
            {
                _shell.DispatchPlaybackEvent(new StartTimeshiftPlayback(
                    ch.TvgId ?? ch.Id ?? ch.Name ?? "",
                    start,
                    plan.TargetProgram,
                    plan.RawUrl));
            }
            else
            {
                _shell.DispatchPlaybackEvent(new StartReplayPlayback(
                    ch.TvgId ?? ch.Id ?? ch.Name ?? "",
                    plan.TargetProgram,
                    plan.RawUrl));
            }

            // Anchor the playback position to the requested start time: mpv's time-pos is
            // relative to this instant, which is not necessarily the program start after a seek.
            _shell.PlaybackFocusTime = start;
            // ... and remember the far end of the requested window, so the meter stays draggable
            // even when the channel has no EPG data and mpv reports no duration at all.
            _shell.ArchiveWindowEnd = plan.End;

            try
            {
                var key = UserDataStore.ComputeKey(ch, plan.RawUrl);
                _shell.UserDataStore.AddOrUpdateHistory(new HistoryItem
                {
                    Key = key,
                    Name = ch.Name,
                    Logo = ch.Logo,
                    Group = ch.Group,
                    SourceUrl = plan.RawUrl,
                    PlayType = "timeshift"
                });
                RequestHistoryRefresh?.Invoke();
            }
            catch { }
        }

        /// <summary>Test seam: replaces the playlist refresh in TryRefreshArchiveAndRetryAsync.</summary>
        internal Func<string, System.Threading.Tasks.Task<bool>>? RefreshPlaylistOverride { get; set; }

        /// <summary>
        /// Opt-in T-07: a 502 redirect-limit failure inside the learned window for a source with
        /// recent confirmed live playback may be an expired archive signature. Refresh the M3U
        /// playlist once and retry only when the rebuilt archive URL actually changed; otherwise
        /// return false so the caller records the range failure and shows the no-archive notice.
        /// </summary>
        public async System.Threading.Tasks.Task<bool> TryRefreshArchiveAndRetryAsync(
            Channel? failedChannel, DateTime start, string failedUrl, bool keepTimeshiftMode)
        {
            var archiveTag = keepTimeshiftMode ? "[Timeshift]" : "[Replay]";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (AppSettings.Current.Optimizations?.EnableArchiveWindowGuard != true) return false;
                if (_archiveSignatureRetried) return false;
                if (_shell.PlayerEngine == null || failedChannel == null || start == default || string.IsNullOrWhiteSpace(failedUrl)) return false;
                if (!LibmpvIptvClient.Services.ArchiveSignatureRetry.ShouldRefreshAndRetry(
                        LibmpvIptvClient.Services.ArchiveFailureKind.OutOfRangeOrNoArchive,
                        LibmpvIptvClient.Services.ArchiveSignatureRetry.HasRecentPlayableEvidence(_shell.UserDataStore, failedChannel, DateTime.UtcNow),
                        _archiveSignatureRetried))
                    return false;

                var playlistUrl = _shell.CurrentSourceUrl;
                if (string.IsNullOrWhiteSpace(playlistUrl)) return false;

                bool refreshedOk;
                if (RefreshPlaylistOverride != null)
                {
                    refreshedOk = await RefreshPlaylistOverride(playlistUrl!);
                }
                else
                {
                    await _shell.ForceRefreshChannels(playlistUrl!);
                    refreshedOk = _shell.LastChannelLoadSucceeded;
                }
                if (!refreshedOk)
                {
                    Logger.Warn($"{archiveTag} M3U 刷新失败，不重试 channel={failedChannel.Name} start={start:yyyy-MM-dd HH:mm:ss} elapsed={sw.ElapsedMilliseconds}ms");
                    return false;
                }

                var refreshed = FindRefreshedChannel(failedChannel);
                if (refreshed == null)
                {
                    Logger.Warn($"{archiveTag} M3U 刷新后未找到原频道，不重试 channel={failedChannel.Name} elapsed={sw.ElapsedMilliseconds}ms");
                    return false;
                }
                if (!string.Equals(_shell.CurrentUrl ?? "", failedUrl, StringComparison.Ordinal))
                    return false; // user moved on while the playlist was refreshing

                var plan = BuildArchiveStartPlan(refreshed, start, keepTimeshiftMode);
                if (plan == null) return false;
                if (!LibmpvIptvClient.Services.ArchiveSignatureRetry.IsUrlChanged(failedUrl, plan.RawUrl))
                {
                    Logger.Warn(
                        $"{archiveTag} M3U 刷新后归档地址未变化，按无存档处理 channel={failedChannel.Name} start={start:yyyy-MM-dd HH:mm:ss} elapsed={sw.ElapsedMilliseconds}ms reason=url_unchanged");
                    return false;
                }

                _archiveSignatureRetried = true;
                Logger.Info(
                    $"{archiveTag} M3U 刷新后归档地址已变化，重试一次 channel={failedChannel.Name} start={start:yyyy-MM-dd HH:mm:ss} elapsed={sw.ElapsedMilliseconds}ms");
                ExecuteArchiveStart(refreshed, start, keepTimeshiftMode, plan, "");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn($"{archiveTag} 刷新 M3U 并重试异常 channel={failedChannel?.Name ?? ""} start={start:yyyy-MM-dd HH:mm:ss} elapsed={sw.ElapsedMilliseconds}ms: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        Channel? FindRefreshedChannel(Channel failed)
        {
            var channels = _shell.Channels;
            if (channels == null || channels.Count == 0) return null;
            var key = UserDataStore.ComputeChannelKey(failed);
            var byKey = channels.FirstOrDefault(c => c != null && string.Equals(UserDataStore.ComputeChannelKey(c), key, StringComparison.Ordinal));
            if (byKey != null) return byKey;
            if (!string.IsNullOrWhiteSpace(failed.TvgId))
            {
                var tvgId = failed.TvgId.Trim();
                var byTvg = channels.FirstOrDefault(c => c != null && string.Equals((c.TvgId ?? "").Trim(), tvgId, StringComparison.OrdinalIgnoreCase));
                if (byTvg != null) return byTvg;
            }
            var name = (failed.Name ?? "").Trim();
            if (name.Length == 0) return null;
            return channels.FirstOrDefault(c => c != null && string.Equals((c.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Applies a timeline meter release. The value is seconds counted from the meter's own minimum,
        /// which means three different things: seconds inside the timeshift buffer while timeshifting,
        /// seconds inside the loaded archive stream in replay, and seconds inside the live stream
        /// otherwise. Only the last one can go to mpv directly - its time-pos is relative to the start of
        /// whatever stream is loaded, which is the live edge only for live playback. Both timeline hosts
        /// (windowed bar and fullscreen overlay) route their release through here so the conversions
        /// cannot drift apart again.
        /// </summary>
        public void SeekToMeterValue(double value)
        {
            var secs = Math.Max(0, value);

            if (_shell.IsTimeshiftActive && _shell.CurrentChannel != null)
            {
                var target = _shell.TimeshiftMin.AddSeconds(secs);
                // The buffer only holds what has already aired, so a drag past its right edge would ask
                // the relay for a slot it cannot serve yet. TimeshiftMax is default(DateTime) until the
                // first buffer report arrives, and then there is nothing to clamp against.
                if (_shell.TimeshiftMax > _shell.TimeshiftMin && target > _shell.TimeshiftMax) target = _shell.TimeshiftMax;
                _shell.TimeshiftCursorSec = Math.Max(0, (target - _shell.TimeshiftMin).TotalSeconds);
                _shell.TimeshiftStart = target;
                Logger.Info($"[Timeshift] 时间轴定位 target={target:yyyy-MM-dd HH:mm:ss} cursor={_shell.TimeshiftCursorSec:0.###}s channel={_shell.CurrentChannel.Name} value={secs:0.###}s");
                PlayCatchupAt(_shell.CurrentChannel, target, keepTimeshiftMode: true);
                return;
            }

            if (_shell.PlaybackMode == PlaybackMode.Replay && _shell.CurrentChannel != null
                && _shell.TryGetArchiveInterval(out var intervalStart, out var intervalEnd))
            {
                // The meter is interval relative in replay: the shell computes it as "wall clock of the
                // playing frame minus the interval start", so the inverse is the interval start plus the
                // value. It stays correct after a seek because the value already carries the distance
                // between the stream anchor (PlaybackFocusTime) and the interval start. A relay served
                // archive (RTSP/PLTV playseek) cannot be seeked inside mpv, so a replay drag must always
                // re-request the url - before, a channel without EPG data fell through to a relative mpv
                // seek and the drag did nothing at all.
                var target = intervalStart.AddSeconds(secs);
                if (target >= intervalEnd) target = intervalEnd.AddSeconds(-1);
                if (target < intervalStart) target = intervalStart;
                Logger.Info($"[Replay] 时间轴定位 target={target:yyyy-MM-dd HH:mm:ss} channel={_shell.CurrentChannel.Name} value={secs:0.###}s");
                PlayCatchupAt(_shell.CurrentChannel, target);
                return;
            }

            Logger.Debug($"[Playback] 直播进度定位 target={secs:0.###}s channel={_shell.CurrentChannel?.Name ?? ""}");
            _shell.PlayerEngine?.SeekAbsolute(secs);
        }

        /// <summary>
        /// Appends the user's extra playback query parameters (issue #13, e.g. rtp2httpd's
        /// "r2h-seek-mode=range(UTC+8/3600)") to a url that is about to be handed to the player.
        /// </summary>
        string ApplyExtraPlaybackQuery(string url)
            => Helpers.UrlQueryHelper.AppendQuery(url, AppSettings.Current?.HttpHeaders?.ExtraPlaybackQuery);

        private string ProcessUrlPlaceholders(string url, DateTime start, DateTime end, bool appendEpgTime)
            => LibmpvIptvClient.Services.UrlPlaceholderExpander.Expand(url, start, end, appendEpgTime);

        /// <summary>
        /// Debug-only: asks the relay what it thinks of an archive url before mpv opens it, so a stream that
        /// stays black can be told apart from a url the server refuses. Outside the debug mode this does
        /// nothing at all (no extra traffic, no delay).
        /// </summary>
        void ProbeArchiveUrl(string url)
        {
            try
            {
                if (!Logger.IsLevelEnabled(LogLevel.Debug)) return;
                if (url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase))
                {
                    var verdict = LibmpvIptvClient.Services.RtspUrlProbe.Describe(url);
                    Logger.Debug($"[Probe] 归档 RTSP 探测: {verdict}");
                    return;
                }
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    // Debug-only read-only observation (A-03): records HTTP status chains such as
                    // 502/409 for later archive-window evidence; normal playback sends no probe.
                    var httpVerdict = LibmpvIptvClient.Services.HttpArchiveProbe.Describe(url);
                    Logger.Debug($"[Probe] 归档 HTTP 探测: {httpVerdict}");
                }
            }
            catch { }
        }

        private Channel? _lastArchiveOwner;
        private string? _lastArchiveUrl;

        private void RememberArchiveOwner(Channel? owner, string rawUrl)
        {
            _lastArchiveOwner = owner;
            _lastArchiveUrl = rawUrl;
        }

        /// <summary>
        /// Opt-in S2-11 duplicate suppression (T-05): returns true only when a previously confirmed
        /// request for the same channel + source + start minute is still inside the five-minute window.
        /// The key is returned when duplicate checking is active so callers can remember it as pending
        /// until playback actually starts.
        /// </summary>
        bool ShouldSkipDuplicateArchiveRequest(Channel? ch, DateTime start, bool keepTimeshiftMode, out string key)
        {
            key = "";
            if (ch == null || AppSettings.Current.Optimizations?.EnableArchiveWindowGuard != true) return false;
            var sourceUrl = ch.Tag?.Url ?? ch.Sources?.FirstOrDefault(s => s != null && !string.IsNullOrWhiteSpace(s.Url))?.Url ?? "";
            key = LibmpvIptvClient.Services.ArchiveRequestDedup.ComposeKey(
                LibmpvIptvClient.Services.UserDataStore.ComputeChannelKey(ch), sourceUrl, start, keepTimeshiftMode);
            if (!_archiveRequestDedup.IsDuplicate(key, DateTime.UtcNow)) return false;
            var archiveTag = keepTimeshiftMode ? "[Timeshift]" : "[Replay]";
            Logger.Info($"{archiveTag} 5 分钟内重复的归档请求，命中确认缓存不重发 channel={ch.Name} start={start:yyyy-MM-dd HH:mm} keepTimeshift={keepTimeshiftMode}");
            return true;
        }

        /// <summary>
        /// Opt-in S2-09 local range guard: blocks future or out-of-window archive starts before any
        /// URL is built or handed to mpv. With the switch off it always allows the legacy path.
        /// </summary>
        bool AllowArchiveStart(Channel? ch, DateTime start, bool keepTimeshiftMode)
        {
            if (ch == null || AppSettings.Current.Optimizations?.EnableArchiveWindowGuard != true) return true;
            var archiveTag = keepTimeshiftMode ? "[Timeshift]" : "[Replay]";
            var configuredHours = keepTimeshiftMode
                ? AppSettings.Current.Timeshift?.DurationHours ?? 6
                : AppSettings.Current.Replay?.DurationHours ?? 72;
            var effectiveHours = LibmpvIptvClient.Services.ArchiveWindowMemory.GetEffectiveHours(
                _shell.UserDataStore, ch, configuredHours, DateTime.UtcNow);
            if (effectiveHours <= 0)
            {
                var sourceKey = "UI_Replay_Error_SourceUnsupported";
                var sourceFallback = "当前源不支持回看";
                string sourceMessage;
                try { sourceMessage = LibmpvIptvClient.Helpers.ResxLocalizer.Get(sourceKey, sourceFallback); }
                catch { sourceMessage = sourceFallback; }
                Logger.Warn($"{archiveTag} 本地拦截无回看源请求 channel={ch.Name} start={start:yyyy-MM-dd HH:mm:ss} keepTimeshift={keepTimeshiftMode} reason=source_unsupported");
                try { LibmpvIptvClient.Services.ToastService.ShowSimple(LibmpvIptvClient.Services.ToastKind.Error, ch.Name, sourceMessage, ch.Logo, 5000); }
                catch { }
                return false;
            }

            var budgetHours = Math.Max(1, (int)Math.Floor(effectiveHours));
            var verdict = ArchiveRequestGuard.Validate(start, DateTime.Now, budgetHours);
            if (verdict == ArchiveGuardVerdict.Allowed) return true;

            var future = verdict == ArchiveGuardVerdict.Future;
            var key = future ? "UI_Optimizations_ArchiveGuardFuture" : "UI_Optimizations_ArchiveGuardOld";
            var fallback = future ? "该节目还未开始，暂不能回看" : "该时间点超出已配置的可回看范围";
            string message;
            try { message = LibmpvIptvClient.Helpers.ResxLocalizer.Get(key, fallback); }
            catch { message = fallback; }
            Logger.Warn($"{archiveTag} 本地拦截越界请求 channel={ch.Name} start={start:yyyy-MM-dd HH:mm:ss} keepTimeshift={keepTimeshiftMode} reason={verdict} window={configuredHours}h effective={effectiveHours:0.#}h");
            try { LibmpvIptvClient.Services.ToastService.ShowSimple(LibmpvIptvClient.Services.ToastKind.Error, ch.Name, message, ch.Logo, 5000); }
            catch { }
            return false;
        }

        /// <summary>
        /// Opt-in no-audio recovery: reload the current live or archive item once with a forced
        /// lavf probe budget. Returns false (and clears the override) for unsupported modes.
        /// </summary>
        public bool RetryPlaybackWithProbe(string probeSize, string analyzeDuration)
        {
            if (_shell.PlayerEngine == null || _shell.CurrentChannel == null || string.IsNullOrWhiteSpace(_shell.CurrentUrl))
                return false;
            try
            {
                _shell.PlayerEngine.SetProbeOverride(probeSize, analyzeDuration);
                // The explicit recovery tier wins over any remembered tier for this reload.
                _skipRememberedProbeTier = true;
                try
                {
                    if (_shell.PlaybackMode == PlaybackMode.Replay || _shell.PlaybackMode == PlaybackMode.Timeshift)
                        return RetryArchivePlayback();
                    if (_shell.PlaybackMode == PlaybackMode.Live)
                    {
                        _suppressPrefetchOnce = true;
                        try { PlayChannel(_shell.CurrentChannel); }
                        finally { _suppressPrefetchOnce = false; }
                        return true;
                    }
                }
                finally
                {
                    _skipRememberedProbeTier = false;
                }
                _shell.PlayerEngine.SetProbeOverride(null, null);
                return false;
            }
            catch (Exception ex)
            {
                try { _shell.PlayerEngine.SetProbeOverride(null, null); } catch { }
                Logger.Warn($"[Probe] 重开播放失败 channel={_shell.CurrentChannel?.Name ?? ""} mode={_shell.PlaybackMode}: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Re-issues the URL for an archive first-frame retry. The credential is re-minted for the
        /// channel that originally opened the archive (history replay may differ from CurrentChannel);
        /// a protected archive whose owner/credential cannot be resolved is not retried.
        /// </summary>
        public bool RetryArchivePlayback()
        {
            if (_shell.PlayerEngine == null) return false;
            var raw = _shell.CurrentUrl;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            if (!TryResolveArchiveResumeUrl(raw, out var signedUrl)) return false;
            _shell.PlayerEngine.SetPlaybackBufferMode(PlaybackCacheProfiles.ForPlaybackModeName(_shell.PlaybackMode.ToString()));
            if (AppSettings.Current.Optimizations?.EnableCachePhaseOverlay == true)
                _shell.PlayerEngine.SetPlaybackPhase(PlaybackPhase.Recovering);
            _shell.PlayerEngine.Play(signedUrl);
            return true;
        }

        /// <summary>Re-issues an archive URL for a rebuilt player or a first-frame retry.</summary>
        public bool TryResolveArchiveResumeUrl(string raw, out string signedUrl)
        {
            signedUrl = "";
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var owner = string.Equals(_lastArchiveUrl, raw, StringComparison.Ordinal) ? _lastArchiveOwner : _shell.CurrentChannel;
            var resolved = GatewayPlaybackPolicy.ResolveForChannel(owner, raw);
            if (resolved.IsBlocked)
            {
                var archiveTag = _shell.PlaybackMode == PlaybackMode.Timeshift ? "[Timeshift]" : "[Replay]";
                Logger.Warn($"{archiveTag} 归档重试被拦截 reason=protected_gateway_credential channel={owner?.Name ?? ""} mode={_shell.PlaybackMode}");
                return false;
            }
            signedUrl = resolved.Url;
            return true;
        }

        /// <summary>
        /// Resolves the url used for replay/timeshift playback through
        /// <see cref="LibmpvIptvClient.Services.ArchiveUrlBuilder"/>: the per-channel catchup-source
        /// first, then the global replay format, then the global timeshift format. The initial replay
        /// and every later seek share this, otherwise a channel without catchup-source can be opened
        /// for replay but never seeked.
        /// </summary>
        string? ResolveArchiveUrl(Channel? ch)
        {
            if (ch == null) return null;

            // Opt-in T-06 source follow: prefer a same-name entry carrying catchup-source when the
            // current entry has none, so archive playback uses the RTSP unicast variant instead of
            // the live multicast source. Live playback keeps the original channel/source untouched.
            var target = ch;
            if (AppSettings.Current.Optimizations?.EnableArchiveWindowGuard == true
                && string.IsNullOrWhiteSpace(ch.CatchupSource)
                && !LibmpvIptvClient.Services.ArchiveUrlBuilder.HasPerSourceCatchupMetadata(ch))
            {
                try
                {
                    var choice = LibmpvIptvClient.Services.ArchiveSourceSelector.Select(ch, _shell.Channels);
                    if (choice.HasValue && choice.Value.UsedSibling)
                    {
                        target = LibmpvIptvClient.Services.ArchiveSourceSelector.BuildArchiveView(ch, choice.Value);
                        Logger.Debug(
                            $"[Source] 归档源跟随：使用带 catchup-source 的同名源 channel={ch.Name} source={choice.Value.Source?.Name ?? ""} url={choice.Value.Source?.Url ?? ""}");
                    }
                }
                catch { target = ch; }
            }

            var replay = AppSettings.Current.Replay;
            var timeshift = AppSettings.Current.Timeshift;
            return LibmpvIptvClient.Services.ArchiveUrlBuilder.ResolveArchiveUrl(
                target,
                target.Tag,
                replay.Enabled ? replay.UrlFormat : null,
                timeshift.Enabled ? timeshift.UrlFormat : null,
                AppSettings.Current?.HttpHeaders?.Rtp2httpdTimezoneEnabled == true);
        }

        public void JumpToChannelByIdOrName(string id, string name)
        {
            try
            {
                if (_shell.Channels == null || _shell.Channels.Count == 0) return;
                Channel? target = null;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    target = _shell.Channels.FirstOrDefault(c => string.Equals(c?.TvgId ?? "", id, StringComparison.OrdinalIgnoreCase)
                                                        || string.Equals(c?.Id ?? "", id, StringComparison.OrdinalIgnoreCase));
                }
                if (target == null && !string.IsNullOrWhiteSpace(name))
                {
                    target = _shell.Channels.FirstOrDefault(c => string.Equals(c?.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
                }
                if (target != null) PlayChannel(target);
            }
            catch { }
        }
    }
}
