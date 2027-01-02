using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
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
            {
                try { Logger.Debug($"[Recording] 后台录制实例启动被跳过 id={_id} disposed={_disposed} status={Status}"); } catch { }
                return;
            }

            Status = ScheduledRecordingStatus.Recording;
            StartTime = DateTime.Now;
            try { Logger.Debug($"[Recording] 后台录制实例启动 id={_id} url={_url} file={_filePath} duration={_durationSeconds}s"); } catch { }
            _recordingTask = RecordAsync();
        }

        private async Task RecordAsync()
        {
            var totalBytesRead = 0L;
            var completed = false;
            var cancelled = false;
            Exception? failure = null;
            try
            {
                // Record straight to the final path, exactly like the foreground player capture.
                // The watcher then reports the growing file so the channel recording list shows the
                // capture while it is running, and a user stop keeps whatever was already written.
                var directory = Path.GetDirectoryName(Path.GetFullPath(_filePath));
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                totalBytesRead = await _backend.RecordAsync(
                    _url,
                    _filePath,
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

                completed = true;
                var finalElapsed = DateTime.Now - StartTime!.Value;
                Status = ScheduledRecordingStatus.Completed;
                Completed?.Invoke(this, new RecordingCompletedEventArgs(_id, _filePath, totalBytesRead, finalElapsed, true));
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                cancelled = true;
                try { Logger.Debug($"[Recording] 后台录制实例取消 id={_id} file={_filePath} bytes={totalBytesRead} elapsed={(DateTime.Now - StartTime!.Value).TotalSeconds:F1}s"); } catch { }
            }
            catch (Exception ex)
            {
                failure = ex;
                try { Logger.Warn($"[Recording] 后台录制实例失败 id={_id} file={_filePath} bytes={totalBytesRead} elapsed={(DateTime.Now - StartTime!.Value).TotalSeconds:F1}s error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            finally
            {
                if (!completed)
                {
                    // Progress is throttled, so a user stop between callbacks (or a failure)
                    // may have flushed media the callback never reported. The file itself is
                    // authoritative after the backend has detached and flushed.
                    try
                    {
                        if (File.Exists(_filePath))
                            totalBytesRead = Math.Max(totalBytesRead, new FileInfo(_filePath).Length);
                    }
                    catch { }

                    if (totalBytesRead <= 0)
                    {
                        // No media ever landed on disk: remove the empty artifact so the
                        // recording list never shows a zero-byte placeholder.
                        try { if (File.Exists(_filePath)) { File.Delete(_filePath); try { Logger.Warn($"[Recording] 后台录制未写入任何媒体，已删除空文件 id={_id} file={_filePath}"); } catch { } } } catch { }
                    }
                }
            }

            if (completed)
            {
                try { Logger.Debug($"[Recording] 后台录制实例完成 id={_id} file={_filePath} bytes={totalBytesRead} elapsed={(DateTime.Now - StartTime!.Value).TotalSeconds:F1}s"); } catch { }
                return;
            }
            if (cancelled)
            {
                if (totalBytesRead > 0)
                {
                    // A user stop keeps the already-captured media as a valid recording, matching
                    // the foreground behaviour. The manager already published Stopped for this id.
                    Status = ScheduledRecordingStatus.Stopped;
                    try { Logger.Debug($"[Recording] 后台录制实例已停止并保留已写入媒体 id={_id} file={_filePath} bytes={totalBytesRead}"); } catch { }
                    Completed?.Invoke(this, new RecordingCompletedEventArgs(
                        _id, _filePath, totalBytesRead, DateTime.Now - StartTime!.Value, true));
                }
                else
                {
                    try { Logger.Debug($"[Recording] 后台录制实例已取消且未保留媒体 id={_id} file={_filePath}"); } catch { }
                    PublishCompletion(ScheduledRecordingStatus.Cancelled, totalBytesRead, "Cancelled");
                }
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
            try { Logger.Debug($"[Recording] 后台录制实例发布终态 id={_id} status={terminalStatus} bytes={sizeBytes} error={error}"); } catch { }
            // Zero-byte artifacts are removed in the caller; never advertise them as the final path.
            Completed?.Invoke(this, new RecordingCompletedEventArgs(_id, null, sizeBytes, TimeSpan.Zero, false, error));
        }

        public void Stop()
        {
            if (Status != ScheduledRecordingStatus.Recording)
            {
                try { Logger.Debug($"[Recording] 后台录制实例停止被忽略 id={_id} status={Status}"); } catch { }
                return;
            }

            try { Logger.Debug($"[Recording] 后台录制实例收到停止请求 id={_id} file={_filePath} elapsed={(DateTime.Now - (StartTime ?? DateTime.Now)).TotalSeconds:F1}s"); } catch { }
            _cts.Cancel();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try { Logger.Debug($"[Recording] 后台录制实例释放 id={_id} file={_filePath} status={Status} taskCompleted={_recordingTask?.IsCompleted}"); } catch { }
            Stop();
            var recordingTask = _recordingTask;
            if (recordingTask == null || recordingTask.IsCompleted)
                _cts.Dispose();
            else
                recordingTask.ContinueWith(_ => _cts.Dispose(), TaskScheduler.Default);
        }
    }
}
