using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

        [TestMethod]
        public void BackRecording_WritesInitialSidecarAndRefreshesItOnCompletion()
        {
            var root = Path.Combine(Path.GetTempPath(), "srcbox-backmeta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                using var manager = new ScheduledRecordingManager();
                var start = DateTime.Now;
                var finalPath = Path.Combine(root, "20261225_120000_123500_新闻.ts");
                var sidecar = Path.ChangeExtension(finalPath, ".json");
                var completedSeen = new System.Threading.Tasks.TaskCompletionSource<bool>(
                    System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);

                var info = new ScheduledRecordingInfo
                {
                    Type = RecordingType.Back,
                    ChannelName = "CCTV-1",
                    ProgramTitle = "新闻",
                    ScheduledStart = start,
                    ScheduledEnd = start.AddMinutes(35),
                    FilePath = finalPath
                };
                manager.RecordingUpdated += (_, e) =>
                {
                    if (e.Id == info.Id && e.Status != ScheduledRecordingStatus.Recording)
                        completedSeen.TrySetResult(true);
                };

                var captureStarted = new System.Threading.Tasks.TaskCompletionSource<bool>(
                    System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseCapture = new System.Threading.Tasks.TaskCompletionSource<bool>(
                    System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                var backend = new FakeBackBackend(async (_, outputPath, _, _, _) =>
                {
                    File.WriteAllBytes(outputPath, new byte[1024]);
                    captureStarted.TrySetResult(true);
                    await releaseCapture.Task;
                    return 1024L;
                });

                var id = manager.StartBackRecording(info, (recId, _, duration) =>
                    new BackgroundRecordingInstance(recId, "http://example/live.ts", finalPath, duration, backend));

                Assert.AreEqual(info.Id, id, "The background capture must start");
                Assert.IsTrue(captureStarted.Task.Wait(TimeSpan.FromSeconds(10)), "The capture must begin writing");
                Assert.IsTrue(File.Exists(sidecar), "The initial sidecar must exist while the capture is running");
                var initialJson = File.ReadAllText(sidecar);
                StringAssert.Contains(initialJson, "新闻");
                StringAssert.Contains(initialJson, "start_utc");
                Assert.IsFalse(initialJson.Contains("\"end_utc\":\""), "No end time may be claimed before the capture finishes");

                releaseCapture.TrySetResult(true);
                Assert.IsTrue(completedSeen.Task.Wait(TimeSpan.FromSeconds(10)), "The capture must complete");
                Assert.AreEqual(ScheduledRecordingStatus.Completed, info.Status);
                var finalJson = File.ReadAllText(sidecar);
                StringAssert.Contains(finalJson, "\"end_utc\":\"", "The completed capture must record its end time");

                // A user stop after data must also keep the media and refresh the sidecar.
                var stoppedPath = Path.Combine(root, "20261225_130000_133000_午间新闻.ts");
                var stoppedSidecar = Path.ChangeExtension(stoppedPath, ".json");
                var stoppedInfo = new ScheduledRecordingInfo
                {
                    Type = RecordingType.Back,
                    ChannelName = "CCTV-1",
                    ProgramTitle = "午间新闻",
                    ScheduledStart = DateTime.Now,
                    ScheduledEnd = DateTime.Now.AddMinutes(30),
                    FilePath = stoppedPath
                };
                var stopSeen = new System.Threading.Tasks.TaskCompletionSource<bool>(
                    System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                manager.RecordingUpdated += (_, e) =>
                {
                    if (e.Id == stoppedInfo.Id && e.Status == ScheduledRecordingStatus.Stopped && e.SizeBytes == 512)
                        stopSeen.TrySetResult(true);
                };
                var writing = new System.Threading.Tasks.TaskCompletionSource<bool>(
                    System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                var blockingBackend = new FakeBackBackend(async (_, outputPath, _, _, ct) =>
                {
                    File.WriteAllBytes(outputPath, new byte[512]);
                    writing.TrySetResult(true);
                    await System.Threading.Tasks.Task.Delay(-1, ct);
                    return 0;
                });
                var stoppedId = manager.StartBackRecording(stoppedInfo, (recId, _, duration) =>
                    new BackgroundRecordingInstance(recId, "http://example/live2.ts", stoppedPath, duration, blockingBackend));
                Assert.AreEqual(stoppedInfo.Id, stoppedId);

                Assert.IsTrue(writing.Task.Wait(TimeSpan.FromSeconds(10)), "The capture must begin writing");
                manager.StopRecording(stoppedInfo.Id);
                Assert.IsTrue(stopSeen.Task.Wait(TimeSpan.FromSeconds(10)), "The stopped capture must settle");

                Assert.AreEqual(ScheduledRecordingStatus.Stopped, stoppedInfo.Status);
                Assert.IsTrue(File.Exists(stoppedPath), "Captured media must survive a user stop");
                var stoppedJson = File.ReadAllText(stoppedSidecar);
                StringAssert.Contains(stoppedJson, "\"end_utc\":\"", "A stopped capture must still record its end time");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private sealed class FakeBackBackend : IBackgroundRecordingBackend
        {
            private readonly Func<string, string, int, Action<long, TimeSpan, double>, CancellationToken, Task<long>> _handler;

            public FakeBackBackend(Func<string, string, int, Action<long, TimeSpan, double>, CancellationToken, Task<long>> handler)
                => _handler = handler;

            public Task<long> RecordAsync(string url, string outputPath, int durationSeconds,
                Action<long, TimeSpan, double> onProgress, CancellationToken cancellationToken)
                => _handler(url, outputPath, durationSeconds, onProgress, cancellationToken);
        }
    }
}
