using System;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>Pure decision rules for VOD intro/outro skipping, kept separate for unit tests.</summary>
    public static class VodSkipPlaybackRules
    {
        /// <summary>
        /// Returns the intro end position to seek to when playback is still inside the intro and the
        /// skip has not already been applied for the current episode attempt.
        /// </summary>
        public static double? GetIntroSeekTarget(VodSkipEntry? entry, double position, double duration, bool alreadyApplied)
        {
            if (entry == null || !entry.Enabled || alreadyApplied || entry.IntroSeconds <= 0) return null;
            if (duration <= 1 || position < 0) return null;
            var target = Math.Min(entry.IntroSeconds, Math.Max(0, duration - 5));
            if (target <= 1 || position >= target - 1) return null;
            return target;
        }

        /// <summary>True when playback has reached the configured outro start position.</summary>
        public static bool IsInOutro(VodSkipEntry? entry, double position, double duration)
        {
            if (entry == null || !entry.Enabled || entry.OutroSeconds <= 0) return false;
            return duration > entry.OutroSeconds + 1 && position >= entry.OutroSeconds;
        }

        /// <summary>
        /// True only when the stream itself supports random seeking. A cache-only stream reports
        /// partially-seekable=true even while seekable=yes; seeking it beyond the live buffer stalls.
        /// </summary>
        public static bool CanAutoSeek(bool? seekable, bool? partiallySeekable)
            => seekable != false && partiallySeekable != true;
    }
}
