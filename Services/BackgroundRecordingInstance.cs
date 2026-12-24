using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public class RecordingProgressEventArgs : EventArgs
    {
        public string RecordingId { get; }
        public long SizeBytes { get; }
        public TimeSpan Elapsed { get; }
        public double Progress { get; }

        public RecordingProgressEventArgs(string recordingId, long sizeBytes, TimeSpan elapsed, double progress)
        {
            RecordingId = recordingId;
            SizeBytes = sizeBytes;
            Elapsed = elapsed;
            Progress = progress;
        }
    }

    public class RecordingCompletedEventArgs : EventArgs
    {
        public string RecordingId { get; }
        public string? FilePath { get; }
        public long SizeBytes { get; }
        public TimeSpan Duration { get; }
        public bool Success { get; }
        public string? ErrorMessage { get; }

        public RecordingCompletedEventArgs(string recordingId, string? filePath, long sizeBytes, TimeSpan duration, bool success, string? errorMessage = null)
        {
            RecordingId = recordingId;
            FilePath = filePath;
            SizeBytes = sizeBytes;
            Duration = duration;
            Success = success;
            ErrorMessage = errorMessage;
        }
    }

    public class BackgroundRecordingInstance : IDisposable
    {
        private readonly string _id;
        private readonly string _url;
        private readonly string _filePath;
        private readonly int _durationSeconds;
        private readonly CancellationTokenSource _cts;
        private Task? _recordingTask;
        private bool _disposed;

        public event EventHandler<RecordingProgressEventArgs>? Progress;
        public event EventHandler<RecordingCompletedEventArgs>? Completed;
        public event EventHandler<string>? Failed;

        public string Id => _id;
        public string FilePath => _filePath;
        public ScheduledRecordingStatus Status { get; private set; } = ScheduledRecordingStatus.Waiting;
        public DateTime? StartTime { get; private set; }

        public BackgroundRecordingInstance(string id, string url, string filePath, int durationSeconds)
        {
            _id = id;
            _url = url;
            _filePath = filePath;
            _durationSeconds = durationSeconds;
            _cts = new CancellationTokenSource();
        }

        public void Start()
        {
            if (Status == ScheduledRecordingStatus.Recording)
                return;
            // Fail closed: background recording has no owner context and must never send a plain
            // HTTP GET to a protected rtp2httpd gateway origin.
            if (GatewayPlaybackPolicy.IsProtectedOriginUrl(_url))
            {
                Status = ScheduledRecordingStatus.Failed;
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[BackRecord] recording blocked for protected gateway channel id={_id}");
                Failed?.Invoke(this, "Protected gateway sources are not supported for background recording");
                Completed?.Invoke(this, new RecordingCompletedEventArgs(_id, null, 0, TimeSpan.Zero, false, "Protected gateway sources are not supported for background recording"));
                return;
            }

            Status = ScheduledRecordingStatus.Recording;
            StartTime = DateTime.Now;

            _recordingTask = Task.Run(async () =>
            {
                var tempPath = _filePath + ".part";
                var totalBytesRead = 0L;
                var completed = false;
                try
                {
                    using var httpClient = new System.Net.Http.HttpClient();
                    httpClient.Timeout = TimeSpan.FromSeconds(30);

                    var buffer = new byte[81920];
                    var lastProgressReport = DateTime.MinValue;

                    var response = await httpClient.GetAsync(_url, HttpCompletionOption.ResponseHeadersRead, _cts.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();

                    using (response)
                    await using (var inputStream = await response.Content.ReadAsStreamAsync(_cts.Token).ConfigureAwait(false))
                    await using (var outputStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        while (!_cts.Token.IsCancellationRequested)
                        {
                            // Check the absolute elapsed duration before waiting for the next network chunk.
                            if (_durationSeconds > 0)
                            {
                                var elapsed = (DateTime.Now - StartTime!.Value).TotalSeconds;
                                if (elapsed >= _durationSeconds)
                                {
                                    LibmpvIptvClient.Diagnostics.Logger.Info($"[BackRecord] duration {_durationSeconds}s reached (elapsed={elapsed:F0}s), stopping");
                                    break;
                                }
                            }

                            var bytesRead = await inputStream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                            if (bytesRead == 0)
                                break;

                            await outputStream.WriteAsync(buffer.AsMemory(0, bytesRead), _cts.Token).ConfigureAwait(false);
                            totalBytesRead += bytesRead;

                            var elapsedTime = DateTime.Now - StartTime!.Value;
                            var progress = _durationSeconds > 0 ? Math.Min(1.0, elapsedTime.TotalSeconds / _durationSeconds) : 0;

                            if ((DateTime.Now - lastProgressReport).TotalMilliseconds >= 1000)
                            {
                                Progress?.Invoke(this, new RecordingProgressEventArgs(_id, totalBytesRead, elapsedTime, progress));
                                lastProgressReport = DateTime.Now;
                            }
                        }
                        await outputStream.FlushAsync(_cts.Token).ConfigureAwait(false);
                    }

                    _cts.Token.ThrowIfCancellationRequested();
                    if (totalBytesRead <= 0)
                        throw new IOException("Background recording produced no media data");

                    File.Move(tempPath, _filePath, overwrite: true);
                    completed = true;
                }
                catch (OperationCanceledException)
                {
                    if (_cts.IsCancellationRequested)
                    {
                        PublishCompletion(ScheduledRecordingStatus.Cancelled, totalBytesRead, "Cancelled");
                    }
                    else
                    {
                        // HttpClient.Timeout also cancels its request; that is a failure, not a user stop.
                        const string timeoutError = "Background HTTP request timed out";
                        Failed?.Invoke(this, timeoutError);
                        PublishCompletion(ScheduledRecordingStatus.Failed, totalBytesRead, timeoutError);
                    }
                }
                catch (Exception ex)
                {
                    Failed?.Invoke(this, ex.Message);
                    PublishCompletion(ScheduledRecordingStatus.Failed, totalBytesRead, ex.Message);
                }
                finally
                {
                    if (!completed)
                    {
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    }
                }

                if (completed)
                {
                    var finalElapsed = DateTime.Now - StartTime!.Value;
                    Status = ScheduledRecordingStatus.Completed;
                    Completed?.Invoke(this, new RecordingCompletedEventArgs(_id, _filePath, totalBytesRead, finalElapsed, true));
                }
            });
        }

        private void PublishCompletion(ScheduledRecordingStatus terminalStatus, long sizeBytes, string error)
        {
            Status = terminalStatus;
            // Partial ".part" output is removed in the caller; never advertise it as the final path.
            Completed?.Invoke(this, new RecordingCompletedEventArgs(_id, null, sizeBytes, TimeSpan.Zero, false, error));
        }

        public void Stop()
        {
            if (Status != ScheduledRecordingStatus.Recording)
                return;

            _cts.Cancel();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            Stop();
            var recordingTask = _recordingTask;
            if (recordingTask == null || recordingTask.IsCompleted)
                _cts.Dispose();
            else
                recordingTask.ContinueWith(_ => _cts.Dispose(), TaskScheduler.Default);
        }
    }
}
