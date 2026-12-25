using System;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    /// <summary>
    /// When a stream that never produced a picture should be re-requested. Relay served archives
    /// (RTSP/PLTV <c>playseek</c> windows) regularly answer one session with nothing at all and start fine when
    /// the very same url is asked again - the reporter who supplied the logs only got a picture on his third
    /// click of the same window - so an archive load is re-requested until <see cref="MaxArchiveAttempts"/>
    /// sessions have been tried.
    /// </summary>
    internal static class PlaybackStartRetryPolicy
    {
        /// <summary>Sessions tried for one archive window before the stream is declared dead.</summary>
        internal const int MaxArchiveAttempts = 3;
        internal const double TieredFirstFrameSeconds = 3;
        internal const double TieredMaxBackoffSeconds = 4;

        /// <summary>Seconds a playback attempt gets to show its first frame (same budget the live path uses).</summary>
        internal static double WaitSeconds(double sourceTimeoutSec) => Math.Max(3, sourceTimeoutSec);

        /// <summary>
        /// Opt-in CAP-TIMEOUT attempt budget: first-frame 3s plus a 1s / 2s / 4s backoff for the
        /// first, second and later retries. Callers without the switch keep WaitSeconds unchanged.
        /// </summary>
        internal static double TieredAttemptWaitSeconds(int attemptsMade)
        {
            var retryIndex = Math.Clamp(attemptsMade - 1, 0, 2);
            var backoff = Math.Min(TieredMaxBackoffSeconds, 1 << retryIndex);
            return TieredFirstFrameSeconds + backoff;
        }

        /// <summary>
        /// True when an archive load with no picture yet should be asked for again. Live playback is excluded:
        /// it has its own source-timeout / auto-degrade path, and a retry there would fight it.
        /// </summary>
        internal static bool ShouldRetryArchive(bool archivePlayback, int attemptsMade, double waitedSeconds, double sourceTimeoutSec, bool tieredTimeouts = false)
        {
            var waitBudget = tieredTimeouts
                ? TieredAttemptWaitSeconds(attemptsMade)
                : WaitSeconds(sourceTimeoutSec);
            return archivePlayback && attemptsMade < MaxArchiveAttempts && waitedSeconds > waitBudget;
        }
    }
}
