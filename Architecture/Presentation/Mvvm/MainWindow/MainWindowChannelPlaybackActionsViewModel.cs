using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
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

        public void PlayChannel(Channel ch, IEnumerable<EpgProgram>? epgItems = null, bool viaZap = false)
        {
            if (_shell.PlayerEngine == null || ch == null || _shell.UserDataStore == null) return;

            _shell.PlayerEngine.SetVodMode(false);

            // Restore the stream variant the user picked for this channel before (the call itself skips
            // the channel that is already playing, so an automatic degrade is never undone here).
            _shell.ApplyRememberedChannelSource(ch);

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

                try
                {
                    var neighbors = new List<string> { url };
                    if (_shell.CurrentSources != null && _shell.CurrentSources.Count > 0)
                    {
                        foreach (var s in _shell.CurrentSources)
                            if (!string.IsNullOrWhiteSpace(s?.Url)) neighbors.Add(s.Url);
                    }
                    DnsPrefetcher.PrefetchForUrls(neighbors);
                    ConnectionPreheater.PreheatForUrls(neighbors);
                }
                catch { }

                string streamType = "Unicast";
                if (_shell.SourceLoader.IsMulticast(url)) streamType = "Multicast";
                else if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) streamType = "LocalFile";
                else if (src.Name.Contains("组播")) streamType = "Multicast(Proxy)";
                else if (src.Name.Contains("单播")) streamType = "Unicast(Proxy)";

                LibmpvIptvClient.Diagnostics.Logger.Info($"[Live] 开始直播播放 - 频道: {ch.Name}, 类型: {streamType}, URL: {url}");

                try
                {
                    _shell.PlayerEngine.SetPropertyString("cache", "yes");
                    _shell.PlayerEngine.SetPropertyString("demuxer-max-bytes", AppSettings.Current.DemuxerMaxBytesMiB + "MiB");
                    _shell.PlayerEngine.SetPropertyString("demuxer-max-back-bytes", AppSettings.Current.DemuxerMaxBackBytesMiB + "MiB");
                    _shell.PlayerEngine.SetPropertyString("cache-pause", "no");
                    _shell.PlayerEngine.SetPropertyString("force-seekable", "yes");
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Live] mpv properties set: cache=yes, demuxer-max-bytes={AppSettings.Current.DemuxerMaxBytesMiB}MiB, demuxer-max-back-bytes={AppSettings.Current.DemuxerMaxBackBytesMiB}MiB");
                }
                catch (Exception ex)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Live] Failed to set mpv properties: {ex.Message}");
                }

                _shell.CurrentChannel = ch;
                try { PlaybackStarting?.Invoke(ch); } catch { }
                _shell.ArchiveWindowEnd = null;   // live playback has no archive window behind the meter
                _shell.CurrentSources = _shell.SourceLoader.BuildSourcesForChannel(ch, _shell.Channels);
                _shell.CurrentUrl = url;

                _sourceTimeoutTimer.Stop();
                _degradeRetried = false;
                _singleSourceRetryDone = false;
                _sourceTimeoutTimer.Interval = TimeSpan.FromSeconds(Math.Max(1, AppSettings.Current.SourceTimeoutSec));
                _sourceTimeoutTimer.Start();

                var isMulticastWithFcc = AppSettings.Current.FccPrefetchCount > 0 && _shell.SourceLoader.IsMulticast(url);
                if (viaZap)
                {
                    // Fast zap: if the target is exactly the neighbor mpv already prefetched,
                    // switch through the playlist (near-instant, no network wait).
                    bool zapHit = _shell.PlayerEngine.SwitchToPrefetchedNext(url);
                    if (!zapHit)
                    {
                        if (isMulticastWithFcc)
                            _shell.PlayerEngine.LoadWithPrefetch(url, BuildFccNeighborUrls(ch));
                        else
                            url = ApplyExtraPlaybackQuery(url);
            _shell.PlayerEngine.Play(url);
                    }
                    else
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Info($"[Live] Fast zap via mpv prefetch: {ch.Name} {url}");
                        // Arm a one-shot verification: playlist-next could silently fail, and
                        // we do not want to wait for the 5s source timeout in that case.
                        _zapVerifyChannel = ch;
                        _zapVerifyUrl = url;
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
                    _shell.PlayerEngine.LoadWithPrefetch(url, BuildFccNeighborUrls(ch));
                }
                else
                {
                    url = ApplyExtraPlaybackQuery(url);
            _shell.PlayerEngine.Play(url);
                }

                // Channel-scoped health probe (NO full-list scan): only the playing channel's
                // own sources are checked, in the background with a small delay so mpv startup
                // is never contended (respects EnableSourceHealthScan + 1~100 concurrency).
                try { LibmpvIptvClient.Services.SourceHealthService.Instance.ProbeChannelSourcesAsync(ch); } catch { }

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

                try
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info("[Live] 请求显示视频画面");
                    RequestVideoShow?.Invoke();
                    _shell.DispatchPlaybackEvent(new StartLivePlayback(
                        ch.TvgId ?? ch.Id ?? ch.Name ?? "",
                        _shell.CurrentPlayingProgram,
                        url));
                }
                catch (Exception ex)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Error($"[Live] RequestVideoShow error: {ex.Message}");
                }

                RequestEpgReload?.Invoke(ch, null);
            }
            else
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Live] PlayChannel skipped: ch.Tag is not Source (ch.Tag={(ch.Tag == null ? "null" : ch.Tag.GetType().Name)}, ch.Name={ch.Name}, ch.Id={ch.Id})");
            }
        }

        private void OnSourceTimeout(object? sender, EventArgs e)
        {
            _sourceTimeoutTimer.Stop();
            if (_shell.PlayerEngine == null || _shell.CurrentChannel == null || _shell.CurrentSources == null) return;

            var t = _shell.PlayerEngine.GetTimePos();
            if (t.HasValue && t.Value > 0) return;

            // Issue #50: a channel with a single source (typically a udp multicast group) used to be
            // dropped silently here. Reload once instead: the first attempt can fail while the socket
            // of the previously tuned group on a shared port (5140) is still draining.
            if (_shell.CurrentSources.Count <= 1)
            {
                RetrySingleSourceOnce();
                return;
            }

            var currentUrl = _shell.SourceLoader.SanitizeUrl(_shell.CurrentChannel.Tag is Source src ? src.Url : "");

            // Log all source health statuses
            var healthSummary = string.Join(", ", _shell.CurrentSources
                .Select(s => $"{s.Name ?? ShortenUrl(s.Url)}={s.IsHealthy}({s.LatencyMs}ms)"));
            LibmpvIptvClient.Diagnostics.Logger.Warn($"[Source] Auto-degrade for {_shell.CurrentChannel.Name}. Health: {healthSummary}");

            // Try to find the first healthy source, preferring the one after the current
            var sources = _shell.CurrentSources;
            Source? healthySource = null;

            // First pass: healthy sources after current index
            for (int i = 1; i < sources.Count; i++)
            {
                var idx = (sources.IndexOf(_shell.CurrentChannel.Tag ?? sources[0]) + i) % sources.Count;
                if (sources[idx].IsHealthy)
                {
                    healthySource = sources[idx];
                    break;
                }
            }

            // Fallback: any healthy source
            healthySource ??= sources.FirstOrDefault(s => s.IsHealthy);

            if (healthySource != null)
            {
                var logMsg = healthySource.Url != currentUrl
                    ? $"[Source] Health-aware switch: {currentUrl} → {healthySource.Url ?? healthySource.Name}"
                    : $"[Source] Health check passed, continuing: {currentUrl}";
                LibmpvIptvClient.Diagnostics.Logger.Warn(logMsg);
                _shell.CurrentChannel.Tag = healthySource;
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
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Source] Probe still in flight, retrying auto-degrade in {retrySec}s");
                    return;
                }
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Source] All sources unreachable for {_shell.CurrentChannel.Name}, no more to switch to.");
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

            LibmpvIptvClient.Diagnostics.Logger.Warn(
                $"[Source] Single multicast source produced no frame, rebuilding once: {ch.Name} URL={url}");
            try
            {
                // Stop first so mpv closes the old demuxer/socket before the new group is joined;
                // the reload path then does playlist-clear + "loadfile replace" as well.
                _shell.PlayerEngine.Stop();
                PlayChannel(ch);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Source] Single source retry failed: {ex.Message}");
            }
            finally
            {
                // PlayChannel resets the flag, so re-arm the guard after the reload.
                _singleSourceRetryDone = true;
            }
        }

        private static string ShortenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "(空)";
            try { return new Uri(url).Host; } catch { return url.Length > 30 ? url.Substring(0, 30) + "..." : url; }
        }

        public void CheckPlaybackStarted(double timePos)
        {
            if (timePos <= 0) return;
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
                }
                if (onLiveZapTarget && _queuedZap != null)
                {
                    var q = _queuedZap;
                    var age = (DateTime.Now - _queuedZapAt).TotalMilliseconds;
                    if (age > ZapQueueExpiryMs)
                    {
                        _queuedZap = null; // stale intent: the user has moved on
                    }
                    else if (q == _shell.CurrentChannel)
                    {
                        _queuedZap = null; // already there
                    }
                    else if ((DateTime.Now - _lastZapAt).TotalMilliseconds >= ZapMinApplyGapMs)
                    {
                        _queuedZap = null;
                        _lastZapAt = DateTime.Now;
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

                bool switched;
                var path = engine.GetPropertyString("path");
                if (!string.IsNullOrWhiteSpace(path) &&
                    string.Equals(path.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    switched = true;
                }
                else
                {
                    // Fallback signal: the playlist position advanced past the pre-command value.
                    var posAfter = engine.GetPropertyLong("playlist-pos");
                    switched = _zapVerifyPosBefore.HasValue && posAfter.HasValue &&
                               posAfter.Value > _zapVerifyPosBefore.Value;
                }

                if (!switched)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Live] Fast zap verify failed (path={path ?? "null"}), direct load fallback: {url}");
                    if (AppSettings.Current.FccPrefetchCount > 0 && _shell.SourceLoader.IsMulticast(url))
                        engine.LoadWithPrefetch(url, BuildFccNeighborUrls(ch));
                    else
                        engine.Play(url);
                }
            }
            catch { }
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
            if ((now - _lastZapAt).TotalMilliseconds < ZapCoalesceMs)
            {
                // Still loading (or just requested) — remember the newest intent.
                _queuedZap = target;
                _queuedZapAt = now;
                return;
            }
            _lastZapAt = now;
            _queuedZap = null;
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
                return u;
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
                            if (!string.IsNullOrWhiteSpace(u)) list.Add(u!);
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
            
            _shell.PlayerEngine.SetVodMode(false);
            _shell.ClearRecordingPlayingIndicator();
            _shell.PlayerEngine.EnsureReadyForLoad();
            
            var url = ResolveArchiveUrl(ch);
            if (string.IsNullOrEmpty(url)) return;

            try
            {
                if (_shell.IsTimeshiftActive) _shell.IsTimeshiftActive = false;
                
                url = ProcessUrlPlaceholders(url, prog.Start, prog.End, AppSettings.Current.Replay.AppendEpgTime);
                try { url = LibmpvIptvClient.Services.UrlTimeRewriter.RewriteIfEnabled(AppSettings.Current, url, prog.Start, prog.End, false); } catch { }

                LibmpvIptvClient.Diagnostics.Logger.Info($"[Replay] 开始回看: {prog.Title} ({prog.Start:HH:mm}-{prog.End:HH:mm}), URL: {url}");
                url = ApplyExtraPlaybackQuery(url);
                ProbeArchiveUrl(url);
            _shell.PlayerEngine.Play(url);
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
                    var key = _shell.CurrentChannel != null ? UserDataStore.ComputeKey(_shell.CurrentChannel, url) : (prog.Title + "|" + url);
                    _shell.UserDataStore.AddOrUpdateHistory(new HistoryItem
                    {
                        Key = key,
                        Name = _shell.CurrentChannel?.Name ?? prog.Title,
                        Logo = _shell.CurrentChannel?.Logo ?? "",
                        Group = _shell.CurrentChannel?.Group ?? "",
                        SourceUrl = url,
                        PlayType = "catchup"
                    });
                    RequestHistoryRefresh?.Invoke();
                }
                catch { }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Replay] Playback failed: {ex.Message}");
            }
        }

        public void PlayUrlGeneric(string url, string playTypeLabel)
        {
            if (_shell.PlayerEngine == null) return;
            
            _shell.PlayerEngine.SetVodMode(false);
            url = ApplyExtraPlaybackQuery(url);
            _shell.PlayerEngine.Play(url);
            _shell.CurrentUrl = url;

            bool isReplay = playTypeLabel == "回放" || playTypeLabel == LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Playback", "回放") || playTypeLabel == "catchup";
            bool isTimeshift = playTypeLabel == "时移" || playTypeLabel == LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Timeshift", "时移") || playTypeLabel == "timeshift";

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

        /// <summary>
        /// Plays an aggregated VOD episode. The live retry/zap timers are stopped first, because they
        /// would otherwise treat the episode as a live stream and retry the last channel URL.
        /// </summary>
        public void PlayVodUrl(string url, string title, int episodeNumber)
        {
            if (_shell.PlayerEngine == null || string.IsNullOrWhiteSpace(url)) return;

            _sourceTimeoutTimer.Stop();
            _zapVerifyTimer.Stop();

            // VOD uses its own mpv profile (buffering instead of dropping frames) and must not inherit
            // the IPTV proxy parameters: applying them rewrites the CDN URL (and some CDNs then 404).
            // EnsureReadyForLoad clears a leftover pause/eof (e.g. the previous episode was paused) so the
            // new episode really starts instead of waiting for the user to press pause/play.
            _shell.PlayerEngine.SetVodMode(true);
            _shell.PlayerEngine.EnsureReadyForLoad();
            _shell.PlayerEngine.Play(url);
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

            var url = ResolveArchiveUrl(ch);
            if (string.IsNullOrEmpty(url))
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Replay] No catchup url for {ch?.Name}: channel has no catchup-source and no replay/timeshift format is configured");
                return;
            }

            try
            {
                _shell.MarkTimeshiftSeeked();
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
                
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Replay] Start Replay - Channel: {ch.Name}, Time: {start:yyyy-MM-dd HH:mm:ss}, URL: {url}");
                url = ApplyExtraPlaybackQuery(url);
                ProbeArchiveUrl(url);
            _shell.PlayerEngine.SetVodMode(false);
            _shell.PlayerEngine.Play(url);
                _shell.CurrentUrl = url;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Replay] After Play - CurrentPlayingProgram={_shell.CurrentPlayingProgram?.Title ?? "null"}");
                _shell.CurrentPlayingProgram = targetProgram ?? previousProgram;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Replay] After assignment - CurrentPlayingProgram={_shell.CurrentPlayingProgram?.Title ?? "null"}");
                if (!keepTimeshiftMode) _shell.IsTimeshiftActive = false;
                RequestVideoShow?.Invoke();

                if (keepTimeshiftMode)
                {
                    _shell.DispatchPlaybackEvent(new StartTimeshiftPlayback(
                        ch.TvgId ?? ch.Id ?? ch.Name ?? "",
                        start,
                        targetProgram,
                        url));
                }
                else
                {
                    _shell.DispatchPlaybackEvent(new StartReplayPlayback(
                        ch.TvgId ?? ch.Id ?? ch.Name ?? "",
                        targetProgram,
                        url));
                }

                // Anchor the playback position to the requested start time: mpv's time-pos is
                // relative to this instant, which is not necessarily the program start after a seek.
                _shell.PlaybackFocusTime = start;
                // ... and remember the far end of the requested window, so the meter stays draggable
                // even when the channel has no EPG data and mpv reports no duration at all.
                _shell.ArchiveWindowEnd = end;
                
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
                        PlayType = "timeshift"
                    });
                    RequestHistoryRefresh?.Invoke();
                }
                catch { }
            }
            catch { }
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
                try { LibmpvIptvClient.Diagnostics.Logger.Info($"时移定位到 {target:yyyy-MM-dd HH:mm:ss}"); } catch { }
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
                try { LibmpvIptvClient.Diagnostics.Logger.Info($"回看定位到 {target:yyyy-MM-dd HH:mm:ss}"); } catch { }
                PlayCatchupAt(_shell.CurrentChannel, target);
                return;
            }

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
                if (!LibmpvIptvClient.Diagnostics.Logger.DebugEnabled) return;
                if (!url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase)) return;

                var verdict = LibmpvIptvClient.Services.RtspUrlProbe.Describe(url);
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Replay] RTSP 探测: {verdict}");
            }
            catch { }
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

            var replay = AppSettings.Current.Replay;
            var timeshift = AppSettings.Current.Timeshift;
            return LibmpvIptvClient.Services.ArchiveUrlBuilder.ResolveArchiveUrl(
                ch,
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
