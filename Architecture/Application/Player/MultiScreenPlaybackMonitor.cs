using System;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    public enum MultiScreenPlaybackCondition
    {
        Healthy = 0,
        Stalled = 1,
        Ended = 2
    }

    /// <summary>One mpv state sample for one multi-screen tile.</summary>
    public readonly record struct MultiScreenPlaybackSample(
        double? TimePos,
        bool IdleActive,
        bool EofReached,
        bool PausedForCache,
        bool Paused,
        string? HwdecCurrent = null,
        double? FrameDropCount = null);

    public enum MultiScreenDecodeFallbackReason
    {
        None = 0,
        HardwareUnavailable = 1,
        FrameDrops = 2
    }

    /// <summary>
    /// Per-tile decode guard. A tile that requested hardware decoding falls back to the software
    /// pipeline once when mpv reports no active hardware decoder after the start-up grace period,
    /// or when mpv keeps dropping frames for two consecutive health checks. The fallback is sticky
    /// for the whole session so a struggling tile does not oscillate between pipelines and reload
    /// on every check. Only drop counters are used: estimated-vf-fps is the source frame rate (a
    /// 25/50 fps channel on a 60 Hz display would otherwise be misread as falling behind).
    /// </summary>
    public sealed class MultiScreenDecodeGuard
    {
        /// <summary>Time after a load before hwdec-current is trusted to reflect the new decoder.</summary>
        public const double HardwareCheckGraceSeconds = 3.0;

        /// <summary>Consecutive health checks that must show frame drops before falling back.</summary>
        public const int ConsecutiveDropChecks = 2;

        /// <summary>Dropped frames within one health tick that already count as falling behind.</summary>
        public const double MinDropCountDelta = 25;

        private bool _loaded;
        private DateTime _loadStartedUtc;
        private int _consecutiveDropChecks;
        private double? _lastFrameDropCount;

        /// <summary>True once this tile must stay on the software pipeline for this session.</summary>
        public bool SoftwareFallback { get; private set; }

        public MultiScreenDecodeFallbackReason Reason { get; private set; }

        public void ResetSession()
        {
            SoftwareFallback = false;
            Reason = MultiScreenDecodeFallbackReason.None;
            _loaded = false;
            _loadStartedUtc = default;
            _consecutiveDropChecks = 0;
            _lastFrameDropCount = null;
        }

        /// <summary>Starts a new observation window after a load/reload; keeps the session fallback.</summary>
        public void OnLoadStarted(DateTime nowUtc)
        {
            _loaded = true;
            _loadStartedUtc = nowUtc;
            _consecutiveDropChecks = 0;
            _lastFrameDropCount = null;
        }

        /// <summary>
        /// Observes one health tick. Returns the active fallback reason (None while hardware
        /// decoding is still considered healthy).
        /// </summary>
        public MultiScreenDecodeFallbackReason Observe(DateTime nowUtc, bool hardwareRequested, MultiScreenPlaybackSample sample)
        {
            if (!hardwareRequested || !_loaded) return MultiScreenDecodeFallbackReason.None;
            if (SoftwareFallback) return Reason;

            var elapsed = (nowUtc - _loadStartedUtc).TotalSeconds;
            if (elapsed >= HardwareCheckGraceSeconds
                && sample.TimePos is not null
                && !sample.Paused
                && !sample.PausedForCache
                && !sample.EofReached
                && IsSoftwareHwdec(sample.HwdecCurrent))
            {
                SoftwareFallback = true;
                Reason = MultiScreenDecodeFallbackReason.HardwareUnavailable;
                Logger.Debug($"[Playback] 多屏解码守卫回退 reason=HardwareUnavailable hwdecCurrent={(string.IsNullOrWhiteSpace(sample.HwdecCurrent) ? "<empty>" : sample.HwdecCurrent)} elapsedSinceLoad={elapsed:0.#}s timePos={(sample.TimePos?.ToString("0.##") ?? "n/a")}");
                return Reason;
            }

            var fallingBehind = false;
            if (!sample.Paused && !sample.PausedForCache && sample.FrameDropCount is double drops)
            {
                if (_lastFrameDropCount is double previous && drops - previous >= MinDropCountDelta)
                    fallingBehind = true;
                _lastFrameDropCount = drops;
            }
            else
            {
                _lastFrameDropCount = null;
            }

            if (fallingBehind)
            {
                _consecutiveDropChecks++;
                if (_consecutiveDropChecks >= ConsecutiveDropChecks)
                {
                    SoftwareFallback = true;
                    Reason = MultiScreenDecodeFallbackReason.FrameDrops;
                    Logger.Debug($"[Playback] 多屏解码守卫回退 reason=FrameDrops consecutiveDropChecks={_consecutiveDropChecks} frameDropCount={sample.FrameDropCount ?? 0} threshold={ConsecutiveDropChecks}");
                }
            }
            else
            {
                _consecutiveDropChecks = 0;
            }

            return Reason;
        }

        private static bool IsSoftwareHwdec(string? hwdecCurrent)
            => string.IsNullOrWhiteSpace(hwdecCurrent)
               || string.Equals(hwdecCurrent.Trim(), "no", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Health policy for one tile of the multi-screen wall. A tile is reloaded only when mpv
    /// actually stopped playing (EOF or idle core) or its position has not advanced for a while.
    /// The previous check read mpv's "idle" option, which is a start-up option that is always
    /// "yes"; every 5-second health tick therefore reloaded every tile, so the wall was in a
    /// permanent load/restart cycle and could never play smoothly.
    /// </summary>
    public sealed class MultiScreenPlaybackMonitor
    {
        /// <summary>Time after a load during which an idle core is still considered "starting".</summary>
        public const double StartupGraceSeconds = 4.0;

        /// <summary>Seconds without position progress before a tile is declared stalled.</summary>
        public const double StallThresholdSeconds = 10.0;

        public const double PositionEpsilonSeconds = 0.05;

        /// <summary>Healthy playback this long after a load clears the reconnect back-off.</summary>
        public const double StablePlaybackSeconds = 20.0;

        private bool _loaded;
        private DateTime _loadStartedUtc;
        private DateTime _lastProgressUtc;
        private bool _hasAnchor;
        private double _anchorPos;

        public bool IsLoaded => _loaded;

        public MultiScreenPlaybackCondition LastCondition { get; private set; } = MultiScreenPlaybackCondition.Healthy;

        public void Reset()
        {
            _loaded = false;
            _loadStartedUtc = default;
            _lastProgressUtc = default;
            _hasAnchor = false;
            _anchorPos = 0;
            LastCondition = MultiScreenPlaybackCondition.Healthy;
        }

        /// <summary>Starts a fresh observation window for a new load (channel, source or reconnect).</summary>
        public void OnLoadStarted(DateTime nowUtc)
        {
            _loaded = true;
            _loadStartedUtc = nowUtc;
            _lastProgressUtc = nowUtc;
            _hasAnchor = false;
            _anchorPos = 0;
            LastCondition = MultiScreenPlaybackCondition.Healthy;
        }

        public MultiScreenPlaybackCondition Observe(DateTime nowUtc, MultiScreenPlaybackSample sample)
        {
            if (!_loaded) return MultiScreenPlaybackCondition.Healthy;

            // A user pause is intentional; do not reconnect a paused tile.
            if (sample.Paused)
            {
                if (LastCondition != MultiScreenPlaybackCondition.Healthy)
                {
                    Logger.Debug($"[Playback] 多屏监控状态转换 state={LastCondition}->Healthy reason=user_paused");
                }
                _lastProgressUtc = nowUtc;
                _hasAnchor = false;
                LastCondition = MultiScreenPlaybackCondition.Healthy;
                return LastCondition;
            }

            var elapsedSinceLoad = (nowUtc - _loadStartedUtc).TotalSeconds;
            if (sample.EofReached || (sample.IdleActive && elapsedSinceLoad >= StartupGraceSeconds))
            {
                if (LastCondition != MultiScreenPlaybackCondition.Ended)
                {
                    Logger.Debug($"[Playback] 多屏监控状态转换 state={LastCondition}->Ended reason={(sample.EofReached ? "eof" : "idle_active")} elapsedSinceLoad={elapsedSinceLoad:0.#}s");
                }
                LastCondition = MultiScreenPlaybackCondition.Ended;
                return LastCondition;
            }

            if (!sample.PausedForCache && sample.TimePos is double pos)
            {
                if (!_hasAnchor || Math.Abs(pos - _anchorPos) > PositionEpsilonSeconds)
                {
                    if (LastCondition != MultiScreenPlaybackCondition.Healthy)
                    {
                        Logger.Debug($"[Playback] 多屏监控状态转换 state={LastCondition}->Healthy reason=position_advanced timePos={pos:0.##}");
                    }
                    _hasAnchor = true;
                    _anchorPos = pos;
                    _lastProgressUtc = nowUtc;
                    LastCondition = MultiScreenPlaybackCondition.Healthy;
                    return LastCondition;
                }
            }

            var stalledSeconds = (nowUtc - _lastProgressUtc).TotalSeconds;
            var nextCondition = stalledSeconds >= StallThresholdSeconds
                ? MultiScreenPlaybackCondition.Stalled
                : MultiScreenPlaybackCondition.Healthy;
            if (nextCondition != LastCondition)
            {
                Logger.Debug($"[Playback] 多屏监控状态转换 state={LastCondition}->{nextCondition} stalled={stalledSeconds:0.#}s threshold={StallThresholdSeconds}s pausedForCache={sample.PausedForCache} timePos={(sample.TimePos?.ToString("0.##") ?? "n/a")}");
            }
            LastCondition = nextCondition;
            return nextCondition;
        }

        /// <summary>True once the current load has been alive long enough to be considered settled.</summary>
        public bool IsStable(DateTime nowUtc)
            => _loaded && (nowUtc - _loadStartedUtc).TotalSeconds >= StablePlaybackSeconds;
    }
}
