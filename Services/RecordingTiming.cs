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
    }
}
