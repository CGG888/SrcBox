using System;
using System.IO;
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
        private readonly IBackgroundRecordingBackend _backend;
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
            : this(id, url, filePath, durationSeconds, new MpvBackgroundRecordingBackend())
        {
        }

        internal BackgroundRecordingInstance(
            string id,
            string url,
            string filePath,
            int durationSeconds,
            IBackgroundRecordingBackend backend)
        {
            _id = id;
            _url = url;
            _filePath = filePath;
            _durationSeconds = durationSeconds;
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _cts = new CancellationTokenSource();
        }

        public void Start()
        {
            if (_disposed || Status != ScheduledRecordingStatus.Waiting)
                return;

            Status = ScheduledRecordingStatus.Recording;
            StartTime = DateTime.Now;
            _recordingTask = RecordAsync();
        }

        private async Task RecordAsync()
        {
            // mpv selects the recorder muxer from the suffix. Keep the recognizable media
            // suffix after ".part" so ffmpeg does not disable recording before output starts.
            var tempPath = _filePath + ".part.ts";
            var totalBytesRead = 0L;
            var completed = false;
            var cancelled = false;
            Exception? failure = null;
            try
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(tempPath));
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                totalBytesRead = await _backend.RecordAsync(
                    _url,
                    tempPath,
                    _durationSeconds,
                    (bytes, elapsed, progressEstimate) =>
                    {
                        totalBytesRead = Math.Max(totalBytesRead, bytes);
                        Progress?.Invoke(this, new RecordingProgressEventArgs(
                            _id,
                            totalBytesRead,
                            elapsed,
                            progressEstimate));
                    },
                    _cts.Token).ConfigureAwait(false);

                _cts.Token.ThrowIfCancellationRequested();
                if (totalBytesRead <= 0)
                    throw new IOException("Background recording produced no media data");

                File.Move(tempPath, _filePath, overwrite: true);
                completed = true;
                var finalElapsed = DateTime.Now - StartTime!.Value;
                Status = ScheduledRecordingStatus.Completed;
                Completed?.Invoke(this, new RecordingCompletedEventArgs(_id, _filePath, totalBytesRead, finalElapsed, true));
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (!completed)
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
            }

            if (completed)
                return;
            if (cancelled)
            {
                PublishCompletion(ScheduledRecordingStatus.Cancelled, totalBytesRead, "Cancelled");
            }
            else if (failure != null)
            {
                Failed?.Invoke(this, failure.Message);
                PublishCompletion(ScheduledRecordingStatus.Failed, totalBytesRead, failure.Message);
            }
        }

        private void PublishCompletion(ScheduledRecordingStatus terminalStatus, long sizeBytes, string error)
        {
            Status = terminalStatus;
            // Partial output is removed in the caller; never advertise it as the final path.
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
