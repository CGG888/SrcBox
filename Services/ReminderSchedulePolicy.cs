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
