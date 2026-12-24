using System;
using System.Globalization;
using System.Windows;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient
{
    /// <summary>
    /// Keeps a paused stream resumable after the upstream closed the idle connection. Pausing makes
    /// mpv stop reading once its cache is full, so live relays, signed archive URLs and VOD CDN
    /// sessions can all time out while the user is paused. Instead of reworking the pause itself,
    /// this hook rebuilds the connection for the active mode only when the resumed stream shows
    /// neither position progress nor incoming bytes. Short pauses are never touched.
    /// </summary>
    public partial class MainWindow
    {
        DateTime _pauseStartedUtc;
        PlaybackMode _pauseMode = PlaybackMode.Stopped;
        string? _pauseUrl;
        DateTime? _pauseLocalTime;
        double _pausePositionSeconds;
        bool _vodPausePrefetchActive;

        bool _resumeGuardActive;
        DateTime _resumeGuardStartedUtc;
        double _resumeGuardStartPos;
        bool _resumeGuardRebuilt;
        PlaybackMode _resumeGuardMode = PlaybackMode.Stopped;
        string? _resumeGuardUrl;
        bool _pauseResumeHooked;

        void InitPauseResumeGuard()
        {
            if (_pauseResumeHooked) return;
            _pauseResumeHooked = true;
            _shell.PropertyChanged += OnShellPropertyChangedForPauseResume;
            Closed += (_, _) => ResetPauseResumeState();
        }

        void OnShellPropertyChangedForPauseResume(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            try
            {
                if (e.PropertyName == nameof(MainShellViewModel.IsPaused))
                {
                    if (_shell.IsPaused)
                    {
                        CapturePauseAnchor();
                        ApplyVodPausePrefetch();
                    }
                    else
                    {
                        var bufferedWhilePaused = _vodPausePrefetchActive;
                        RestoreVodPausePrefetch();
                        ArmResumeGuardIfNeeded(bufferedWhilePaused);
                    }
                }
                else if (e.PropertyName == nameof(MainShellViewModel.PlaybackMode))
                {
                    if (_shell.PlaybackMode == PlaybackMode.Stopped)
                        ResetPauseResumeState();
                    else if (_pauseMode == PlaybackMode.Vod && _shell.PlaybackMode != PlaybackMode.Vod)
                        RestoreVodPausePrefetch();
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Resume] 暂停状态处理失败: {ex.GetType().Name}: {ex.Message}");
            }
        }

        static bool IsResumeSupportedMode(PlaybackMode mode)
            => mode == PlaybackMode.Live || mode == PlaybackMode.Replay
               || mode == PlaybackMode.Timeshift || mode == PlaybackMode.Vod;

        void CapturePauseAnchor()
        {
            ResetResumeGuard();
            _pauseStartedUtc = default;
            _pauseMode = _shell.PlaybackMode;
            if (!IsResumeSupportedMode(_pauseMode) || string.IsNullOrWhiteSpace(_shell.CurrentUrl)) return;

            _pauseStartedUtc = DateTime.UtcNow;
            _pauseUrl = _shell.CurrentUrl;
            _pausePositionSeconds = _shell.PlayerEngine?.GetTimePos() ?? _shell.CurrentTimePos;
            _pauseLocalTime = _pauseMode == PlaybackMode.Replay || _pauseMode == PlaybackMode.Timeshift
                ? ResolvePauseLocalTime(_pausePositionSeconds)
                : null;
        }

        DateTime? ResolvePauseLocalTime(double positionSeconds)
        {
            try
            {
                var local = _shell.GetPlaybackLocalTime();
                if (local.HasValue) return local;
                if (_pauseMode == PlaybackMode.Replay && _shell.ArchiveAnchor.HasValue)
                    return _shell.ArchiveAnchor.Value.AddSeconds(Math.Max(0, positionSeconds));
            }
            catch { }
            return null;
        }

        /// <summary>
        /// VOD pause should keep loading instead of going idle: widen the demuxer readahead window so
        /// mpv continues downloading ahead in the background (memory stays bounded by demuxer-max-bytes).
        /// The default VOD window (30s readahead) stops filling quickly, which used to force a reload /
        /// rebuffer on resume.
        /// </summary>
        void ApplyVodPausePrefetch()
        {
            try
            {
                if (_pauseMode != PlaybackMode.Vod) return;
                var engine = _shell.PlayerEngine;
                if (engine == null) return;
                var secs = PlaybackResumeRules.PausedReadaheadSeconds.ToString(CultureInfo.InvariantCulture);
                engine.SetPropertyString("demuxer-readahead-secs", secs);
                engine.SetPropertyString("cache-secs", secs);
                _vodPausePrefetchActive = true;
                Diagnostics.Logger.Info("[Resume] 点播暂停：扩大预读窗口，后台继续缓冲 - 模式=Vod");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Resume] 点播暂停预读设置失败: {ex.GetType().Name}: {ex.Message}");
            }
        }

        void RestoreVodPausePrefetch()
        {
            if (!_vodPausePrefetchActive) return;
            _vodPausePrefetchActive = false;
            try
            {
                var engine = _shell.PlayerEngine;
                if (engine == null) return;
                var profile = PlaybackCacheProfiles.For(PlaybackBufferMode.Vod, AppSettings.Current);
                if (profile.CacheSecs > 0)
                    engine.SetPropertyString("cache-secs", profile.CacheSecs.ToString(CultureInfo.InvariantCulture));
                if (profile.DemuxerReadaheadSecs.HasValue)
                    engine.SetPropertyString("demuxer-readahead-secs",
                        profile.DemuxerReadaheadSecs.Value.ToString("0.###", CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Resume] 点播暂停预读恢复失败: {ex.GetType().Name}: {ex.Message}");
            }
        }

        void ArmResumeGuardIfNeeded(bool bufferedWhilePaused = false)
        {
            if (_pauseStartedUtc == default) return;
            var pausedFor = (DateTime.UtcNow - _pauseStartedUtc).TotalSeconds;
            var mode = _pauseMode;
            var url = _pauseUrl;
            _pauseStartedUtc = default;
            if (!IsResumeSupportedMode(mode)) return;
            if (_shell.PlaybackMode != mode) return;
            if (!string.Equals(_shell.CurrentUrl, url, StringComparison.Ordinal)) return;
            if (!PlaybackResumeRules.ShouldArmGuard(pausedFor)) return;

            if (PlaybackResumeRules.ShouldRebuildImmediately(pausedFor, bufferedWhilePaused))
            {
                Diagnostics.Logger.Info(
                    $"[Resume] 暂停 {pausedFor:0.#}s 后恢复，直接重建连接 - 模式={mode}, 位置={_pausePositionSeconds:0.#}s");
                _resumeGuardRebuilt = true;
                _resumeGuardActive = false;
                // Deferred so the IsPaused setter finishes its own pause=no call before the reload.
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (_shell.IsPaused || _shell.PlaybackMode != mode) return;
                        RebuildAfterPause(mode);
                    }
                    catch (Exception ex)
                    {
                        Diagnostics.Logger.Warn($"[Resume] 延迟重建失败 - 模式={mode}: {ex.GetType().Name}: {ex.Message}");
                    }
                }));
                return;
            }

            _resumeGuardActive = true;
            _resumeGuardRebuilt = false;
            _resumeGuardStartedUtc = DateTime.UtcNow;
            _resumeGuardStartPos = _shell.PlayerEngine?.GetTimePos() ?? _pausePositionSeconds;
            _resumeGuardMode = mode;
            _resumeGuardUrl = url;
            Diagnostics.Logger.Info(
                $"[Resume] 暂停 {pausedFor:0.#}s 后恢复播放，开始续播守卫 - 模式={mode}, 位置={_resumeGuardStartPos:0.#}s");
        }

        void ResetResumeGuard()
        {
            _resumeGuardActive = false;
            _resumeGuardRebuilt = false;
            _resumeGuardMode = PlaybackMode.Stopped;
            _resumeGuardUrl = null;
        }

        void ResetPauseResumeState()
        {
            _pauseStartedUtc = default;
            _pauseUrl = null;
            _pauseLocalTime = null;
            RestoreVodPausePrefetch();
            ResetResumeGuard();
        }

        /// <summary>
        /// Per-tick check of the resume guard. Called from the playback tick after the shell has
        /// processed the tick, so the position reflects the post-seek value.
        /// </summary>
        internal void TickPauseResumeGuard(double? timePos)
        {
            if (!_resumeGuardActive) return;
            try
            {
                var engine = _shell.PlayerEngine;
                if (engine == null || _shell.IsPaused || _shell.PlaybackMode == PlaybackMode.Stopped)
                {
                    ResetResumeGuard();
                    return;
                }

                var sameStream = _shell.PlaybackMode == _resumeGuardMode
                    && string.Equals(_shell.CurrentUrl, _resumeGuardUrl, StringComparison.Ordinal);
                var pos = timePos ?? engine.GetTimePos() ?? 0;
                var action = PlaybackResumeRules.Decide(
                    (DateTime.UtcNow - _resumeGuardStartedUtc).TotalSeconds,
                    userPaused: false,
                    sameStream: sameStream,
                    alreadyRebuilt: _resumeGuardRebuilt,
                    positionAdvanced: pos > _resumeGuardStartPos + PlaybackResumeRules.PositionEpsilonSeconds,
                    inputRateBytesPerSec: engine.GetPropertyDouble("raw-input-rate"),
                    eofReached: engine.IsEofReached(),
                    idleActive: engine.GetPropertyBool("idle-active") == true);

                if (action == PlaybackResumeAction.Wait) return;
                if (action == PlaybackResumeAction.None)
                {
                    ResetResumeGuard();
                    return;
                }

                var mode = _resumeGuardMode;
                var waited = (DateTime.UtcNow - _resumeGuardStartedUtc).TotalSeconds;
                ResetResumeGuard();
                Diagnostics.Logger.Warn(
                    $"[Resume] 续播守卫检测到连接已失效（{waited:0.#}s 无进度无数据），正在重建播放 - 模式={mode}, 位置={_pausePositionSeconds:0.#}s");
                RebuildAfterPause(mode);
            }
            catch (Exception ex)
            {
                ResetResumeGuard();
                Diagnostics.Logger.Warn($"[Resume] 续播守卫检测失败: {ex.GetType().Name}: {ex.Message}");
            }
        }

        void RebuildAfterPause(PlaybackMode mode)
        {
            switch (mode)
            {
                case PlaybackMode.Vod:
                    if (_currentVodItem != null && !string.IsNullOrWhiteSpace(_lastVodMediaUrl))
                        RestartVodStreamAtCurrentPosition();
                    else
                        _shell.RetryPlaybackCommand.Execute(null);
                    break;
                case PlaybackMode.Live:
                    if (_shell.CurrentChannel != null)
                        _shell.ChannelPlaybackActions.PlayChannel(_shell.CurrentChannel);
                    else
                        _shell.RetryPlaybackCommand.Execute(null);
                    break;
                case PlaybackMode.Replay:
                case PlaybackMode.Timeshift:
                    RebuildArchiveAfterPause(mode);
                    break;
            }
        }

        void RebuildArchiveAfterPause(PlaybackMode mode)
        {
            var channel = _shell.CurrentChannel;
            var target = _pauseLocalTime ?? _shell.GetPlaybackLocalTime();
            if (channel != null && target.HasValue && target.Value != default)
            {
                var before = _shell.CurrentUrl;
                if (mode == PlaybackMode.Timeshift)
                {
                    var total = Math.Max(1, (_shell.TimeshiftMax - _shell.TimeshiftMin).TotalSeconds);
                    _shell.TimeshiftStart = target.Value;
                    _shell.TimeshiftCursorSec = Math.Max(0, Math.Min(total, (target.Value - _shell.TimeshiftMin).TotalSeconds));
                }
                _shell.ChannelPlaybackActions.PlayCatchupAt(channel, target.Value, keepTimeshiftMode: mode == PlaybackMode.Timeshift);
                if (!string.Equals(_shell.CurrentUrl, before, StringComparison.Ordinal)) return;
            }
            _shell.ChannelPlaybackActions.RetryArchivePlayback();
        }
    }
}
