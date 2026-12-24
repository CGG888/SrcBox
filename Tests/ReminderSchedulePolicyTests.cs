using System;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ReminderSchedulePolicyTests
    {
        private static readonly DateTime StartUtc = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);

        private static ScheduledReminder Reminder(string action, int preAlertSeconds = 0)
        {
            return new ScheduledReminder
            {
                Id = "r1",
                Action = action,
                StartAtUtc = StartUtc,
                PreAlertSeconds = preAlertSeconds
            };
        }

        [TestMethod]
        public void Recording_PreAlertDoesNotMoveTheRecordingDeadline()
        {
            var reminder = Reminder("record_front", 30);

            Assert.AreEqual(StartUtc.AddSeconds(-30), ReminderSchedulePolicy.GetDueAtUtc(reminder, preAlertShown: false));
            Assert.AreEqual(StartUtc, ReminderSchedulePolicy.GetDueAtUtc(reminder, preAlertShown: true));
            Assert.IsTrue(ReminderSchedulePolicy.IsWithinPreAlertWindow(reminder, StartUtc.AddSeconds(-10)));
            Assert.IsFalse(ReminderSchedulePolicy.IsWithinPreAlertWindow(reminder, StartUtc));
        }

        [TestMethod]
        public void Recording_WithoutPreAlert_IsDueAtStart()
        {
            var reminder = Reminder("record_back");

            Assert.AreEqual(StartUtc, ReminderSchedulePolicy.GetDueAtUtc(reminder, preAlertShown: false));
            Assert.IsFalse(ReminderSchedulePolicy.IsWithinPreAlertWindow(reminder, StartUtc.AddSeconds(-1)));
        }

        [TestMethod]
        public void AutoplayAndPlainReminders_KeepTheirExistingLeadTime()
        {
            Assert.AreEqual(StartUtc.AddSeconds(-20),
                ReminderSchedulePolicy.GetDueAtUtc(Reminder("play", 20), preAlertShown: false));
            Assert.AreEqual(StartUtc.AddSeconds(-20),
                ReminderSchedulePolicy.GetDueAtUtc(Reminder("notify", 20), preAlertShown: false));
            Assert.AreEqual(StartUtc,
                ReminderSchedulePolicy.GetDueAtUtc(Reminder("notify"), preAlertShown: false));
        }

        [TestMethod]
        public void AutoplayCountdown_UsesRemainingTimeToStart()
        {
            var reminder = Reminder("play", 60);

            Assert.AreEqual(60, ReminderSchedulePolicy.GetAutoplayCountdownSeconds(reminder, StartUtc.AddSeconds(-60)));
            Assert.AreEqual(30, ReminderSchedulePolicy.GetAutoplayCountdownSeconds(reminder, StartUtc.AddSeconds(-30)));
            Assert.AreEqual(1, ReminderSchedulePolicy.GetAutoplayCountdownSeconds(reminder, StartUtc.AddMilliseconds(-100)));
            Assert.AreEqual(0, ReminderSchedulePolicy.GetAutoplayCountdownSeconds(reminder, StartUtc));
            Assert.AreEqual(0, ReminderSchedulePolicy.GetAutoplayCountdownSeconds(reminder, StartUtc.AddSeconds(1)));
        }

        [TestMethod]
        public void GraceWindow_AcceptsLateDeliveryButNotExpiredOccurrences()
        {
            Assert.IsTrue(ReminderSchedulePolicy.IsWithinGrace(StartUtc, StartUtc));
            Assert.IsTrue(ReminderSchedulePolicy.IsWithinGrace(StartUtc, StartUtc.AddSeconds(ReminderSchedulePolicy.GraceSeconds)));
            Assert.IsFalse(ReminderSchedulePolicy.IsWithinGrace(StartUtc, StartUtc.AddSeconds(ReminderSchedulePolicy.GraceSeconds + 1)));
        }

        [TestMethod]
        public void RecordingTrigger_IsRetriedUntilTheConsumerExplicitlyDecides()
        {
            var pending = new ScheduledRecordingTriggerArgs("r1", "record_front", "c1", "Channel", null,
                "Program", StartUtc.ToLocalTime(), StartUtc.AddMinutes(30).ToLocalTime(), null, "default", 30);
            Assert.AreEqual(RecordingTriggerDisposition.Retry, pending.Disposition);

            var accepted = new ScheduledRecordingTriggerArgs("r2", "record_front", "c1", "Channel", null,
                "Program", StartUtc.ToLocalTime(), StartUtc.AddMinutes(30).ToLocalTime(), null, "default", 30);
            accepted.Accept();
            Assert.AreEqual(RecordingTriggerDisposition.Accepted, accepted.Disposition);

            var rejected = new ScheduledRecordingTriggerArgs("r3", "record_back", "c1", "Channel", null,
                "Program", StartUtc.ToLocalTime(), StartUtc.AddMinutes(30).ToLocalTime(), null, "default", 30);
            rejected.Reject("busy");
            Assert.AreEqual(RecordingTriggerDisposition.Rejected, rejected.Disposition);
            Assert.AreEqual("busy", rejected.RejectionReason);
        }
    }
}
