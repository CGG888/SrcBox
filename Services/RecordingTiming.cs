using System;
using System.Threading;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Clock and lifecycle rules shared by foreground and background recording sessions.
    /// Scheduled deadlines are absolute local times; elapsed time never replaces the deadline.
    /// </summary>
    public static class RecordingTiming
    {
        public static bool CanStart(DateTime nowLocal, DateTime scheduledEndLocal)
            => scheduledEndLocal > nowLocal;

        public static TimeSpan Remaining(DateTime nowLocal, DateTime scheduledEndLocal)
        {
            var remaining = scheduledEndLocal - nowLocal;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        public static int ActualDurationMinutes(DateTime startLocal, DateTime endLocal)
            => (int)Math.Max(0, (endLocal - startLocal).TotalMinutes);

        public static bool IsAttemptCurrent(int expectedAttempt, int currentAttempt, CancellationToken token)
            => expectedAttempt == currentAttempt && !token.IsCancellationRequested;

        public static bool IsScheduledChannelCurrent(
            string? expectedId, string? expectedTvgId, string? expectedName,
            string? currentId, string? currentTvgId, string? currentName)
        {
            var hasId = !string.IsNullOrWhiteSpace(expectedId) && !string.IsNullOrWhiteSpace(currentId);
            var hasTvgId = !string.IsNullOrWhiteSpace(expectedTvgId) && !string.IsNullOrWhiteSpace(currentTvgId);
            if (hasId || hasTvgId)
            {
                return (hasId && string.Equals(expectedId, currentId, StringComparison.OrdinalIgnoreCase))
                    || (hasTvgId && string.Equals(expectedTvgId, currentTvgId, StringComparison.OrdinalIgnoreCase));
            }
            return !string.IsNullOrWhiteSpace(expectedName)
                && string.Equals(expectedName, currentName, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsPlaybackReadyForScheduledCapture(
            string? previousPath, string? currentPath, double? timePos, bool requirePathChange)
        {
            if (!timePos.HasValue || timePos.Value <= 0 || string.IsNullOrWhiteSpace(currentPath))
                return false;
            return !requirePathChange
                || !string.Equals(previousPath?.Trim() ?? "", currentPath.Trim(), StringComparison.Ordinal);
        }
    }
}
