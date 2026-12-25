using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class BackgroundRecordingBackendTests
    {
        private sealed class FakeBackend : IBackgroundRecordingBackend
        {
            public Func<string, string, int, Action<long, TimeSpan, double>, CancellationToken, Task<long>> Handler { get; set; } =
                (_, _, _, _, _) => Task.FromResult(0L);

            public Task<long> RecordAsync(
                string url,
                string tempPath,
                int durationSeconds,
                Action<long, TimeSpan, double> onProgress,
                CancellationToken cancellationToken)
                => Handler(url, tempPath, durationSeconds, onProgress, cancellationToken);
        }

        private static string CreateRoot()
        {
            var root = Path.Combine(Path.GetTempPath(), "SrcBox-backrecord-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static void DeleteRoot(string root)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }

        private sealed class LoopbackMediaServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private readonly byte[] _payload;

            public string Url { get; }

            public LoopbackMediaServer(byte[] payload)
            {
                _payload = payload;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                Url = $"http://127.0.0.1:{port}/recording-sample.ts";
                _ = ServeLoopAsync();
            }

            private async Task ServeLoopAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                    catch { return; }
                    _ = ServeClientAsync(client);
                }
            }

            private async Task ServeClientAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        using var stream = client.GetStream();
                        // Drain the request headers before replying so closing the socket
                        // cannot reset the response on loopback.
                        var buffer = new byte[1024];
                        var received = 0;
                        while (received < buffer.Length)
                        {
                            var read = await stream.ReadAsync(buffer.AsMemory(received), _cts.Token);
                            if (read <= 0) return;
                            received += read;
                            var text = Encoding.ASCII.GetString(buffer, 0, received);
                            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            if (end >= 0) break;
                        }
                        var headers = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\n" +
                            "Content-Type: video/mp2t\r\n" +
                            $"Content-Length: {_payload.Length}\r\n" +
                            "Connection: close\r\n\r\n");
                        await stream.WriteAsync(headers, _cts.Token);
                        await stream.WriteAsync(_payload, _cts.Token);
                        await stream.FlushAsync(_cts.Token);
                    }
                    catch { }
                }
            }

            public void Dispose()
            {
                _cts.Cancel();
                _listener.Stop();
                _cts.Dispose();
            }
        }

        [TestMethod]
        public async Task SuccessfulCapture_WritesFinalFileDirectlyAndPublishesOnce()
        {
            var root = CreateRoot();
            var finalPath = Path.Combine(root, "programme.ts");
            var tempPath = finalPath + ".part.ts";
            var progressSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completedSeen = new TaskCompletionSource<RecordingCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            var progressEvents = new List<RecordingProgressEventArgs>();
            var completionCount = 0;
            var failureCount = 0;
            var fake = new FakeBackend();
            fake.Handler = async (url, temp, duration, report, ct) =>
            {
                Assert.AreEqual("http://gateway.example/live/channel.ts", url);
                Assert.AreEqual(3600, duration);
                Assert.AreEqual(finalPath, temp, "The backend must record straight into the final path");
                await File.WriteAllBytesAsync(temp, Enumerable.Repeat((byte)0x47, 4096).ToArray(), ct);
                report(4096, TimeSpan.FromSeconds(1), 0.25);
                progressSeen.TrySetResult(true);
                await Task.Yield();
                return 4096;
            };

            try
            {
                using var recording = new BackgroundRecordingInstance(
                    "rec-1",
                    "http://gateway.example/live/channel.ts",
                    finalPath,
                    3600,
                    fake);
                recording.Progress += (_, e) => { lock (progressEvents) progressEvents.Add(e); };
                recording.Completed += (_, e) =>
                {
                    Interlocked.Increment(ref completionCount);
                    completedSeen.TrySetResult(e);
                };
                recording.Failed += (_, _) => Interlocked.Increment(ref failureCount);

                recording.Start();
                await progressSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var completed = await completedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));

                Assert.IsTrue(completed.Success);
                Assert.IsNull(completed.ErrorMessage);
                Assert.AreEqual(finalPath, completed.FilePath);
                Assert.AreEqual(4096, completed.SizeBytes);
                Assert.AreEqual(ScheduledRecordingStatus.Completed, recording.Status);
                Assert.IsTrue(File.Exists(finalPath));
                Assert.IsFalse(File.Exists(tempPath), "No partial file may be created when recording to the final path");
                Assert.AreEqual(0, failureCount);
                Assert.AreEqual(1, completionCount);
                Assert.AreEqual(1, progressEvents.Count);
                Assert.AreEqual(0.25, progressEvents[0].Progress);
            }
            finally
            {
                DeleteRoot(root);
            }
        }

        [TestMethod]
        public async Task UserStop_KeepsCapturedMediaAndPublishesRetainedFile()
        {
            var root = CreateRoot();
            var finalPath = Path.Combine(root, "cancelled.ts");
            var tempPath = finalPath + ".part.ts";
            var backendStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completedSeen = new TaskCompletionSource<RecordingCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            var failureCount = 0;
            var backendSawCancellation = false;
            var fake = new FakeBackend();
            fake.Handler = async (_, temp, _, report, ct) =>
            {
                await File.WriteAllBytesAsync(temp, Enumerable.Repeat((byte)0x47, 188).ToArray(), ct);
                report(188, TimeSpan.FromSeconds(0.1), 0);
                backendStarted.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    return 0;
                }
                catch (OperationCanceledException)
                {
                    backendSawCancellation = true;
                    throw;
                }
            };

            try
            {
                using var recording = new BackgroundRecordingInstance("rec-2", "http://example/live.ts", finalPath, 0, fake);
                recording.Completed += (_, e) => completedSeen.TrySetResult(e);
                recording.Failed += (_, _) => Interlocked.Increment(ref failureCount);

                recording.Start();
                await backendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                recording.Stop();
                var completed = await completedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));

                Assert.IsTrue(backendSawCancellation, "Stopping a capture must cancel the backend stream");
                Assert.AreEqual(ScheduledRecordingStatus.Stopped, recording.Status);
                Assert.IsTrue(completed.Success, "A user stop with captured media is a kept recording, not a loss");
                Assert.AreEqual(finalPath, completed.FilePath);
                Assert.AreEqual(188, completed.SizeBytes);
                Assert.AreEqual(0, failureCount, "A user stop is cancellation, not a failure");
                Assert.IsTrue(File.Exists(finalPath), "Already-captured media must survive a user stop");
                Assert.IsFalse(File.Exists(tempPath));
            }
            finally
            {
                DeleteRoot(root);
            }
        }

        [TestMethod]
        public async Task UserStopBeforeAnyData_PublishesCancelledAndLeavesNoFile()
        {
            var root = CreateRoot();
            var finalPath = Path.Combine(root, "cancelled-empty.ts");
            var backendStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var completedSeen = new TaskCompletionSource<RecordingCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeBackend();
            fake.Handler = async (_, _, _, _, ct) =>
            {
                backendStarted.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return 0;
            };

            try
            {
                using var recording = new BackgroundRecordingInstance("rec-2b", "http://example/live.ts", finalPath, 0, fake);
                recording.Completed += (_, e) => completedSeen.TrySetResult(e);

                recording.Start();
                await backendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                recording.Stop();
                var completed = await completedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));

                Assert.AreEqual(ScheduledRecordingStatus.Cancelled, recording.Status);
                Assert.IsFalse(completed.Success);
                Assert.IsNull(completed.FilePath);
                Assert.AreEqual("Cancelled", completed.ErrorMessage);
                Assert.IsFalse(File.Exists(finalPath), "A stop before any data must not leave a file behind");
            }
            finally
            {
                DeleteRoot(root);
            }
        }

        [TestMethod]
        public async Task BackendFailure_KeepsCapturedMediaButPublishesFailure()
        {
            var root = CreateRoot();
            var finalPath = Path.Combine(root, "failed.ts");
            var tempPath = finalPath + ".part.ts";
            var completedSeen = new TaskCompletionSource<RecordingCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            var failedSeen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeBackend();
            fake.Handler = async (_, temp, _, report, _) =>
            {
                await File.WriteAllBytesAsync(temp, new byte[512]);
                report(512, TimeSpan.FromSeconds(1), 0);
                throw new IOException("upstream closed");
            };

            try
            {
                using var recording = new BackgroundRecordingInstance("rec-3", "rtmp://example/live", finalPath, 60, fake);
                recording.Failed += (_, message) => failedSeen.TrySetResult(message);
                recording.Completed += (_, e) => completedSeen.TrySetResult(e);

                recording.Start();
                var failedMessage = await failedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var completed = await completedSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));

                Assert.AreEqual("upstream closed", failedMessage);
                Assert.AreEqual(ScheduledRecordingStatus.Failed, recording.Status);
                Assert.IsFalse(completed.Success);
                Assert.IsNull(completed.FilePath);
                Assert.AreEqual("upstream closed", completed.ErrorMessage);
                Assert.AreEqual(512, completed.SizeBytes);
                Assert.IsFalse(File.Exists(tempPath), "No partial file is ever created");
                Assert.IsTrue(File.Exists(finalPath), "Already-captured media must be kept for a failed capture, like the foreground behaviour");
            }
            finally
            {
                DeleteRoot(root);
            }
        }

        [TestMethod]
        public async Task HeadlessMpv_RecordsLocalTsWithoutPlaybackOutput()
        {
            var root = CreateRoot();
            var fixturePath = Path.Combine(AppContext.BaseDirectory, "TestAssets", "recording-sample.ts");
            var outputPath = Path.Combine(root, "capture.ts.part.ts");
            using var source = new LoopbackMediaServer(File.ReadAllBytes(fixturePath));
            try
            {
                var backend = new MpvBackgroundRecordingBackend(
                    startupTimeout: TimeSpan.FromSeconds(10),
                    pollInterval: TimeSpan.FromMilliseconds(20));
                var progress = new List<long>();

                var bytes = await backend.RecordAsync(
                    source.Url,
                    outputPath,
                    durationSeconds: 0,
                    (size, _, _) => progress.Add(size),
                    CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));

                Assert.IsTrue(bytes > 0L);
                Assert.IsTrue(File.Exists(outputPath));
                Assert.IsTrue(new FileInfo(outputPath).Length > 0L);
                Assert.IsTrue(progress.Count > 0);
            }
            finally
            {
                DeleteRoot(root);
            }
        }

        [TestMethod]
        public async Task BackgroundInstance_UsesMpvAndPublishesCompletedFile()
        {
            var root = CreateRoot();
            var fixturePath = Path.Combine(AppContext.BaseDirectory, "TestAssets", "recording-sample.ts");
            var finalPath = Path.Combine(root, "scheduled-background.ts");
            var tempPath = finalPath + ".part.ts";
            using var source = new LoopbackMediaServer(File.ReadAllBytes(fixturePath));
            var completedSeen = new TaskCompletionSource<RecordingCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);

            try
            {
                using var recording = new BackgroundRecordingInstance("rec-back-live", source.Url, finalPath, 0);
                recording.Completed += (_, e) => completedSeen.TrySetResult(e);

                recording.Start();
                var completed = await completedSeen.Task.WaitAsync(TimeSpan.FromSeconds(15));

                Assert.IsTrue(completed.Success);
                Assert.AreEqual(ScheduledRecordingStatus.Completed, recording.Status);
                Assert.IsTrue(completed.SizeBytes > 0L);
                Assert.AreEqual(finalPath, completed.FilePath);
                Assert.IsTrue(File.Exists(finalPath));
                Assert.IsFalse(File.Exists(tempPath));
            }
            finally
            {
                DeleteRoot(root);
            }
        }

    }
}
