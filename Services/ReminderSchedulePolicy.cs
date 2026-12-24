using System;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Pure scheduling rules shared by the reminder timer and its tests.
    /// A recording pre-alert is only a notification window; recording is due at StartAtUtc.
    /// </summary>
    internal static class ReminderSchedulePolicy
    {
        internal const int GraceSeconds = 120;

        internal static bool IsRecordingAction(string? action)
        {
            return !string.IsNullOrEmpty(action) &&
                   action.StartsWith("record", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsAutoplayAction(string? action)
        {
            return string.Equals(action, "play", StringComparison.OrdinalIgnoreCase);
        }

        internal static DateTime GetPreAlertAtUtc(ScheduledReminder reminder)
        {
            return reminder.StartAtUtc.AddSeconds(-Math.Max(0, reminder.PreAlertSeconds));
        }

        /// <summary>
        /// Seconds that a playback toast should stay visible when it is created at <paramref name="utcNow"/>.
        /// A reminder restored inside its pre-alert window must not restart the full lead time. At or after
        /// the scheduled start the result is zero, so the toast does not fall back to its informational delay.
        /// </summary>
        internal static int GetAutoplayCountdownSeconds(ScheduledReminder reminder, DateTime utcNow)
        {
            var remainingSeconds = (reminder.StartAtUtc - utcNow).TotalSeconds;
            if (remainingSeconds <= 0) return 0;
            if (remainingSeconds >= int.MaxValue) return int.MaxValue;
            return (int)Math.Ceiling(remainingSeconds);
        }

        internal static DateTime GetDueAtUtc(ScheduledReminder reminder, bool preAlertShown)
        {
            if (IsAutoplayAction(reminder.Action))
            {
                return reminder.PreAlertSeconds > 0 ? GetPreAlertAtUtc(reminder) : reminder.StartAtUtc;
            }

            if (IsRecordingAction(reminder.Action))
            {
                return !preAlertShown && reminder.PreAlertSeconds > 0
                    ? GetPreAlertAtUtc(reminder)
                    : reminder.StartAtUtc;
            }

            return GetPreAlertAtUtc(reminder);
        }

        internal static bool IsWithinPreAlertWindow(ScheduledReminder reminder, DateTime utcNow)
        {
            return reminder.PreAlertSeconds > 0 &&
                   utcNow >= GetPreAlertAtUtc(reminder) &&
                   utcNow < reminder.StartAtUtc;
        }

        internal static bool IsWithinGrace(DateTime triggerAtUtc, DateTime utcNow)
        {
            return (utcNow - triggerAtUtc).TotalSeconds <= GraceSeconds;
        }
    }
}
