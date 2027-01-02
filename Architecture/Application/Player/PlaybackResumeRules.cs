using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    public enum PlaybackResumeAction
    {
        /// <summary>Stop guarding: the stream is healthy, the user paused again or the stream changed.</summary>
        None = 0,
        /// <summary>Keep observing: the resumed stream has not proven dead yet.</summary>
        Wait = 1,
        /// <summary>Rebuild the connection for the current mode and resume from the saved position.</summary>
        Rebuild = 2
    }

    /// <summary>
    /// Pure decision rules for resuming playback after a user pause. A long pause lets the upstream
    /// close the idle connection (live relay timeout, signed archive/VOD URLs), so resuming can
    /// leave mpv on a dead socket. Short pauses stay on the existing zero-delay path; long pauses
    /// rebuild eagerly; medium pauses get a short guard that only rebuilds when the resumed stream
    /// shows neither position progress nor incoming bytes.
    /// </summary>
    public static class PlaybackResumeRules
    {
        /// <summary>Pauses shorter than this are left entirely to the existing resume path.</summary>
        public const double MinPausedSecondsForGuard = 5.0;
        /// <summary>Pauses at least this long rebuild the connection immediately on resume.</summary>
        public const double DirectRebuildSeconds = 15.0;
        /// <summary>How long the resumed stream gets to show progress before a rebuild is requested.</summary>
        public const double GuardDetectSeconds = 3.0;
        /// <summary>Readahead window used while a VOD stream is paused so mpv keeps buffering in the background.</summary>
        public const int PausedReadaheadSeconds = 3600;
        public const double PositionEpsilonSeconds = 0.05;

        /// <summary>True when the pause is long enough to be worth watching after resume.</summary>
        public static bool ShouldArmGuard(double pausedSeconds)
        {
            var arm = pausedSeconds >= MinPausedSecondsForGuard;
            if (arm)
            {
                Logger.Debug($"[Playback] 续播守卫判定 arm=True pausedSec={pausedSeconds:0.#} thresholdSec={MinPausedSecondsForGuard:0.#}");
            }
            return arm;
        }

        /// <summary>
        /// True when the paused stream should be rebuilt outright instead of probed. A stream that
        /// kept buffering while paused (VOD) is still alive on resume and must never be rebuilt
        /// eagerly; the guard decides once it actually stalls.
        /// </summary>
        public static bool ShouldRebuildImmediately(double pausedSeconds, bool bufferedWhilePaused = false)
        {
            var rebuild = pausedSeconds >= DirectRebuildSeconds && !bufferedWhilePaused;
            if (rebuild)
            {
                Logger.Debug($"[Playback] 暂停恢复判定 action=RebuildImmediately pausedSec={pausedSeconds:0.#} bufferedWhilePaused={bufferedWhilePaused} thresholdSec={DirectRebuildSeconds:0.#}");
            }
            return rebuild;
        }

        public static PlaybackResumeAction Decide(
            double elapsedSinceResume,
            bool userPaused,
            bool sameStream,
            bool alreadyRebuilt,
            bool positionAdvanced,
            double? inputRateBytesPerSec,
            bool eofReached,
            bool idleActive)
        {
            if (userPaused || !sameStream || alreadyRebuilt) return PlaybackResumeAction.None;
            var rate = inputRateBytesPerSec ?? 0;
            if (eofReached || idleActive)
            {
                Logger.Debug($"[Playback] 续播守卫判定 action=Rebuild reason={(eofReached ? "eof" : "idle_active")} elapsed={elapsedSinceResume:0.#}s positionAdvanced={positionAdvanced} rate={rate:0}");
                return PlaybackResumeAction.Rebuild;
            }
            if (positionAdvanced) return PlaybackResumeAction.None;
            if (rate > 0) return PlaybackResumeAction.None;
            if (elapsedSinceResume >= GuardDetectSeconds)
            {
                Logger.Debug($"[Playback] 续播守卫判定 action=Rebuild reason=no_progress_no_data elapsed={elapsedSinceResume:0.#}s positionAdvanced={positionAdvanced} rate={rate:0}");
                return PlaybackResumeAction.Rebuild;
            }
            return PlaybackResumeAction.Wait;
        }
    }
}
