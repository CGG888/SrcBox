using System;
using System.Linq;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class RecordingRegistrationTests
    {
        private static ScheduledRecordingInfo CreateRealtime(string title = "Live") => new()
        {
            Type = RecordingType.Realtime,
            ChannelId = "channel-1",
            ChannelName = "Channel 1",
            ProgramTitle = title,
            ScheduledStart = DateTime.Now,
            ScheduledEnd = DateTime.Now
        };

        [TestMethod]
        public void RealtimeCapture_IsRegisteredImmediatelyAndPublishesProgressAndStop()
        {
            using var manager = new ScheduledRecordingManager();
            var info = CreateRealtime();
            string? requestedStopId = null;
            manager.StopOwnedRecordingRequested += (_, id) => requestedStopId = id;

            Assert.IsTrue(manager.TryStartForegroundRecording(info));

            // The list window loads manager.GetAll(); GetActive() feeds active-only consumers.
            Assert.AreSame(info, manager.GetAll().Single());
            Assert.AreSame(info, manager.GetActive().Single());
            Assert.AreEqual(ScheduledRecordingStatus.Recording, info.Status);
            Assert.AreEqual(RecordingType.Realtime, info.Type);
            Assert.AreEqual(1, manager.ActiveFrontRecordingCount, "The single foreground slot must include realtime capture");
            Assert.IsTrue(manager.IsRealtimeRecordingActive());

            manager.UpdateProgress(info.Id, 4096, TimeSpan.FromSeconds(2));
            Assert.AreEqual(4096, info.SizeBytes);
            Assert.AreEqual(ScheduledRecordingManager.FormatSizeCore(4096), info.SizeLabel);

            manager.StopRecording(info.Id);
            Assert.AreEqual(info.Id, requestedStopId, "Realtime capture must be stopped by its owner, not ignored as a background row");
            Assert.AreEqual(ScheduledRecordingStatus.Stopped, info.Status);
            manager.UpdateStoppedForegroundSize(info.Id, 8192);
            Assert.AreEqual(8192, info.SizeBytes);
            Assert.AreEqual(0, manager.ActiveFrontRecordingCount);

            // A late progress callback from the old capture must not overwrite the final size.
            manager.UpdateProgress(info.Id, 4096, TimeSpan.FromSeconds(3));
            Assert.AreEqual(8192, info.SizeBytes);
        }

        [TestMethod]
        public void StartGuards_AllowRealtimeBesideFutureReservationButNotTwoActiveCaptures()
        {
            using var manager = new ScheduledRecordingManager();
            var reservation = new ScheduledRecordingInfo
            {
                Type = RecordingType.Front,
                ProgramTitle = "Later programme",
                ScheduledStart = DateTime.Now.AddHours(1),
                ScheduledEnd = DateTime.Now.AddHours(2)
            };
            manager.Add(reservation);
            var realtime = CreateRealtime();

            Assert.IsTrue(manager.TryStartForegroundRecording(realtime));
            Assert.IsFalse(manager.TryStartForegroundRecording(reservation),
                "A scheduled front capture must not replace the active realtime capture");
            Assert.AreEqual(ScheduledRecordingStatus.Waiting, reservation.Status);
            Assert.IsFalse(manager.TryStartForegroundRecording(CreateRealtime("Second live")),
                "Only one foreground capture may own the player recording mode");

            manager.StopRecording(realtime.Id);
            Assert.AreEqual(ScheduledRecordingStatus.Stopped, realtime.Status);
            Assert.AreEqual(ScheduledRecordingStatus.Waiting, reservation.Status);
        }

        [TestMethod]
        public void ScheduledFrontCapture_TracksWaitingRecordingAndStoppedFinalSize()
        {
            using var manager = new ScheduledRecordingManager();
            var scheduled = new ScheduledRecordingInfo
            {
                Type = RecordingType.Front,
                ProgramTitle = "Scheduled programme",
                ScheduledStart = DateTime.Now,
                ScheduledEnd = DateTime.Now.AddHours(1)
            };
            string? requestedStopId = null;
            manager.StopOwnedRecordingRequested += (_, id) => requestedStopId = id;

            manager.Add(scheduled);
            Assert.AreSame(scheduled, manager.GetActive().Single());
            Assert.AreEqual(ScheduledRecordingStatus.Waiting, scheduled.Status);

            Assert.IsTrue(manager.TryStartForegroundRecording(scheduled));
            Assert.AreEqual(ScheduledRecordingStatus.Recording, scheduled.Status);
            Assert.AreEqual(1, manager.ActiveFrontRecordingCount);
            Assert.IsFalse(manager.TryStartForegroundRecording(scheduled), "A recording cannot be started twice");

            manager.StopRecording(scheduled.Id);
            Assert.AreEqual(scheduled.Id, requestedStopId);
            Assert.AreEqual(ScheduledRecordingStatus.Stopped, scheduled.Status);
            manager.UpdateStoppedForegroundSize(scheduled.Id, 2048);
            Assert.AreEqual(2048, scheduled.SizeBytes);
        }

        [TestMethod]
        public void ExpiredBackReservation_IsPublishedAsFailedAndNeverReportedAsStarted()
        {
            using var manager = new ScheduledRecordingManager();
            var expired = new ScheduledRecordingInfo
            {
                Type = RecordingType.Back,
                ProgramTitle = "Missed programme",
                ScheduledStart = DateTime.Now.AddHours(-2),
                ScheduledEnd = DateTime.Now.AddHours(-1)
            };
            var factoryCalls = 0;

            var id = manager.StartBackRecording(expired, (_, _, _) =>
            {
                factoryCalls++;
                return null!;
            });

            Assert.IsNull(id, "An expired reservation must not be accepted as a started capture");
            Assert.AreEqual(0, factoryCalls);
            Assert.AreSame(expired, manager.Get(expired.Id));
            Assert.AreSame(expired, manager.GetAll().Single(), "The failed attempt should still be visible in the list");
            Assert.AreEqual(ScheduledRecordingStatus.Failed, expired.Status);
            Assert.AreEqual(0, manager.GetActive().Count);
            Assert.AreEqual(0, manager.ActiveBackRecordingCount);
        }
    }
}
