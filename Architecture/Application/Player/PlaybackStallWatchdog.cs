using System;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    public enum PlaybackStallState
    {
        Healthy = 0,
        Buffering = 1,
        Unresponsive = 2
    }

    public readonly record struct PlaybackStallObservation(
        PlaybackStallState State,
        double StalledSeconds,
        bool ShouldProbe,
        bool DataFlowing = false,
        double? BufferingPercent = null,
        double? InputRateBytesPerSec = null,
        double? CacheDurationSeconds = null);

    public readonly record struct PlaybackStreamSignals(
        double? TimePos,
        bool UserPaused,
        bool EofReached,
        bool PausedForCache,
        bool CoreIdle,
        bool IdleActive,
        double? BufferingPercent = null,
        double? InputRateBytesPerSec = null,
        double? CacheDurationSeconds = null);

    /// <summary>
    /// Watches playback progress without any I/O. A stream is considered healthy while its
    /// position advances; it becomes "buffering" after a short freeze. It only escalates to
    /// "unresponsive" once the upstream has delivered no bytes for a sustained period and the
    /// startup grace window has passed, so a slow source that is still downloading is never
    /// reported as dead. The owner decides how to probe the upstream.
    /// </summary>
    public sealed class PlaybackStallWatchdog
    {
        public const double BufferingThresholdSeconds = 1.5;
        /// <summary>How long the upstream may deliver no bytes at all before the stall is considered a failure.</summary>
        public const double ProbeThresholdSeconds = 10.0;
        public const double ProbeIntervalSeconds = 10.0;
        public const double PositionEpsilonSeconds = 0.05;
        /// <summary>Grace window before the first decoded frame: a slow start stays "buffering".</summary>
        public const double StartupGraceSeconds = 20.0;

        private bool _hasAnchor;
        private double _anchorPos;
        private DateTime _anchorUtc;
        private DateTime _lastProbeUtc = DateTime.MinValue;
        private DateTime _lastDataUtc;
        private bool _cachePaused;
        private bool _hasStarted;

        public PlaybackStallState State { get; private set; } = PlaybackStallState.Healthy;
        public double StalledSeconds { get; private set; }

        public void Reset()
        {
            _hasAnchor = false;
            _anchorPos = 0;
            _anchorUtc = default;
            _lastProbeUtc = DateTime.MinValue;
            _lastDataUtc = default;
            _cachePaused = false;
            _hasStarted = false;
            State = PlaybackStallState.Healthy;
            StalledSeconds = 0;
        }

        /// <summary>Drops the cached probe timestamp so the next unresponsive tick probes immediately.</summary>
        public void ResetProbeTimer()
        {
            _lastProbeUtc = DateTime.MinValue;
        }

        public PlaybackStallObservation Observe(DateTime nowUtc, PlaybackStreamSignals signals)
        {
            // A user pause, a finished archive or an idle core are not network stalls.
            if (signals.UserPaused || signals.EofReached || signals.IdleActive)
            {
                LogStateChange(
                    PlaybackStallState.Healthy,
                    signals.UserPaused ? "user_paused" : signals.EofReached ? "eof" : "idle_active",
                    signals,
                    StalledSeconds,
                    false);
                _cachePaused = false;
                Anchor(nowUtc, double.NaN);
                State = PlaybackStallState.Healthy;
                StalledSeconds = 0;
                return new PlaybackStallObservation(PlaybackStallState.Healthy, 0, false);
            }

            var pos = signals.TimePos;
            var moved = pos.HasValue && _hasAnchor && !double.IsNaN(_anchorPos)
                && Math.Abs(pos.Value - _anchorPos) > PositionEpsilonSeconds;
            // Any non-zero time-pos means at least one frame was decoded; only a stream that has
            // never left 0 is still in its startup window.
            if (pos.HasValue && pos.Value > PositionEpsilonSeconds)
                _hasStarted = true;

            // Bytes arrived from upstream: remember it so a slow-but-alive source is never
            // escalated to "unresponsive".
            var dataFlowing = (signals.InputRateBytesPerSec ?? 0) > 0;
            if (dataFlowing) _lastDataUtc = nowUtc;

            // mpv's paused-for-cache is the authoritative "not playable yet" signal. Release it
            // before waiting for the first advancing time-pos sample, so the notice disappears as
            // soon as playback is allowed to continue instead of lingering for an extra tick.
            var cachePauseReleased = _cachePaused && !signals.PausedForCache;
            var cachePauseStarted = !_cachePaused && signals.PausedForCache;
            _cachePaused = signals.PausedForCache;

            if (signals.PausedForCache)
            {
                // paused-for-cache is authoritative even if time-pos still creeps forward while the
                // core is waiting for data. Only the start of the cache underrun establishes the
                // anchor; subsequent samples must not keep resetting the elapsed buffer time.
                if (cachePauseStarted || !_hasAnchor || (pos.HasValue && double.IsNaN(_anchorPos)))
                {
                    Anchor(nowUtc, pos ?? double.NaN);
                }

                var cacheStalled = Math.Max(0, (nowUtc - _anchorUtc).TotalSeconds);
                StalledSeconds = cacheStalled;
                if (!ShouldEscalate(nowUtc, cacheStalled, dataFlowing))
                {
                    LogStateChange(PlaybackStallState.Buffering, "paused_for_cache", signals, cacheStalled, dataFlowing);
                    State = PlaybackStallState.Buffering;
                    return Observation(PlaybackStallState.Buffering, cacheStalled, false, dataFlowing, signals);
                }

                LogStateChange(PlaybackStallState.Unresponsive, "paused_for_cache_escalated", signals, cacheStalled, dataFlowing);
                State = PlaybackStallState.Unresponsive;
                var shouldProbeCache = (nowUtc - _lastProbeUtc).TotalSeconds >= ProbeIntervalSeconds;
                if (shouldProbeCache) _lastProbeUtc = nowUtc;
                return Observation(PlaybackStallState.Unresponsive, cacheStalled, shouldProbeCache, dataFlowing, signals);
            }

            if (cachePauseReleased)
            {
                LogStateChange(PlaybackStallState.Healthy, "cache_pause_released", signals, StalledSeconds, dataFlowing);
                // The cache underrun is over. Start a fresh grace period even if time-pos still
                // reports the previous frame on this tick.
                Anchor(nowUtc, pos ?? double.NaN);
                State = PlaybackStallState.Healthy;
                StalledSeconds = 0;
                return new PlaybackStallObservation(PlaybackStallState.Healthy, 0, false);
            }

            if (moved)
            {
                LogStateChange(PlaybackStallState.Healthy, "position_advanced", signals, StalledSeconds, dataFlowing);
                Anchor(nowUtc, pos!.Value);
                State = PlaybackStallState.Healthy;
                StalledSeconds = 0;
                return new PlaybackStallObservation(PlaybackStallState.Healthy, 0, false);
            }

            if (!_hasAnchor || (pos.HasValue && double.IsNaN(_anchorPos)))
            {
                // First position sample (or resuming from a position-less state): establish the
                // anchor but still evaluate the current mpv signals, e.g. paused-for-cache is a
                // buffering indication even on the very first observation.
                Anchor(nowUtc, pos ?? double.NaN);
            }

            var stalled = Math.Max(0, (nowUtc - _anchorUtc).TotalSeconds);
            StalledSeconds = stalled;
            if (stalled < BufferingThresholdSeconds)
            {
                LogStateChange(PlaybackStallState.Healthy, "below_buffering_threshold", signals, stalled, dataFlowing);
                State = PlaybackStallState.Healthy;
                return new PlaybackStallObservation(PlaybackStallState.Healthy, stalled, false);
            }

            if (!ShouldEscalate(nowUtc, stalled, dataFlowing))
            {
                LogStateChange(PlaybackStallState.Buffering, "no_position_progress", signals, stalled, dataFlowing);
                State = PlaybackStallState.Buffering;
                return Observation(PlaybackStallState.Buffering, stalled, false, dataFlowing, signals);
            }

            LogStateChange(PlaybackStallState.Unresponsive, "no_data_escalated", signals, stalled, dataFlowing);
            State = PlaybackStallState.Unresponsive;
            var shouldProbe = (nowUtc - _lastProbeUtc).TotalSeconds >= ProbeIntervalSeconds;
            if (shouldProbe)
            {
                _lastProbeUtc = nowUtc;
            }
            return Observation(PlaybackStallState.Unresponsive, stalled, shouldProbe, dataFlowing, signals);
        }

        private bool ShouldEscalate(DateTime nowUtc, double stalledSeconds, bool dataFlowing)
        {
            if (dataFlowing) return false;
            if (stalledSeconds < ProbeThresholdSeconds) return false;
            // No byte has arrived for the probe threshold; also wait out the startup grace
            // window when no frame has been decoded yet so a slow first load is not called dead.
            if (!_hasStarted && stalledSeconds < StartupGraceSeconds) return false;
            var noDataSeconds = _lastDataUtc == default
                ? stalledSeconds
                : Math.Max(0, (nowUtc - _lastDataUtc).TotalSeconds);
            return noDataSeconds >= ProbeThresholdSeconds;
        }

        private static PlaybackStallObservation Observation(
            PlaybackStallState state,
            double stalledSeconds,
            bool shouldProbe,
            bool dataFlowing,
            PlaybackStreamSignals signals)
            => new PlaybackStallObservation(
                state,
                stalledSeconds,
                shouldProbe,
                dataFlowing,
                NormalizePercent(signals.BufferingPercent),
                signals.InputRateBytesPerSec is > 0 ? signals.InputRateBytesPerSec : null,
                signals.CacheDurationSeconds is >= 0 ? signals.CacheDurationSeconds : null);

        private static double? NormalizePercent(double? percent)
            => percent.HasValue && !double.IsNaN(percent.Value) && percent.Value >= 0 && percent.Value <= 100
                ? percent.Value
                : null;

        private void Anchor(DateTime nowUtc, double pos)
        {
            // A fresh anchor (progress, pause, end of file) starts a new probe cycle.
            _lastProbeUtc = DateTime.MinValue;
            _lastDataUtc = nowUtc;
            _hasAnchor = true;
            _anchorPos = pos;
            _anchorUtc = nowUtc;
        }

        private void LogStateChange(PlaybackStallState next, string reason, PlaybackStreamSignals signals, double stalledSeconds, bool dataFlowing)
        {
            if (State == next) return;
            var rate = signals.InputRateBytesPerSec ?? 0;
            var cacheSec = signals.CacheDurationSeconds ?? 0;
            Logger.Debug($"[Playback] 卡顿状态转换 state={State}->{next} reason={reason} stalled={stalledSeconds:0.0}s dataFlowing={dataFlowing} rate={rate:0} cacheSec={cacheSec:0.#} pausedForCache={signals.PausedForCache} eof={signals.EofReached} userPaused={signals.UserPaused} idle={signals.IdleActive}");
        }

        /// <summary>Reads the mpv signals needed by <see cref="Observe"/> from a live or fake engine.</summary>
        public static PlaybackStreamSignals Capture(IPlayerEngine? engine, double? timePos, bool userPaused)
        {
            if (engine == null)
            {
                return new PlaybackStreamSignals(timePos, true, false, false, true, true);
            }

            bool eof = false;
            try { eof = engine.IsEofReached(); } catch { }
            return new PlaybackStreamSignals(
                timePos,
                userPaused,
                eof,
                SafeBool(engine, "paused-for-cache"),
                SafeBool(engine, "core-idle"),
                SafeBool(engine, "idle-active"),
                SafeDouble(engine, "cache-buffering-state"),
                SafeDouble(engine, "raw-input-rate"),
                SafeDouble(engine, "demuxer-cache-time"));
        }

        private static bool SafeBool(IPlayerEngine engine, string name)
        {
            try { return engine.GetPropertyBool(name) == true; } catch { return false; }
        }

        private static double? SafeDouble(IPlayerEngine engine, string name)
        {
            try { return engine.GetPropertyDouble(name); } catch { return null; }
        }
    }
}
