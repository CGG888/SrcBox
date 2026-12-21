using System;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Pure position rules shared by the live VOD session and its tests. The final write when a
    /// session ends must keep the position the viewer actually reached: the latest tick is preferred,
    /// while an accepted resume/jump target protects the entry from being reset before mpv reports the
    /// new clock value.
    /// </summary>
    public static class VodProgressRules
    {
        public static double ResolveFinalSeconds(
            double latestTickSeconds,
            double pendingResumeSeconds,
            bool resumeSeekApplied,
            double pendingJumpTargetSeconds)
        {
            var pos = double.IsFinite(latestTickSeconds) ? Math.Max(0, latestTickSeconds) : 0;
            if (!resumeSeekApplied && pendingResumeSeconds > pos) pos = pendingResumeSeconds;
            if (pendingJumpTargetSeconds > pos) pos = pendingJumpTargetSeconds;
            return pos;
        }

        /// <summary>
        /// While a resume or skip seek is still in flight, ticks can still report the old clock value.
        /// Periodic saves must wait for the seek to settle instead of overwriting the saved minute.
        /// </summary>
        public static bool ShouldDeferPeriodicSave(
            double pendingResumeSeconds,
            bool resumeSeekApplied,
            double pendingJumpTargetSeconds)
        {
            if (pendingJumpTargetSeconds >= 0) return true;
            return !resumeSeekApplied && pendingResumeSeconds > 0;
        }

        /// <summary>
        /// Clears the pending seek once mpv's clock reaches (or passes) it. Ticks still reporting the
        /// pre-seek position keep the target alive so an exit cannot lose the resumed minute.
        /// </summary>
        public static double AdvancePendingJumpTarget(double pendingTargetSeconds, double latestTickSeconds)
        {
            if (pendingTargetSeconds < 0) return -1;
            if (!double.IsFinite(latestTickSeconds)) return pendingTargetSeconds;
            return latestTickSeconds >= pendingTargetSeconds - 3 ? -1 : pendingTargetSeconds;
        }
    }
}
