using System;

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
        bool Paused);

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
                _lastProgressUtc = nowUtc;
                _hasAnchor = false;
                LastCondition = MultiScreenPlaybackCondition.Healthy;
                return LastCondition;
            }

            var elapsedSinceLoad = (nowUtc - _loadStartedUtc).TotalSeconds;
            if (sample.EofReached || (sample.IdleActive && elapsedSinceLoad >= StartupGraceSeconds))
            {
                LastCondition = MultiScreenPlaybackCondition.Ended;
                return LastCondition;
            }

            if (!sample.PausedForCache && sample.TimePos is double pos)
            {
                if (!_hasAnchor || Math.Abs(pos - _anchorPos) > PositionEpsilonSeconds)
                {
                    _hasAnchor = true;
                    _anchorPos = pos;
                    _lastProgressUtc = nowUtc;
                    LastCondition = MultiScreenPlaybackCondition.Healthy;
                    return LastCondition;
                }
            }

            var stalledSeconds = (nowUtc - _lastProgressUtc).TotalSeconds;
            LastCondition = stalledSeconds >= StallThresholdSeconds
                ? MultiScreenPlaybackCondition.Stalled
                : MultiScreenPlaybackCondition.Healthy;
            return LastCondition;
        }

        /// <summary>True once the current load has been alive long enough to be considered settled.</summary>
        public bool IsStable(DateTime nowUtc)
            => _loaded && (nowUtc - _loadStartedUtc).TotalSeconds >= StablePlaybackSeconds;
    }
}
