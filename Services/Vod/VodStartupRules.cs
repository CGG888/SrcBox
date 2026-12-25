using System;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Pure startup-watchdog rules shared by the live VOD session and its unit tests:
    /// decides when to show the deferred poster loading page, when recovery skips the grace window,
    /// and when a reported mpv position genuinely proves the newly requested episode started playing.
    /// </summary>
    public static class VodStartupRules
    {
        public const int StartupNoticeDelayMs = 1000;
        public const int StartupPollIntervalMs = 250;
        public const int MinLoadAgeForStartedMs = 250;
        public const double StartedPositionEpsilonSeconds = 0.05;
        public const double StalePreviousPositionThresholdSeconds = 5.0;
        public const double StalePreviousPositionMarginSeconds = 1.0;

        /// <summary>
        /// Recovery retries (switching lines/sites or reconnecting) keep the loading page visible
        /// continuously instead of hiding it for another grace window on every retry attempt.
        /// </summary>
        public static bool ShouldShowStartupNoticeImmediately(bool isRecovering, int recoveryStage)
            => isRecovering || recoveryStage > 0;

        /// <summary>
        /// True when the startup watchdog should reveal the loading page on this tick.
        /// </summary>
        public static bool ShouldShowStartupNotice(
            bool isRecovering,
            int recoveryStage,
            bool alreadyShown,
            double elapsedMs)
        {
            if (alreadyShown) return false;
            if (ShouldShowStartupNoticeImmediately(isRecovering, recoveryStage)) return true;
            return elapsedMs >= StartupNoticeDelayMs;
        }

        /// <summary>
        /// True only when mpv is actively rendering the newly loaded stream (neither idle nor
        /// core-idle, not still reporting the previous episode's path or residual timestamp).
        /// For duration-less streams (e.g. live-paced HTTP MPEG-TS), a fresh advancing position
        /// after <see cref="MinLoadAgeForStartedMs"/> is accepted without waiting for duration &gt; 0.
        /// </summary>
        public static bool HasPlaybackStarted(
            double? timePos,
            double? duration,
            double loadAgeMs,
            bool idleActive,
            bool coreIdle,
            string? expectedMediaUrl,
            string? activeMediaPath,
            double? previousEpisodePos = null)
        {
            if (idleActive || coreIdle) return false;
            if (!timePos.HasValue || !double.IsFinite(timePos.Value) || timePos.Value <= StartedPositionEpsilonSeconds)
                return false;

            if (!string.IsNullOrWhiteSpace(expectedMediaUrl) &&
                !string.IsNullOrWhiteSpace(activeMediaPath) &&
                !MediaPathsMatch(expectedMediaUrl, activeMediaPath))
            {
                return false;
            }

            if (previousEpisodePos.HasValue &&
                double.IsFinite(previousEpisodePos.Value) &&
                previousEpisodePos.Value >= StalePreviousPositionThresholdSeconds &&
                timePos.Value >= previousEpisodePos.Value - StalePreviousPositionMarginSeconds)
            {
                return false;
            }

            if (duration.HasValue && double.IsFinite(duration.Value) && duration.Value > 0)
                return true;

            return loadAgeMs >= MinLoadAgeForStartedMs;
        }

        static bool MediaPathsMatch(string expectedUrl, string activePath)
        {
            var a = NormalizeMediaPath(expectedUrl);
            var b = NormalizeMediaPath(activePath);
            if (a.Length == 0 || b.Length == 0) return true;
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        static string NormalizeMediaPath(string raw)
        {
            var trimmed = raw.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                var builder = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty };
                return builder.Uri.AbsoluteUri;
            }
            return trimmed;
        }
    }
}
