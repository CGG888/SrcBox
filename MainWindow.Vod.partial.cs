using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Windows.Dialogs;

namespace LibmpvIptvClient
{
    /// <summary>
    /// VOD glue: opens the detail dialog, resolves the playable URL through the coordinator and keeps
    /// the dock's now-playing strip in sync. Nothing here touches the live channel flow, except the
    /// explicit "back to live" action.
    /// </summary>
    public partial class MainWindow
    {
        VodPlaybackCoordinator? _vodCoordinator;
        readonly VodResumeStore _vodResumeStore = new();

        VodItem? _currentVodItem;
        VodSourceRef? _currentVodSource;
        Channel? _lastLiveChannelBeforeVod;
        int _currentVodLine;
        int _currentVodEpisode = 1;
        int _vodEpisodeCount;
        bool _vodIntroSeekApplied;
        bool _vodEndHandled;
        // Proxy startup fallback: when a proxied load failed to start (mpv went idle), retry the
        // same episode directly once instead of switching lines/sites with the proxy still enabled.
        bool _vodProxyAttempted;
        bool _vodDirectFallbackDone;
        DateTime _vodLoadStartedUtc;

        // ---- startup state machine (P1: buffering UI + watchdog, P2: recovery chain) ----
        const int VodStartTimeoutSeconds = 45;

        DispatcherTimer? _vodStartTimer;
        DateTime _vodStartDeadlineUtc;
        DateTime _vodStartupNoticeAtUtc;
        bool _vodStartupNoticeShown;
        bool _vodStartWatchdogFired;
        bool _vodStarted;
        bool _vodRecovering;
        int _vodRecoveryStage;
        string? _lastVodMediaUrl;
        string? _lastVodPageUrl;
        double? _vodPreviousEpisodePos;

        // Steady-state buffering hint: shows while mpv is paused for cache or the clock stops
        // advancing (seeking, stalling network) instead of only during the startup window.
        double _vodLastTickPos = -1;
        double _vodPrevTickPos = -1;
        // Freshest clock reported while the VOD episode is active, including paused ticks. The final
        // history write uses this instead of the stall-observation clock.
        double _vodLatestTickPos = -1;
        // Target of a seek that mpv has not reflected in time-pos yet (resume minute or intro skip).
        double _vodPendingJumpTarget = -1;
        DateTime _vodLastProgressUtc;
        bool _vodStallHintVisible;
        bool _vodExitHookInstalled;

        // ---- playback quality metrics / auto recovery ----
        readonly VodPlaybackMetrics _vodMetrics = new();
        bool _vodHeavyTierApplied;
        DateTime _vodLastAutoRecoveryUtc = DateTime.MinValue;

        // ---- HLS quality variants (master playlist) ----
        IReadOnlyList<VodHlsVariant> _vodHlsVariants = Array.Empty<VodHlsVariant>();
        string? _vodMasterUrl;
        int _vodSelectedQualityIndex = -1;

        // Resume bookkeeping: the store is keyed by title, so the episode/minute survives a switch to
        // another collection site. Saves are throttled to one write every few seconds.
        double _vodResumeSeekSeconds;
        bool _vodResumeSeekApplied;
        double _vodLastSavedPos = -1;
        DateTime _vodLastSavedUtc = DateTime.MinValue;
        bool _vodHistorySuppressedForCurrent;

        /// <summary>Creates the narrow VOD-only bridge used by the web player.</summary>
        internal Services.WebRemote.VodWeb.IVodDesktopHost CreateWebVodDesktopHost()
            => new WebVodDesktopHost(this);

        sealed class WebVodDesktopHost : Services.WebRemote.VodWeb.IVodDesktopHost
        {
            readonly MainWindow _owner;

            public WebVodDesktopHost(MainWindow owner)
            {
                _owner = owner;
            }

            T OnUi<T>(Func<T> action)
            {
                var dispatcher = _owner.Dispatcher;
                return dispatcher.CheckAccess() ? action() : dispatcher.Invoke(action);
            }

            bool IsVodActive()
                => _owner._shell.PlaybackMode == PlaybackMode.Vod
                   && _owner._currentVodItem != null
                   && _owner._currentVodSource != null;

            public Services.WebRemote.VodWeb.VodDesktopSnapshot GetSnapshot()
            {
                return OnUi(() =>
                {
                    var fullscreen = _owner._shell.WindowStateActions?.IsFullscreen ?? false;
                    if (!IsVodActive()) return new Services.WebRemote.VodWeb.VodDesktopSnapshot(false, false, 0, 0, "", 0, "", "", fullscreen);

                    var engine = _owner._shell.PlayerEngine;
                    var duration = engine?.GetPropertyDouble("duration") ?? 0;
                    var position = engine?.GetTimePos() ?? _owner._shell.CurrentTimePos;
                    if (!double.IsFinite(duration) || duration < 0) duration = 0;
                    if (!double.IsFinite(position) || position < 0) position = 0;
                    var item = _owner._currentVodItem!;
                    var episodeName = "";
                    var lineCount = 0;
                    var episodeCount = 0;
                    try
                    {
                        var groups = VodPlayUrlParser.Parse(item.PlayUrl);
                        lineCount = groups.Count;
                        if (groups.Count > 0)
                        {
                            var group = groups[Math.Clamp(_owner._currentVodLine, 0, groups.Count - 1)];
                            episodeCount = group.Episodes.Count;
                            var index = Math.Clamp(_owner._currentVodEpisode - 1, 0, Math.Max(0, group.Episodes.Count - 1));
                            if (group.Episodes.Count > index) episodeName = group.Episodes[index].Name;
                        }
                    }
                    catch { }
                    var snapshot = new Services.WebRemote.VodWeb.VodDesktopSnapshot(
                        true,
                        _owner._shell.IsPaused,
                        Math.Round(position, 3),
                        Math.Round(duration, 3),
                        item.Title,
                        _owner._currentVodEpisode,
                        episodeName,
                        _owner._currentVodSource!.SiteName,
                        fullscreen);
                    return snapshot with
                    {
                        Volume = Math.Round(_owner._shell.Volume, 1),
                        Muted = _owner._shell.IsMuted,
                        LineIndex = _owner._currentVodLine,
                        LineCount = lineCount,
                        EpisodeCount = episodeCount,
                        Year = item.Year ?? "",
                        TypeName = item.TypeName ?? "",
                        Area = item.Area ?? "",
                        Remarks = item.Remarks ?? "",
                        Description = item.Description ?? "",
                        Actors = item.Actor ?? "",
                        Directors = item.Director ?? "",
                        Favorite = _owner._shell.VodDock.FavoriteStore.IsFavorite(item.Title)
                    };
                });
            }

            public Services.WebRemote.VodWeb.VodDesktopContext? GetContext()
            {
                return OnUi(() =>
                {
                    if (!IsVodActive()) return null;
                    return new Services.WebRemote.VodWeb.VodDesktopContext(
                        _owner._currentVodItem!,
                        _owner._currentVodSource!,
                        _owner._currentVodLine,
                        _owner._currentVodEpisode);
                });
            }

            public bool SetVolume(double volume)
            {
                return OnUi(() =>
                {
                    if (!IsVodActive() || !double.IsFinite(volume)) return false;
                    var target = Math.Clamp(Math.Round(volume, 1), 0, 100);
                    _owner._shell.Volume = target;
                    _owner._shell.IsMuted = target <= 0;
                    return true;
                });
            }

            public bool ToggleMute()
            {
                return OnUi(() =>
                {
                    if (!IsVodActive()) return false;
                    _owner._shell.IsMuted = !_owner._shell.IsMuted;
                    return true;
                });
            }

            public async Task<bool> StepEpisodeAsync(int delta, CancellationToken cancellationToken)
            {
                if (delta == 0) return false;
                var state = OnUi(() =>
                {
                    if (!IsVodActive() || _owner._vodCoordinator == null) return (Ok: false, Item: (VodItem?)null, Source: (VodSourceRef?)null, Line: 0, Target: 0);
                    var item = _owner._currentVodItem!;
                    var source = _owner._currentVodSource!;
                    var line = _owner._currentVodLine;
                    var current = Math.Max(0, _owner._currentVodEpisode - 1);
                    var wanted = (long)current + delta;
                    var groups = VodPlayUrlParser.Parse(item.PlayUrl);
                    if (groups.Count == 0) return (Ok: false, Item: (VodItem?)null, Source: (VodSourceRef?)null, Line: 0, Target: 0);
                    line = Math.Clamp(line, 0, groups.Count - 1);
                    if (wanted < 0 || wanted >= groups[line].Episodes.Count) return (Ok: false, Item: (VodItem?)null, Source: (VodSourceRef?)null, Line: 0, Target: 0);
                    var target = (int)wanted;
                    return (Ok: true, Item: (VodItem?)item, Source: (VodSourceRef?)source, Line: line, Target: target);
                });
                if (!state.Ok || state.Item == null || state.Source == null) return false;
                var request = new VodPlaybackRequest(state.Item, state.Source, state.Line, state.Target, false);
                var result = await _owner._vodCoordinator!.ResolveEmbeddedAsync(request, cancellationToken).ConfigureAwait(false);
                if ((result.Outcome != VodPlayOutcome.Direct && result.Outcome != VodPlayOutcome.Extracted)
                    || string.IsNullOrWhiteSpace(result.MediaUrl)) return false;
                return OnUi(() =>
                {
                    if (!IsVodActive() || !ReferenceEquals(_owner._currentVodItem, state.Item)
                        || _owner._currentVodLine != state.Line || _owner._currentVodEpisode - 1 != state.Target - delta) return false;
                    _owner.StartVodPlayback(result);
                    return IsVodActive() && _owner._currentVodLine == state.Line && _owner._currentVodEpisode == state.Target + 1;
                });
            }

            public bool Start(VodPlaybackResult result)
            {
                return OnUi(() =>
                {
                    if (_owner._shell == null || result.Detail == null || string.IsNullOrWhiteSpace(result.MediaUrl)) return false;
                    _owner.StartVodPlayback(result);
                    return _owner._shell.PlaybackMode == PlaybackMode.Vod || _owner._currentVodItem != null;
                });
            }

            public bool Pause()
            {
                return OnUi(() =>
                {
                    if (!IsVodActive() || _owner._shell.IsPaused) return IsVodActive();
                    _owner._shell.IsPaused = true;
                    return true;
                });
            }

            public bool Resume()
            {
                return OnUi(() =>
                {
                    if (!IsVodActive()) return false;
                    if (_owner._shell.IsPaused) _owner._shell.IsPaused = false;
                    return true;
                });
            }

            public bool Seek(double seconds)
            {
                return OnUi(() =>
                {
                    if (!IsVodActive() || !double.IsFinite(seconds)) return false;
                    var engine = _owner._shell.PlayerEngine;
                    if (engine == null) return false;
                    var duration = engine.GetPropertyDouble("duration") ?? 0;
                    var target = Math.Max(0, seconds);
                    if (double.IsFinite(duration) && duration > 0) target = Math.Min(target, duration);
                    Diagnostics.Logger.Info($"[Vod] 进度定位 title={_owner._currentVodItem?.Title ?? ""} episode={_owner._currentVodEpisode} target={target:0.###}s duration={duration:0.###}s source=web-remote");
                    engine.SeekAbsolute(target);
                    return true;
                });
            }

            public bool Stop()
            {
                return OnUi(() =>
                {
                    if (!IsVodActive()) return false;
                    _owner._shell.PlaybackActions.TryStop(_owner._shell.PlayerEngine!);
                    _owner._shell.DispatchPlaybackEvent(new StopPlayback(false));
                    return true;
                });
            }

            public bool ToggleFullscreen()
            {
                return OnUi(() =>
                {
                    if (!IsVodActive()) return false;
                    var current = _owner._shell.WindowStateActions?.IsFullscreen ?? false;
                    _owner.ToggleFullscreenFromManager(!current);
                    return true;
                });
            }
        }

        void InitVodPlayback()
        {
            _vodCoordinator = new VodPlaybackCoordinator(VodAggregator.Instance, _vodResumeStore);

            _shell.VodDock.OpenDetailRequested += card =>
            {
                try { Dispatcher.InvokeAsync(() => OpenVodDetail(card.Item)); } catch { }
            };
            _shell.VodDock.NextEpisodeRequested += () =>
            {
                try { Dispatcher.InvokeAsync(() => _ = PlayNextVodEpisodeAsync()); } catch { }
            };
            _shell.VodDock.BackToLiveRequested += () =>
            {
                try { Dispatcher.InvokeAsync(BackToLiveFromVod); } catch { }
            };
            _shell.VodDock.ShowNowPlayingDetailRequested += () =>
            {
                try
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        var item = _shell.VodDock.NowPlayingItem;
                        if (item != null) OpenVodDetail(item);
                    });
                }
                catch { }
            };

            _shell.VodDock.HistoryRefreshRequested += () =>
            {
                try { Dispatcher.InvokeAsync(() => _shell.VodDock.SetHistory(_vodResumeStore.All())); } catch { }
            };
            _shell.VodDock.HistoryOpenRequested += historyItem =>
            {
                try { Dispatcher.InvokeAsync(() => OpenVodDetailFromHistory(historyItem)); } catch { }
            };
            _shell.VodDock.HistoryRemoveRequested += historyItem =>
            {
                try
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        _vodResumeStore.Clear(historyItem.Title);
                        if (_currentVodItem != null &&
                            string.Equals(
                                VodResumeStore.KeyFor(_currentVodItem.Title),
                                VodResumeStore.KeyFor(historyItem.Title),
                                StringComparison.Ordinal))
                        {
                            _vodHistorySuppressedForCurrent = true;
                            _vodResumeSeekSeconds = 0;
                            _vodResumeSeekApplied = true;
                            _vodPendingJumpTarget = -1;
                        }
                        _shell.VodDock.SetHistory(_vodResumeStore.All());
                    });
                }
                catch { }
            };

            _shell.VodPlaybackTick += OnVodPlaybackTick;
            _shell.RetryVodPlaybackRequested += RetryVodPlayback;
            _shell.PropertyChanged += OnShellPropertyChangedForVod;

            // Some exit paths (web remote, updater, startup failure) shut the application down without
            // going through the window's close handlers. Write the last VOD position there as well.
            if (!_vodExitHookInstalled)
            {
                _vodExitHookInstalled = true;
                try
                {
                    if (System.Windows.Application.Current != null)
                        System.Windows.Application.Current.Exit += (_, _) => SaveVodProgressOnExit();
                }
                catch { }
            }
        }

        void OnShellPropertyChangedForVod(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(MainShellViewModel.PlaybackMode)) return;
            if (_shell.PlaybackMode == PlaybackMode.Vod) return;
            if (_currentVodItem == null && !_shell.VodDock.IsVodPlaying) return;
            FinalizeVodSession();
        }

        /// <summary>
        /// Per-tick VOD housekeeping: skip the intro once per episode, and treat "inside the outro"
        /// or mpv's eof as the end of the episode. Auto-next then reuses the normal "next" path, so
        /// resume bookkeeping and the now-playing strip stay in sync.
        /// </summary>
        void OnVodPlaybackTick(double? timePos, double? duration)
        {
            try
            {
                if (_shell.PlaybackMode != PlaybackMode.Vod) return;
                if (!_shell.VodDock.IsVodPlaying || _currentVodItem == null) return;
                if (_shell.PlaybackNoticeVisible && _shell.PlaybackMode == PlaybackMode.Vod)
                    _shell.VodDock.RefreshBackdropPosters();

                // Remember every valid clock report before any pause/buffering/seek gating below.
                // Pausing or switching channels can end the session before the next tick arrives.
                var latestTick = timePos ?? 0;
                if (double.IsFinite(latestTick) && latestTick >= 0)
                {
                    _vodLatestTickPos = latestTick;
                    _vodPendingJumpTarget = VodProgressRules.AdvancePendingJumpTarget(_vodPendingJumpTarget, latestTick);
                }

                // First tick with an actively decoding new stream means the first frames arrived:
                // drop the startup watchdog without waiting on duration > 0 for live-paced HTTP-TS.
                if (!_vodStarted && HasVodPlaybackStarted(timePos, duration))
                {
                    _vodStarted = true;
                    EndVodStartupWatchdog();
                    Diagnostics.Logger.Info($"[Vod] 起播成功 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode} elapsed={(DateTime.UtcNow - _vodLoadStartedUtc).TotalMilliseconds:0}ms source=tick");
                }
                if (_vodStarted)
                {
                    SampleVodPlaybackMetrics();
                    MaybeAutoRecoverVodOnStutter();
                }

                // A proxied load that fails immediately makes mpv go idle while time-pos stays 0.
                // Retry the same episode direct once so a working direct source is not blocked.
                if (!_vodStarted && _vodProxyAttempted && !_vodDirectFallbackDone)
                {
                    var idle = _shell.PlayerEngine?.GetPropertyBool("idle-active") == true;
                    var elapsed = (DateTime.UtcNow - _vodLoadStartedUtc).TotalSeconds;
                    if (VodProxyFallbackRules.ShouldFallbackToDirect(
                            _vodProxyAttempted, _vodDirectFallbackDone, _vodStarted, elapsed, idle))
                    {
                        if (TryVodDirectFallback()) return;
                    }
                }

                var canAutoSeek = IsVodStreamFullySeekable();

                // Seek to the remembered minute once the stream actually produced frames; seeking
                // earlier would race the demuxer and get overwritten by the initial seek-to-zero.
                // Never seek unseekable or cache-only streams (e.g. RTSP-over-HTTP TS): mpv reports
                // seekable=yes + partially-seekable=yes when demuxer cache is enabled, and seeking
                // beyond the tiny live buffer pins time-pos to the tail and stalls playback.
                if (_vodStarted && _vodResumeSeekSeconds > 0 && !_vodResumeSeekApplied)
                {
                    _vodResumeSeekApplied = true;
                    var target = _vodResumeSeekSeconds;
                    _vodResumeSeekSeconds = 0;
                    var durVal = duration ?? 0;
                    if (canAutoSeek && durVal > 0 && target < durVal - 2 && (timePos ?? 0) < target - 3)
                    {
                        Diagnostics.Logger.Info($"[Vod] 续播定位 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode} target={target:0.###}s position={timePos ?? 0:0.###}s duration={durVal:0.###}s");
                        _vodPendingJumpTarget = target;
                        try { _shell.PlayerEngine?.SeekAbsolute(target); } catch { _vodPendingJumpTarget = -1; }
                    }
                    else
                    {
                        Diagnostics.Logger.Debug($"[Vod] 续播定位跳过 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode} target={target:0.###}s position={timePos ?? 0:0.###}s duration={durVal:0.###}s reason={(canAutoSeek ? "out_of_range" : "unseekable")}");
                    }
                }

                SaveVodProgressIfDue(timePos ?? 0);

                var settings = AppSettings.Current?.Vod;
                UpdateVodBufferHint(timePos ?? 0, duration ?? 0);
                if (settings == null) return;

                var pos = timePos ?? 0;
                var dur = duration ?? 0;
                if (dur <= 0 || pos < 0) return;

                // A backward jump (user seek back to the start, or replaying an episode) should re-arm
                // both the intro skip and the end-of-episode handling for the new position.
                if (_vodPrevTickPos >= 0 && pos < _vodPrevTickPos - 3)
                {
                    _vodIntroSeekApplied = false;
                    _vodEndHandled = false;
                }
                _vodPrevTickPos = pos;

                var skipEntry = _vodSkipStore.Find(_currentVodItem.Title);
                var introTarget = VodSkipPlaybackRules.GetIntroSeekTarget(skipEntry, pos, dur, _vodIntroSeekApplied);
                if (introTarget.HasValue)
                {
                    _vodIntroSeekApplied = true;
                    if (canAutoSeek && introTarget.Value < dur - 2)
                    {
                        Diagnostics.Logger.Info($"[Vod] 跳过片头 title={_currentVodItem.Title} episode={_currentVodEpisode} target={introTarget.Value:0.###}s position={pos:0.###}s duration={dur:0.###}s");
                        _vodPendingJumpTarget = introTarget.Value;
                        try { _shell.PlayerEngine?.SeekAbsolute(introTarget.Value); } catch { _vodPendingJumpTarget = -1; }
                        return;
                    }
                    Diagnostics.Logger.Debug($"[Vod] 跳过片头未执行 title={_currentVodItem.Title} episode={_currentVodEpisode} target={introTarget.Value:0.###}s duration={dur:0.###}s reason={(canAutoSeek ? "target_too_close_to_end" : "unseekable")}");
                }

                if (_vodEndHandled) return;

                var inOutro = canAutoSeek && VodSkipPlaybackRules.IsInOutro(skipEntry, pos, dur);
                var eof = _shell.PlayerEngine?.IsEofReached() == true;
                if (!inOutro && !eof) return;

                _vodEndHandled = true;
                Diagnostics.Logger.Info($"[Vod] 本集播放结束 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode} reason={(inOutro ? "outro" : "eof")} position={pos:0.###}s duration={dur:0.###}s autoNext={settings.AutoNextEpisode}");
                if (!settings.AutoNextEpisode) return;
                _ = PlayNextVodEpisodeAsync();
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 点播进度处理失败 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode}: {ex.Message}");
            }
        }

        /// <summary>Collects per-tick quality samples and upgrades the buffer tier for 4K streams.</summary>
        void SampleVodPlaybackMetrics()
        {
            try
            {
                var engine = _shell.PlayerEngine;
                if (engine == null) return;
                var now = DateTime.UtcNow;
                if (!_vodMetrics.HasFirstFrame)
                    _vodMetrics.MarkFirstFrame((now - _vodLoadStartedUtc).TotalMilliseconds);
                _vodMetrics.Sample(
                    engine.GetPropertyDouble("demuxer-cache-duration"),
                    engine.GetPropertyDouble("cache-speed"),
                    engine.GetPropertyBool("paused-for-cache") == true,
                    engine.GetPropertyLong("vo-drop-frame-count"),
                    now);
                if (!_vodHeavyTierApplied)
                {
                    var height = engine.GetPropertyDouble("height") ?? engine.GetPropertyDouble("video-params/h");
                    var bitrate = engine.GetPropertyDouble("video-bitrate");
                    if (VodPlaybackHealthRules.IsHighBitrate(height, bitrate))
                    {
                        _vodHeavyTierApplied = true;
                        // Setting the properties directly keeps IPlayerEngine unchanged for other implementations.
                        engine.SetPropertyString("demuxer-max-bytes", PlaybackCacheProfiles.VodHighMaxBytes);
                        engine.SetPropertyString("demuxer-max-back-bytes", PlaybackCacheProfiles.VodHighBackBytes);
                        engine.SetPropertyString("demuxer-readahead-secs", PlaybackCacheProfiles.VodHighReadaheadSecs.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                        Diagnostics.Logger.Info("[Vod] 检测到 4K/高码率，已切换到更大的 VOD 缓冲档位");
                    }
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Vod] 采集点播质量指标失败: {ex.Message}");
            }
        }

        bool HasAlternativeVodLine()
        {
            try
            {
                var item = _currentVodItem;
                if (item == null) return false;
                var groups = VodPlayUrlParser.Parse(item.PlayUrl);
                return groups.Count > 1 && _currentVodLine + 1 < groups.Count;
            }
            catch { return false; }
        }

        /// <summary>
        /// Sustained stutter (several cache underruns inside the window) on a title with another
        /// line triggers one conservative automatic line switch; a cooldown prevents switch loops.
        /// </summary>
        void MaybeAutoRecoverVodOnStutter()
        {
            try
            {
                if (_vodRecovering) return;
                var item = _currentVodItem;
                var source = _currentVodSource;
                if (item == null || source == null || _vodCoordinator == null) return;
                var now = DateTime.UtcNow;
                var underruns = _vodMetrics.UnderrunsWithin(now);
                var sinceLast = _vodLastAutoRecoveryUtc == DateTime.MinValue
                    ? -1
                    : (now - _vodLastAutoRecoveryUtc).TotalSeconds;
                var lowerQuality = VodHlsVariants.LowerVariantIndex(_vodHlsVariants, _vodSelectedQualityIndex);
                if (!VodPlaybackHealthRules.ShouldEscalate(underruns, sinceLast, HasAlternativeVodLine() || lowerQuality.HasValue, _vodRecovering)) return;
                _vodLastAutoRecoveryUtc = now;
                if (lowerQuality.HasValue)
                {
                    // Adaptive first step: drop to a lower bitrate variant before abandoning the line.
                    Diagnostics.Logger.Info($"[Vod] 持续卡顿（{underruns} 次缓冲不足），自动降低清晰度 -> {_vodHlsVariants[lowerQuality.Value].Label}");
                    SwitchVodQuality(lowerQuality.Value);
                    return;
                }
                Diagnostics.Logger.Info($"[Vod] 持续卡顿（{underruns} 次缓冲不足），尝试自动切换到下一条线路");
                _ = PlayVodForRecoveryAsync(NextLineRequest(item, source));
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Vod] 自动恢复处理失败: {ex.Message}");
            }
        }

        /// <summary>
        /// True only when the underlying VOD stream itself supports random seeking (not merely the
        /// local RAM demuxer cache). Unseekable HTTP MPEG-TS / RTSP-over-HTTP streams report
        /// seekable=yes alongside partially-seekable=yes whenever mpv's cache is enabled.
        /// </summary>
        bool IsVodStreamFullySeekable()
        {
            var engine = _shell.PlayerEngine;
            if (engine == null) return false;
            return VodSkipPlaybackRules.CanAutoSeek(
                engine.GetPropertyBool("seekable"),
                engine.GetPropertyBool("partially-seekable"));
        }

        /// <summary>
        /// Shows the buffering overlay after the first frames too: a drag on the progress bar or a
        /// network stall freezes time-pos (and sets paused-for-cache), which used to look like a
        /// broken seek. Hides as soon as the clock moves again.
        /// </summary>
        void UpdateVodBufferHint(double pos, double dur)
        {
            try
            {
                if (dur <= 0 || pos < 0 || _shell.IsPaused) return;

                var now = DateTime.UtcNow;
                if (_vodLastTickPos < 0)
                {
                    _vodLastTickPos = pos;
                    _vodLastProgressUtc = now;
                    return;
                }

                if (Math.Abs(pos - _vodLastTickPos) > 0.05)
                {
                    _vodLastTickPos = pos;
                    _vodLastProgressUtc = now;
                    if (_vodStallHintVisible) HideVodBufferHint();
                    return;
                }

                var pausedForCache = _shell.PlayerEngine?.GetPropertyBool("paused-for-cache") == true;
                var stalled = (now - _vodLastProgressUtc).TotalSeconds >= 1.5;
                if (!pausedForCache && !stalled) return;
                if (_vodStallHintVisible) return;
                // The startup loading page is owned by the playback notice until frames arrive.
                if (!_vodStarted) return;

                _vodStallHintVisible = true;
                _shell.VodDock.RefreshBackdropPosters();
                _shell.VodDock.VodBufferingText = Localize("Vod_Playback_BufferingHint", "网络较慢，正在缓冲…");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Vod] 更新缓冲提示失败: {ex.Message}");
            }
        }

        void HideVodBufferHint()
        {
            _vodStallHintVisible = false;
            // During the startup window the playback notice owns the loading page; it hides it when frames arrive.
            if (!_vodStarted) return;
            try { _shell.VodDock.VodBufferingText = string.Empty; } catch { }
        }

        /// <summary>
        /// Arms the 45 s "never started" watchdog and manages the poster loading page. On a fresh
        /// switch, showing the loading page is deferred by <see cref="VodStartupRules.StartupNoticeDelayMs"/>
        /// so fast LAN/IPTV sources transition directly without flashing a full-screen overlay; during
        /// recovery retries the loading page stays visible immediately to avoid flickering.
        /// </summary>
        void BeginVodStartupWatchdog()
        {
            try
            {
                _vodStarted = false;
                _vodStartWatchdogFired = false;
                var showImmediately = VodStartupRules.ShouldShowStartupNoticeImmediately(_vodRecovering, _vodRecoveryStage);
                _vodStartupNoticeShown = showImmediately;
                var now = DateTime.UtcNow;
                _vodStartupNoticeAtUtc = now.AddMilliseconds(VodStartupRules.StartupNoticeDelayMs);
                _vodStartDeadlineUtc = now.AddSeconds(VodStartTimeoutSeconds);

                if (showImmediately)
                {
                    _shell.VodDock.RefreshBackdropPosters();
                    _shell.BeginVodBufferingNotice();
                    _shell.VodDock.VodBufferingText = Localize("Vod_Playback_BufferingHint", "网络较慢，正在缓冲…");
                }
                else
                {
                    // Clear any leftover loading notice from an earlier episode; the full-screen poster
                    // loading page only appears if the new stream has not started after the grace window.
                    _shell.EndVodBufferingNotice();
                    _shell.VodDock.VodBufferingText = string.Empty;
                }

                var pollInterval = TimeSpan.FromMilliseconds(VodStartupRules.StartupPollIntervalMs);
                _vodStartTimer ??= new DispatcherTimer { Interval = pollInterval };
                _vodStartTimer.Interval = pollInterval;
                _vodStartTimer.Tick -= OnVodStartTimerTick;
                _vodStartTimer.Tick += OnVodStartTimerTick;
                _vodStartTimer.Start();
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 启动起播看门狗失败: {ex.Message}");
            }
        }

        void EndVodStartupWatchdog()
        {
            _vodStartupNoticeShown = false;
            try { _vodStartTimer?.Stop(); } catch { }
            try { _shell.EndVodBufferingNotice(); } catch { }
            try { _shell.VodDock.VodBufferingText = string.Empty; } catch { }
        }

        bool HasVodPlaybackStarted(double? timePos, double? duration)
        {
            var engine = _shell.PlayerEngine;
            if (engine == null) return false;
            var idleActive = engine.GetPropertyBool("idle-active") == true;
            var coreIdle = engine.GetPropertyBool("core-idle") == true;
            var activePath = engine.GetPropertyString("path");
            var loadAgeMs = (DateTime.UtcNow - _vodLoadStartedUtc).TotalMilliseconds;
            return VodStartupRules.HasPlaybackStarted(
                timePos,
                duration,
                loadAgeMs,
                idleActive,
                coreIdle,
                _lastVodMediaUrl,
                activePath,
                _vodPreviousEpisodePos);
        }

        void OnVodStartTimerTick(object? sender, EventArgs e)
        {
            if (!_shell.VodDock.IsVodPlaying || _vodStarted)
            {
                EndVodStartupWatchdog();
                return;
            }

            var now = DateTime.UtcNow;
            var engine = _shell.PlayerEngine;
            if (engine != null && HasVodPlaybackStarted(engine.GetTimePos(), engine.GetDuration()))
            {
                _vodStarted = true;
                EndVodStartupWatchdog();
                Diagnostics.Logger.Info($"[Vod] 起播成功 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode} elapsed={(DateTime.UtcNow - _vodLoadStartedUtc).TotalMilliseconds:0}ms source=watchdog");
                return;
            }

            var elapsedMs = (now - _vodLoadStartedUtc).TotalMilliseconds;
            if (VodStartupRules.ShouldShowStartupNotice(_vodRecovering, _vodRecoveryStage, _vodStartupNoticeShown, elapsedMs))
            {
                _vodStartupNoticeShown = true;
                _shell.VodDock.RefreshBackdropPosters();
                _shell.BeginVodBufferingNotice();
                _shell.VodDock.VodBufferingText = Localize("Vod_Playback_BufferingHint", "网络较慢，正在缓冲…");
            }

            if (now < _vodStartDeadlineUtc) return;
            if (_vodStartWatchdogFired) return;

            _vodStartWatchdogFired = true;
            Diagnostics.Logger.Warn($"[Vod] 起播超时 watchdog title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode} site={_currentVodSource?.SiteName ?? ""} elapsed={(now - _vodLoadStartedUtc).TotalSeconds:0.#}s timeout={VodStartTimeoutSeconds}s");
            try { _vodStartTimer?.Stop(); } catch { }
            _ = RecoverVodStartupAsync();
        }

        /// <summary>
        /// Recovery chain for an episode that never produced a frame:
        /// next line of the same site → next site → reconnect the same resolved URL → browser.
        /// Every attempt reuses the normal start path, so resume bookkeeping and the strip stay in sync.
        /// </summary>
        async Task RecoverVodStartupAsync()
        {
            if (_vodRecovering) return;
            _vodRecovering = true;
            try
            {
                var item = _currentVodItem;
                var source = _currentVodSource;
                if (item == null || source == null || _vodCoordinator == null)
                {
                    FailVodStartup();
                    return;
                }

                // 1) Another line of the preferred site (same episode number).
                // Before switching away, retry the same URL without the VOD HTTP proxy once.
                if (_vodRecoveryStage == 0)
                {
                    Diagnostics.Logger.Info($"[Vod] 起播恢复 title={item.Title} episode={_currentVodEpisode} stage=0-direct-fallback");
                    if (TryVodDirectFallback()) return;
                }

                if (_vodRecoveryStage == 0)
                {
                    _vodRecoveryStage = 1;
                    Diagnostics.Logger.Info($"[Vod] 起播恢复 title={item.Title} episode={_currentVodEpisode} stage=1-next-line line={_currentVodLine}");
                    if (await PlayVodForRecoveryAsync(NextLineRequest(item, source))) return;
                }

                // 2) Another enabled site that shares this title.
                _vodRecoveryStage = 2;
                Diagnostics.Logger.Info($"[Vod] 起播恢复 title={item.Title} episode={_currentVodEpisode} stage=2-next-site site={source.SiteName}");
                _shell.VodDock.VodBufferingText = Localize("Vod_Playback_SwitchSite", "正在切换站点…");
                if (await PlayVodForRecoveryAsync(NextSiteRequest(item, source))) return;

                // 3) Reconnect the same resolved URL once (CDN hiccup / expired token).
                _vodRecoveryStage = 3;
                if (!string.IsNullOrWhiteSpace(_lastVodMediaUrl))
                {
                    Diagnostics.Logger.Info($"[Vod] 起播恢复 title={item.Title} episode={_currentVodEpisode} stage=3-reconnect-url");
                    _shell.VodDock.VodBufferingText = Localize("Vod_Playback_Reconnect", "正在重连…");
                    StartVodPlaybackAgain();
                    return;
                }

                // 4) Give up on the player and hand the page to the browser.
                _vodRecoveryStage = 4;
                Diagnostics.Logger.Warn($"[Vod] 起播恢复放弃 title={item.Title} episode={_currentVodEpisode} stage=4-give-up site={source.SiteName}");
                FailVodStartup();
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 起播恢复失败 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode} stage={_vodRecoveryStage}: {ex.Message}");
                FailVodStartup();
            }
            finally
            {
                _vodRecovering = false;
            }
        }

        VodPlaybackRequest? NextLineRequest(VodItem item, VodSourceRef source)
        {
            try
            {
                var groups = VodPlayUrlParser.Parse(item.PlayUrl);
                if (groups.Count <= 1) return null;
                var nextLine = (_currentVodLine + 1) % groups.Count;
                if (nextLine == _currentVodLine) return null;
                _shell.VodDock.VodBufferingText = Localize("Vod_Playback_SwitchLine", "正在切换线路…");
                return new VodPlaybackRequest(item, source, nextLine, Math.Max(0, _currentVodEpisode - 1), false);
            }
            catch { return null; }
        }

        VodPlaybackRequest? NextSiteRequest(VodItem item, VodSourceRef source)
        {
            var next = item.Sources
                .Where(s => !string.Equals(s.SiteId, source.SiteId, StringComparison.Ordinal))
                .OrderBy(s => s.SiteOrder)
                .FirstOrDefault();
            if (next == null) return null;
            return new VodPlaybackRequest(item, next, 0, Math.Max(0, _currentVodEpisode - 1), false);
        }

        async Task<bool> PlayVodForRecoveryAsync(VodPlaybackRequest? request)
        {
            if (request == null || _vodCoordinator == null) return false;
            var sw = Stopwatch.StartNew();
            try
            {
                var result = await _vodCoordinator.PlayAsync(request).ConfigureAwait(true);
                if (result.Outcome is VodPlayOutcome.Direct or VodPlayOutcome.Extracted &&
                    !string.IsNullOrWhiteSpace(result.MediaUrl))
                {
                    Diagnostics.Logger.Info($"[Vod] 恢复重试解析成功 title={request.Detail.Title} site={result.Source.SiteName} line={result.LineIndex + 1} episode={result.EpisodeIndex + 1} outcome={result.Outcome} triedSites={result.TriedSites} elapsed={sw.ElapsedMilliseconds}ms");
                    StartVodPlayback(result);
                    return true;
                }
                Diagnostics.Logger.Debug($"[Vod] 恢复重试未得到可播地址 title={request.Detail.Title} site={request.Source.SiteName} outcome={result.Outcome} triedSites={result.TriedSites} elapsed={sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 恢复重试异常 title={request.Detail.Title} site={request.Source.SiteName} elapsed={sw.ElapsedMilliseconds}ms: {ex.Message}");
            }
            return false;
        }

        void StartVodPlaybackAgain()
        {
            if (string.IsNullOrWhiteSpace(_lastVodMediaUrl) || _currentVodItem == null) return;
            RestartVodStreamAtCurrentPosition();
        }

        /// <summary>
        /// Switches the current episode to a direct load after a proxied attempt failed to start.
        /// One-shot per episode/line/site so a broken proxy cannot loop the retry.
        /// </summary>
        bool TryVodDirectFallback()
        {
            if (!_vodProxyAttempted || _vodDirectFallbackDone) return false;
            if (string.IsNullOrWhiteSpace(_lastVodMediaUrl) || _currentVodItem == null) return false;
            _vodDirectFallbackDone = true;
            Diagnostics.Logger.Warn(
                $"[Vod] 代理播放未能起播，自动改用直连重试 title={_currentVodItem.Title} episode={_currentVodEpisode}");
            RestartVodStreamAtCurrentPosition();
            return true;
        }

        /// <summary>
        /// Shell retry hook for VOD. Reloading the raw URL would reset mpv to zero, so a retry always
        /// goes through the resume-aware reload instead of the generic player restart path.
        /// </summary>
        bool RetryVodPlayback()
        {
            if (_shell.PlaybackMode != PlaybackMode.Vod ||
                _currentVodItem == null || string.IsNullOrWhiteSpace(_lastVodMediaUrl))
                return false;
            try
            {
                // A manual retry starts a fresh recovery chain (and tries the proxy again) if the
                // fresh attempt stalls as well.
                _vodRecoveryStage = 0;
                _vodDirectFallbackDone = false;
                RestartVodStreamAtCurrentPosition();
                return true;
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 点播重试失败 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Reconnects the current VOD media URL while preserving the playback position. The reload
        /// starts a fresh startup watchdog, and the first advancing tick after frames arrive seeks
        /// back to the remembered position exactly like a history resume.
        /// </summary>
        void RestartVodStreamAtCurrentPosition()
        {
            if (string.IsNullOrWhiteSpace(_lastVodMediaUrl) || _currentVodItem == null) return;

            var target = ResolveVodFinalSeconds();
            if (!double.IsFinite(target) || target < 0) target = 0;

            _vodPreviousEpisodePos = target > 0 ? target : null;
            _vodStarted = false;
            _vodStartWatchdogFired = false;
            _vodEndHandled = false;
            _vodIntroSeekApplied = target > 0;
            _vodPrevTickPos = -1;
            _vodLastTickPos = -1;
            _vodLatestTickPos = -1;
            _vodPendingJumpTarget = -1;
            _vodStallHintVisible = false;
            _vodResumeSeekSeconds = target;
            _vodResumeSeekApplied = false;
            _vodLastSavedPos = -1;
            _vodLastSavedUtc = DateTime.MinValue;
            if (target > 0) SaveVodProgress(target);

            Diagnostics.Logger.Info(
                $"[Vod] 重新连接 title={_currentVodItem.Title} episode={_currentVodEpisode} line={_currentVodLine + 1} position={target:0.###}s proxy={!_vodDirectFallbackDone}");
            _shell.ChannelPlaybackActions.PlayVodUrl(
                _lastVodMediaUrl!, _currentVodItem.Title, _currentVodEpisode, allowProxy: !_vodDirectFallbackDone);
            _vodProxyAttempted = _shell.ChannelPlaybackActions.LastVodProxyUsed;
            _vodLoadStartedUtc = DateTime.UtcNow;
            BeginVodStartupWatchdog();
        }

        void FailVodStartup()
        {
            var page = _lastVodPageUrl;
            Diagnostics.Logger.Error($"[Vod] 起播失败，停止播放器并改用浏览器 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode} line={_currentVodLine} site={_currentVodSource?.SiteName ?? ""} recoveryStage={_vodRecoveryStage} hasPageUrl={!string.IsNullOrWhiteSpace(page)}");
            EndVodStartupWatchdog();
            FinalizeVodSession();
            try { _shell.PlayerEngine?.Stop(); } catch { }
            try
            {
                PlaceholderPanel.Visibility = Visibility.Visible;
                VideoHost.Visibility = Visibility.Collapsed;
            }
            catch { }
            _shell.VodDock.Notify(Localize("Vod_Playback_StartFailed", "点播启动失败，请换一个源或稍后重试"));
            OpenVodPageInBrowser(page);
        }

        void OpenVodPageInBrowser(string? pageOverride = null)
        {
            var page = pageOverride ?? _lastVodPageUrl;
            if (string.IsNullOrWhiteSpace(page)) return;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = page, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 打开浏览器失败: {ex.Message}");
            }
        }

        static string Localize(string key, string fallback) => Helpers.ResxLocalizer.Get(key, fallback);

        void OpenVodDetail(VodItem item)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (VodAdultProtection.IsActive(AppSettings.Current.Vod) && VodAdultContentFilter.IsAdult(item))
                {
                    Diagnostics.Logger.Warn($"[Vod] 详情打开被拦截 reason=adult_filter title={item.Title} site={item.SiteName}");
                    _shell.VodDock.Notify(Localize("Vod_Adult_Blocked", "该内容已被成人内容过滤隐藏"));
                    return;
                }
                // A detail opened from the now-playing strip only knows the played site; the search
                // card still carries every source and the best poster, so prefer the merged copy.
                var merged = _shell.VodDock.FindMergedItem(item);
                if (merged != null && merged.Sources.Count > item.Sources.Count) item = merged;

                var episodeCount = 0;
                try
                {
                    foreach (var group in VodPlayUrlParser.Parse(item.PlayUrl)) episodeCount += group.Episodes.Count;
                }
                catch { }
                var viewModel = new VodDetailViewModel(
                    item,
                    VodAggregator.Instance,
                    _vodResumeStore,
                    preferredSiteId: _currentVodSource?.SiteId);
                viewModel.Initialize();
                var loadMs = sw.ElapsedMilliseconds;
                var dialog = new VodDetailWindow(viewModel) { Owner = this };
                var accepted = dialog.ShowDialog() == true && dialog.Result != null;
                Diagnostics.Logger.Info($"[Vod] 详情打开完成 title={item.Title} site={item.SiteName} episodes={episodeCount} accepted={accepted} elapsed={loadMs}ms");
                if (accepted)
                {
                    _ = PlayVodRequestAsync(dialog.Result);
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Vod] 详情打开失败 title={item.Title} site={item.SiteName} elapsed={sw.ElapsedMilliseconds}ms: {ex.Message}");
            }
        }

        /// <summary>Reopens a title from the history tab: the entry knows the site but not the play url.</summary>
        void OpenVodDetailFromHistory(VodHistoryItem historyItem)
        {
            var entry = historyItem?.Entry;
            if (entry == null || string.IsNullOrWhiteSpace(entry.Title)) return;
            Diagnostics.Logger.Debug($"[Vod] 从历史打开详情 title={entry.Title} site={entry.SiteName}");

            var item = new VodItem
            {
                SiteId = entry.SiteId,
                SiteName = entry.SiteName,
                VodId = entry.VodId,
                Title = entry.Title,
                Year = entry.Year,
                TypeName = entry.TypeName,
                CategoryName = entry.CategoryName,
                Remarks = entry.Remarks,
                Pic = entry.PosterUrl,
                DetailApiUrl = entry.DetailApiUrl,
                Sources = new[]
                {
                    new VodSourceRef
                    {
                        SiteId = entry.SiteId,
                        SiteName = entry.SiteName,
                        VodId = entry.VodId,
                        DetailApiUrl = entry.DetailApiUrl,
                        IsPrimarySite = true
                    }
                }
            };
            OpenVodDetail(item);
        }

        /// <summary>Persists the current minute so the history tab and the next open can resume it.</summary>
        void SaveVodProgress(double seconds)
        {
            if (_vodHistorySuppressedForCurrent) return;
            var detail = _currentVodItem;
            var source = _currentVodSource;
            if (detail == null || source == null || string.IsNullOrWhiteSpace(detail.Title)) return;

            try
            {
                _vodResumeStore.Save(
                    detail.Title,
                    source.SiteId,
                    source.SiteName,
                    source.VodId,
                    source.DetailApiUrl,
                    _currentVodLine,
                    _currentVodEpisode - 1,
                    Math.Max(0, seconds),
                    ResolveVodPoster(detail, source),
                    detail.Year,
                    detail.TypeName,
                    detail.Remarks,
                    detail.Description,
                    detail.CategoryName);
                _vodLastSavedPos = seconds;
                _vodLastSavedUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 保存点播进度失败 title={detail.Title} episode={_currentVodEpisode}: {ex.Message}");
            }
        }


        /// <summary>
        /// Absolute poster for the resume entry: history rows can then show the same art as search
        /// results without hitting the detail api again (which may be gone by the time it is opened).
        /// </summary>
        string ResolveVodPoster(VodItem detail, VodSourceRef source)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(detail.Pic) && detail.Pic.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    return detail.Pic;
                var api = source.DetailApiUrl;
                return VodText.ResolveUrl(detail.Pic, api);
            }
            catch { return string.Empty; }
        }

        void SaveVodProgressIfDue(double pos)
        {
            if (!_vodStarted || pos < 1) return;
            if (VodProgressRules.ShouldDeferPeriodicSave(_vodResumeSeekSeconds, _vodResumeSeekApplied, _vodPendingJumpTarget))
                return;
            if (Math.Abs(pos - _vodLastSavedPos) < 3) return;
            if (DateTime.UtcNow - _vodLastSavedUtc < TimeSpan.FromSeconds(8)) return;
            SaveVodProgress(pos);
        }

        double ResolveVodFinalSeconds()
        {
            return VodProgressRules.ResolveFinalSeconds(
                _vodLatestTickPos,
                _vodResumeSeekSeconds,
                _vodResumeSeekApplied,
                _vodPendingJumpTarget);
        }

        /// <summary>
        /// Writes the last known VOD position without tearing the session down. Exit paths may call
        /// this more than once; writing the same position again is harmless.
        /// </summary>
        void SaveVodProgressOnExit()
        {
            try
            {
                if (_currentVodItem == null || _currentVodSource == null) return;
                SaveVodProgress(ResolveVodFinalSeconds());
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 退出时保存点播进度失败: {ex.Message}");
            }
        }

        /// <summary>
        /// Ends the VOD session after writing its final position: used whenever playback leaves VOD
        /// (another channel, replay/timeshift/recording, stop, or a failed startup). Does not start
        /// any other playback itself.
        /// </summary>
        void FinalizeVodSession()
        {
            try
            {
                if (_currentVodItem != null && _currentVodSource != null)
                    SaveVodProgress(ResolveVodFinalSeconds());
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 结束点播会话时保存进度失败: {ex.Message}");
            }

            try { EndVodStartupWatchdog(); } catch { }
            if (_vodMetrics.HasFirstFrame || _vodMetrics.Samples > 0)
            {
                try
                {
                    Diagnostics.Logger.Info($"[Vod] 播放质量 - {_currentVodItem?.Title ?? ""} | {_vodMetrics.Describe()}");
                }
                catch { }
            }
            _vodStarted = false;
            _vodStartWatchdogFired = false;
            _vodRecovering = false;
            _vodRecoveryStage = 0;
            _lastVodMediaUrl = null;
            _lastVodPageUrl = null;
            _vodPreviousEpisodePos = null;
            _vodStallHintVisible = false;
            _vodHeavyTierApplied = false;
            _vodLastAutoRecoveryUtc = DateTime.MinValue;
            _vodHlsVariants = Array.Empty<VodHlsVariant>();
            _vodMasterUrl = null;
            _vodSelectedQualityIndex = -1;
            _vodLastTickPos = -1;
            _vodPrevTickPos = -1;
            _vodLatestTickPos = -1;
            _vodPendingJumpTarget = -1;
            _vodResumeSeekSeconds = 0;
            _vodResumeSeekApplied = false;
            _vodLastSavedPos = -1;
            _vodLastSavedUtc = DateTime.MinValue;
            _vodHistorySuppressedForCurrent = false;
            _vodEpisodeCount = 0;
            _vodIntroSeekApplied = false;
            _vodEndHandled = false;
            _vodProxyAttempted = false;
            _vodDirectFallbackDone = false;
            _vodLoadStartedUtc = default;
            _currentVodItem = null;
            _currentVodSource = null;
            _lastLiveChannelBeforeVod = null;
            _shell.VodDock.ClearNowPlaying();
        }

        async Task PlayVodRequestAsync(VodPlaybackRequest request)
        {
            var coordinator = _vodCoordinator;
            if (coordinator == null) return;

            var sw = Stopwatch.StartNew();
            _vodRecoveryStage = 0;
            Diagnostics.Logger.Debug($"[Vod] 开始解析起播地址 title={request.Detail.Title} site={request.Source.SiteName} line={request.LineIndex + 1} episode={request.EpisodeIndex + 1}");

            try
            {
                var result = await coordinator.PlayAsync(request).ConfigureAwait(true);
                Diagnostics.Logger.Info($"[Vod] 解析起播地址完成 title={request.Detail.Title} site={request.Source.SiteName} line={result.LineIndex + 1} episode={result.EpisodeIndex + 1} outcome={result.Outcome} triedSites={result.TriedSites} elapsed={sw.ElapsedMilliseconds}ms");
                ApplyVodPlaybackResult(result);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Vod] 解析起播地址失败 title={request.Detail.Title} site={request.Source.SiteName} outcome=failed elapsed={sw.ElapsedMilliseconds}ms: {ex.Message}");
                _shell.VodDock.Notify(string.Format(
                    Helpers.ResxLocalizer.Get("Vod_Playback_Failed", "点播失败：{0}"), ex.Message));
            }
        }

        void ApplyVodPlaybackResult(VodPlaybackResult result)
        {
            if (result.Outcome is VodPlayOutcome.Direct or VodPlayOutcome.Extracted &&
                !string.IsNullOrWhiteSpace(result.MediaUrl))
            {
                StartVodPlayback(result);
                return;
            }

            if (result.Outcome == VodPlayOutcome.BrowserOpened)
            {
                Diagnostics.Logger.Warn($"[Vod] 无法直接播放，已在浏览器打开 title={result.Detail?.Title ?? ""} site={result.Source?.SiteName ?? ""} outcome={result.Outcome}");
                _shell.VodDock.Notify(Helpers.ResxLocalizer.Get("Vod_Playback_BrowserOpened", "已在浏览器打开播放页"));
                return;
            }

            Diagnostics.Logger.Error($"[Vod] 没有可用的播放地址 title={result.Detail?.Title ?? ""} site={result.Source?.SiteName ?? ""} outcome={result.Outcome} triedSites={result.TriedSites}");
            _shell.VodDock.Notify(Helpers.ResxLocalizer.Get("Vod_Playback_Failed", "点播失败：没有可用的播放地址"));
        }

        void StartVodPlayback(VodPlaybackResult result)
        {
            // A new episode or title replaces the session below: first persist the last position of
            // the episode that was actually playing so switching titles never loses its history.
            double? previousPos = null;
            if (_currentVodItem != null && _shell.PlaybackMode == PlaybackMode.Vod)
            {
                var prev = ResolveVodFinalSeconds();
                if (double.IsFinite(prev) && prev > 0) previousPos = prev;
                try { SaveVodProgress(prev); } catch { }
            }
            _vodPreviousEpisodePos = previousPos;
            _vodHistorySuppressedForCurrent = false;

            // Keep the live channel from before the first episode only: switching episodes must not
            // overwrite it with null once the live selection has been cleared.
            if (!_shell.VodDock.IsVodPlaying) _lastLiveChannelBeforeVod = _shell.CurrentChannel;
            _currentVodItem = result.Detail;
            _currentVodSource = result.Source;
            _currentVodLine = result.LineIndex;
            _currentVodEpisode = result.EpisodeIndex + 1;
            _vodIntroSeekApplied = false;
            _vodEndHandled = false;
            _vodPrevTickPos = -1;
            _vodLastTickPos = -1;
            _vodLatestTickPos = -1;
            _vodPendingJumpTarget = -1;
            _vodStallHintVisible = false;

            var resume = _vodResumeStore.Find(result.Detail.Title);
            _vodResumeSeekSeconds = resume != null &&
                                    resume.EpisodeIndex == result.EpisodeIndex &&
                                    resume.Seconds >= 5
                ? resume.Seconds
                : 0;
            _vodResumeSeekApplied = false;
            _vodLastSavedPos = -1;
            _vodLastSavedUtc = DateTime.MinValue;
            // Resuming mid-episode means the intro is already behind us; skipping it would jump back.
            if (_vodResumeSeekSeconds > 0) _vodIntroSeekApplied = true;
            SaveVodProgress(_vodResumeSeekSeconds);

            try
            {
                var groups = VodPlayUrlParser.Parse(result.Detail.PlayUrl);
                _vodEpisodeCount = groups.Count > 0
                    ? groups[Math.Clamp(result.LineIndex, 0, groups.Count - 1)].Episodes.Count
                    : 0;
            }
            catch { _vodEpisodeCount = 0; }

            // A channel that was never played leaves PlaceholderPanel above the WinForms video
            // host: mpv would render audio but the picture stays hidden. Reveal the host first.
            try
            {
                PlaceholderPanel.Visibility = Visibility.Collapsed;
                VideoHost.Visibility = Visibility.Visible;
                // Re-assert the mute choice: some sources start their own audio state.
                _shell.PlayerEngine?.SetMute(_shell.IsMuted);
            }
            catch { }

            _vodDirectFallbackDone = false;
            _vodProxyAttempted = false;
            _vodMetrics.Begin();
            _vodHeavyTierApplied = false;
            _vodLastAutoRecoveryUtc = DateTime.MinValue;
            _shell.ChannelPlaybackActions.PlayVodUrl(result.MediaUrl!, result.Detail.Title, _currentVodEpisode);
            _vodProxyAttempted = _shell.ChannelPlaybackActions.LastVodProxyUsed;
            _vodLoadStartedUtc = DateTime.UtcNow;
            Diagnostics.Logger.Info($"[Vod] 开始播放 title={result.Detail.Title} site={result.Source.SiteName} line={result.LineIndex + 1} episode={_currentVodEpisode}/{_vodEpisodeCount} resume={_vodResumeSeekSeconds:0.###}s proxy={_vodProxyAttempted}");
            _shell.VodDock.SetNowPlaying(result.Detail, _currentVodEpisode, result.Source.SiteName);
            _shell.RefreshPlaybackInfo();

            _lastVodMediaUrl = result.MediaUrl;
            _lastVodPageUrl = result.PageUrl;
            _vodHlsVariants = Array.Empty<VodHlsVariant>();
            _vodMasterUrl = null;
            _vodSelectedQualityIndex = -1;
            BeginVodStartupWatchdog();
            _ = PrefetchNextVodEpisodeAsync();
            _ = LoadVodQualitiesAsync(result.MediaUrl);
        }

        /// <summary>Loads quality variants from an HLS master playlist for the player menu.</summary>
        async Task LoadVodQualitiesAsync(string? mediaUrl)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(mediaUrl) || mediaUrl!.IndexOf(".m3u8", StringComparison.OrdinalIgnoreCase) < 0) return;
                var variants = await VodHlsVariants.LoadAsync(VodHttpClient.Instance, mediaUrl, CancellationToken.None).ConfigureAwait(true);
                if (!string.Equals(_lastVodMediaUrl, mediaUrl, StringComparison.OrdinalIgnoreCase)) return;
                if (variants.Count > 0)
                {
                    _vodHlsVariants = variants;
                    _vodMasterUrl = mediaUrl;
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Vod] 清晰度探测跳过: {ex.Message}");
            }
        }

        internal IReadOnlyList<LibmpvIptvClient.Helpers.MenuBuilder.QualityMenuItem> GetVodQualityMenuItems()
        {
            if (_shell.PlaybackMode != PlaybackMode.Vod || _vodHlsVariants.Count == 0)
                return Array.Empty<LibmpvIptvClient.Helpers.MenuBuilder.QualityMenuItem>();
            var items = new List<LibmpvIptvClient.Helpers.MenuBuilder.QualityMenuItem>
            {
                new(Localize("Vod_Quality_Auto", "自动"), _vodSelectedQualityIndex < 0, -1)
            };
            for (var i = 0; i < _vodHlsVariants.Count; i++)
                items.Add(new(_vodHlsVariants[i].Label, _vodSelectedQualityIndex == i, i));
            return items;
        }

        /// <summary>Reloads the current episode with the chosen quality variant and keeps the position.</summary>
        internal void SwitchVodQuality(int qualityIndex)
        {
            try
            {
                if (_currentVodItem == null) return;
                string? url;
                if (qualityIndex < 0) url = _vodMasterUrl;
                else url = qualityIndex < _vodHlsVariants.Count ? _vodHlsVariants[qualityIndex].Url : null;
                if (string.IsNullOrWhiteSpace(url)) return;

                var position = _shell.PlayerEngine?.GetTimePos() ?? 0;
                _vodSelectedQualityIndex = qualityIndex < 0 ? -1 : qualityIndex;
                _vodResumeSeekSeconds = position >= 5 ? position : 0;
                _vodResumeSeekApplied = false;
                _vodMetrics.Begin();
                _vodHeavyTierApplied = false;
                _vodStarted = false;
                _vodLoadStartedUtc = DateTime.UtcNow;
                _lastVodMediaUrl = url;
                _shell.ChannelPlaybackActions.PlayVodUrl(url!, _currentVodItem.Title, _currentVodEpisode);
                BeginVodStartupWatchdog();
                Diagnostics.Logger.Info($"[Vod] 切换清晰度 title={_currentVodItem.Title} episode={_currentVodEpisode} quality={(qualityIndex < 0 ? "auto" : _vodHlsVariants[qualityIndex].Label)} position={position:0.###}s");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] 切换清晰度失败 title={_currentVodItem?.Title ?? ""} episode={_currentVodEpisode}: {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves the next episode's media URL in the background while the current one plays, so
        /// "next episode" and auto-next skip the detail/extraction round trips on the critical path.
        /// </summary>
        async Task PrefetchNextVodEpisodeAsync()
        {
            try
            {
                var item = _currentVodItem;
                var source = _currentVodSource;
                var coordinator = _vodCoordinator;
                if (item == null || source == null || coordinator == null) return;
                var groups = VodPlayUrlParser.Parse(item.PlayUrl);
                if (groups.Count == 0) return;
                var line = Math.Clamp(_currentVodLine, 0, groups.Count - 1);
                var nextIndex = _currentVodEpisode; // current episode is 1-based; next is 0-based index
                if (nextIndex < 0 || nextIndex >= groups[line].Episodes.Count) return;
                var request = new VodPlaybackRequest(item, source, line, nextIndex, OpenInBrowser: false);
                await coordinator.PrefetchAsync(request).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Vod] 下一集预取跳过: {ex.Message}");
            }
        }

        async Task PlayNextVodEpisodeAsync()
        {
            var item = _currentVodItem;
            var source = _currentVodSource;
            var coordinator = _vodCoordinator;
            if (item == null || source == null || coordinator == null) return;

            if (_vodEpisodeCount > 0 && _currentVodEpisode >= _vodEpisodeCount)
            {
                Diagnostics.Logger.Info($"[Vod] 已是最后一集 title={item.Title} episode={_currentVodEpisode}/{_vodEpisodeCount}");
                _shell.VodDock.Notify(Helpers.ResxLocalizer.Get("Vod_Playback_LastEpisode", "已是最后一集"));
                return;
            }

            var request = new VodPlaybackRequest(
                item,
                source,
                _currentVodLine,
                _currentVodEpisode, // 0-based index of the next episode
                OpenInBrowser: false);

            var sw = Stopwatch.StartNew();
            Diagnostics.Logger.Info($"[Vod] 请求下一集 title={item.Title} fromEpisode={_currentVodEpisode} toEpisode={_currentVodEpisode + 1} line={_currentVodLine + 1} site={source.SiteName}");
            try
            {
                var result = await coordinator.PlayAsync(request).ConfigureAwait(true);
                Diagnostics.Logger.Info($"[Vod] 下一集解析完成 title={item.Title} episode={_currentVodEpisode + 1} outcome={result.Outcome} triedSites={result.TriedSites} elapsed={sw.ElapsedMilliseconds}ms");
                ApplyVodPlaybackResult(result);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Vod] 下一集播放失败 title={item.Title} episode={_currentVodEpisode + 1} elapsed={sw.ElapsedMilliseconds}ms: {ex.Message}");
            }
        }

        void BackToLiveFromVod()
        {
            var channel = _lastLiveChannelBeforeVod ?? _shell.CurrentChannel;
            FinalizeVodSession();
            if (channel != null)
            {
                try { PlayChannel(channel); } catch (Exception ex) { Diagnostics.Logger.Warn($"[Vod] 返回直播失败: {ex.Message}"); }
                return;
            }

            try
            {
                _shell.PlayerEngine?.Stop();
                _shell.DispatchPlaybackEvent(new StopPlayback(IsAuto: false));
            }
            catch { }
        }

        /// <summary>Applies a saved protection change immediately without waiting for a restart.</summary>
        internal void ApplyVodAdultProtectionChange()
        {
            var settings = AppSettings.Current.Vod;
            if (VodAdultProtection.IsActive(settings) && _currentVodItem != null && VodAdultContentFilter.IsAdult(_currentVodItem))
            {
                try { BackToLiveFromVod(); } catch (Exception ex) { Diagnostics.Logger.Warn($"[Vod] 关闭受保护点播失败: {ex.Message}"); }
            }
            try { _shell.VodDock.RefreshAdultProtection(); } catch { }
            try { Services.WebRemote.WebRemoteManager.RefreshVodProtection(); } catch { }
        }
    }
}
