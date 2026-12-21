using System;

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
        bool ShouldProbe);

    public readonly record struct PlaybackStreamSignals(
        double? TimePos,
        bool UserPaused,
        bool EofReached,
        bool PausedForCache,
        bool CoreIdle,
        bool IdleActive);

    /// <summary>
    /// Watches playback progress without any I/O. A stream is considered healthy while its
    /// position advances; it becomes "buffering" after a short freeze and "unresponsive" once
    /// the freeze exceeds the probe threshold. The owner decides how to probe the upstream.
    /// </summary>
    public sealed class PlaybackStallWatchdog
    {
        public const double BufferingThresholdSeconds = 1.5;
        public const double ProbeThresholdSeconds = 6.0;
        public const double ProbeIntervalSeconds = 10.0;
        public const double PositionEpsilonSeconds = 0.05;

        private bool _hasAnchor;
        private double _anchorPos;
        private DateTime _anchorUtc;
        private DateTime _lastProbeUtc = DateTime.MinValue;
        private bool _cachePaused;

        public PlaybackStallState State { get; private set; } = PlaybackStallState.Healthy;
        public double StalledSeconds { get; private set; }

        public void Reset()
        {
            _hasAnchor = false;
            _anchorPos = 0;
            _anchorUtc = default;
            _lastProbeUtc = DateTime.MinValue;
            _cachePaused = false;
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
                _cachePaused = false;
                Anchor(nowUtc, double.NaN);
                State = PlaybackStallState.Healthy;
                StalledSeconds = 0;
                return new PlaybackStallObservation(PlaybackStallState.Healthy, 0, false);
            }

            var pos = signals.TimePos;
            var moved = pos.HasValue && _hasAnchor && !double.IsNaN(_anchorPos)
                && Math.Abs(pos.Value - _anchorPos) > PositionEpsilonSeconds;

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
                if (cacheStalled < ProbeThresholdSeconds)
                {
                    State = PlaybackStallState.Buffering;
                    return new PlaybackStallObservation(PlaybackStallState.Buffering, cacheStalled, false);
                }

                State = PlaybackStallState.Unresponsive;
                var shouldProbeCache = (nowUtc - _lastProbeUtc).TotalSeconds >= ProbeIntervalSeconds;
                if (shouldProbeCache) _lastProbeUtc = nowUtc;
                return new PlaybackStallObservation(PlaybackStallState.Unresponsive, cacheStalled, shouldProbeCache);
            }

            if (cachePauseReleased)
            {
                // The cache underrun is over. Start a fresh grace period even if time-pos still
                // reports the previous frame on this tick.
                Anchor(nowUtc, pos ?? double.NaN);
                State = PlaybackStallState.Healthy;
                StalledSeconds = 0;
                return new PlaybackStallObservation(PlaybackStallState.Healthy, 0, false);
            }

            if (moved)
            {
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
                State = PlaybackStallState.Healthy;
                return new PlaybackStallObservation(PlaybackStallState.Healthy, stalled, false);
            }

            if (stalled < ProbeThresholdSeconds)
            {
                State = PlaybackStallState.Buffering;
                return new PlaybackStallObservation(PlaybackStallState.Buffering, stalled, false);
            }

            State = PlaybackStallState.Unresponsive;
            var shouldProbe = (nowUtc - _lastProbeUtc).TotalSeconds >= ProbeIntervalSeconds;
            if (shouldProbe)
            {
                _lastProbeUtc = nowUtc;
            }
            return new PlaybackStallObservation(PlaybackStallState.Unresponsive, stalled, shouldProbe);
        }

        private void Anchor(DateTime nowUtc, double pos)
        {
            // A fresh anchor (progress, pause, end of file) starts a new probe cycle.
            _lastProbeUtc = DateTime.MinValue;
            _hasAnchor = true;
            _anchorPos = pos;
            _anchorUtc = nowUtc;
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
                SafeBool(engine, "idle-active"));
        }

        private static bool SafeBool(IPlayerEngine engine, string name)
        {
            try { return engine.GetPropertyBool(name) == true; } catch { return false; }
        }
    }
}
