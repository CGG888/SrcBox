using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Captures one URL into a file through a sink-less mpv instance. Implementations
    /// return the final byte count or throw; user cancellation is reported as OperationCanceledException.
    /// </summary>
    internal interface IBackgroundRecordingBackend
    {
        Task<long> RecordAsync(
            string url,
            string outputPath,
            int durationSeconds,
            Action<long, TimeSpan, double> onProgress,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Real background capture. stream-record is attached before loadfile and a dedicated,
    /// windowless and audio-device-free mpv instance keeps the recording independent from
    /// whichever channel the user is watching.
    /// </summary>
    internal sealed class MpvBackgroundRecordingBackend : IBackgroundRecordingBackend
    {
        private static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(100);

        private readonly TimeSpan _startupTimeout;
        private readonly TimeSpan _pollInterval;

        internal MpvBackgroundRecordingBackend(TimeSpan? startupTimeout = null, TimeSpan? pollInterval = null)
        {
            _startupTimeout = startupTimeout ?? DefaultStartupTimeout;
            _pollInterval = pollInterval ?? DefaultPollInterval;
        }

        public Task<long> RecordAsync(
            string url,
            string outputPath,
            int durationSeconds,
            Action<long, TimeSpan, double> onProgress,
            CancellationToken cancellationToken)
        {
            return Task.Run(
                () => RecordCore(url, outputPath, durationSeconds, onProgress, cancellationToken),
                CancellationToken.None);
        }

        private long RecordCore(
            string url,
            string outputPath,
            int durationSeconds,
            Action<long, TimeSpan, double> onProgress,
            CancellationToken cancellationToken)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using var mpv = new MpvInterop("background-record");
            mpv.Create();
            mpv.InitializeHeadlessRecording();

            // stream-record must be in place before loadfile: attaching it after a stream has
            // started misses the initial demuxer packets and can leave an empty capture.
            if (!mpv.SetStreamRecordPath(outputPath))
            {
                try { Logger.Error($"[Recording] 后台录制无法附加 stream-record url={url} file={outputPath} reason=set_stream_record_failed"); } catch { }
                throw new IOException("Background recorder could not attach stream-record");
            }

            var sessionClock = Stopwatch.StartNew();
            var lastReportAt = TimeSpan.MinValue;
            long totalBytes = 0;
            bool receivedData = false;
            string terminalReason = "ended";
            try { Logger.Info($"[Recording] 后台录制捕获开始 url={url} file={outputPath} duration={durationSeconds}s"); } catch { }

            try
            {
                mpv.LoadFile(url);

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var elapsed = sessionClock.Elapsed;
                    var currentSize = ReadLength(outputPath);
                    if (currentSize > 0)
                    {
                        receivedData = true;
                        totalBytes = Math.Max(totalBytes, currentSize);
                        var progress = durationSeconds > 0
                            ? Math.Min(1.0, elapsed.TotalSeconds / durationSeconds)
                            : 0;
                        if (lastReportAt == TimeSpan.MinValue ||
                            (elapsed - lastReportAt).TotalMilliseconds >= 1000)
                        {
                            lastReportAt = elapsed;
                            onProgress(totalBytes, elapsed, progress);
                        }
                    }

                    if (durationSeconds > 0 && elapsed.TotalSeconds >= durationSeconds)
                    {
                        terminalReason = "duration";
                        break;
                    }

                    if (receivedData &&
                        (IsYes(mpv.GetPropertyString("eof-reached")) ||
                         IsYes(mpv.GetPropertyString("idle-active"))))
                    {
                        terminalReason = "ended";
                        break;
                    }

                    if (!receivedData)
                    {
                        if (elapsed >= _startupTimeout)
                            throw new TimeoutException("Background recording timed out waiting for media data");

                        // A rejected/failed load goes idle almost immediately. Keep a small
                        // grace period so a slow initial demux probe is not mistaken for failure.
                        if (elapsed >= TimeSpan.FromSeconds(2) &&
                            IsYes(mpv.GetPropertyString("idle-active")))
                            throw new IOException("Background recording ended before any media data was received");
                    }

                    Thread.Sleep(_pollInterval);
                }

                cancellationToken.ThrowIfCancellationRequested();
                // Detach before dispose so mpv flushes the mux trailer and closes the file.
                mpv.SetStreamRecordPath(null);
                var finalSize = ReadLength(outputPath);
                if (finalSize <= 0)
                    throw new IOException("Background recording produced no media data");
                if (finalSize > totalBytes || lastReportAt == TimeSpan.MinValue)
                {
                    totalBytes = finalSize;
                    var elapsed = sessionClock.Elapsed;
                    var progress = durationSeconds > 0
                        ? Math.Min(1.0, elapsed.TotalSeconds / durationSeconds)
                        : 0;
                    onProgress(totalBytes, elapsed, progress);
                }

                Logger.Info(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[Recording] 后台录制捕获结束 reason={terminalReason} url={url} file={outputPath} bytes={totalBytes} elapsed={sessionClock.Elapsed.TotalSeconds:F1}s"));
                return totalBytes;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Let the finally block detach stream-record before the partial file is removed.
                try { Logger.Debug(string.Create(CultureInfo.InvariantCulture, $"[Recording] 后台录制捕获被取消 url={url} file={outputPath} bytes={totalBytes} elapsed={sessionClock.Elapsed.TotalSeconds:F1}s")); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                Logger.Warn(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[Recording] 后台录制捕获异常 reason={terminalReason} url={url} file={outputPath} bytes={totalBytes} elapsed={sessionClock.Elapsed.TotalSeconds:F1}s error={ex.GetType().Name} message={ex.Message}"));
                throw;
            }
            finally
            {
                try { mpv.SetStreamRecordPath(null); } catch { }
                try { mpv.Stop(); } catch { }
            }
        }

        private static bool IsYes(string? value)
            => string.Equals(value?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);

        private static long ReadLength(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? info.Length : 0;
            }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }
    }
}
