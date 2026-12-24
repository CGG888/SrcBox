using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public class ScheduledRecordingManager : IDisposable
    {
        private static readonly Lazy<ScheduledRecordingManager> _lazy = new Lazy<ScheduledRecordingManager>(() => new ScheduledRecordingManager());
        public static ScheduledRecordingManager Instance => _lazy.Value;

        private readonly ConcurrentDictionary<string, ScheduledRecordingInfo> _recordings = new();
        private readonly ConcurrentDictionary<string, BackgroundRecordingInstance> _activeInstances = new();
        private readonly object _gate = new();
        private int _maxBackgroundRecordings = 3;
        private bool _disposed;

        public event EventHandler<ScheduledRecordingInfo>? RecordingStarted;
        public event EventHandler<ScheduledRecordingInfo>? RecordingStopped;
        public event EventHandler<ScheduledRecordingInfo>? RecordingUpdated;
        public event EventHandler<(string Id, bool Success, string? Error)>? RecordingCompleted;
        public event EventHandler<string>? StopFrontRecordingRequested;

        public int ActiveFrontRecordingCount
        {
            get
            {
                lock (_gate)
                    return _recordings.Values.Count(r => r.Type == RecordingType.Front && r.Status == ScheduledRecordingStatus.Recording);
            }
        }

        public int ActiveBackRecordingCount
        {
            get
            {
                lock (_gate)
                    return _activeInstances.Count;
            }
        }

        public int MaxBackgroundRecordings
        {
            get
            {
                lock (_gate)
                    return _maxBackgroundRecordings;
            }
        }

        private ScheduledRecordingManager()
        {
            RefreshMaxBackgroundRecordings();
        }

        public void RefreshMaxBackgroundRecordings()
        {
            try
            {
                var config = LibmpvIptvClient.AppSettings.Current?.Recording;
                lock (_gate)
                    _maxBackgroundRecordings = Math.Max(1, config?.MaxBackgroundRecordings ?? 3);
            }
            catch
            {
                lock (_gate)
                    _maxBackgroundRecordings = 3;
            }
        }

        public List<ScheduledRecordingInfo> GetAll()
        {
            return _recordings.Values.OrderBy(r => r.ScheduledStart).ToList();
        }

        public List<ScheduledRecordingInfo> GetActive()
        {
            return _recordings.Values
                .Where(r => r.Status == ScheduledRecordingStatus.Recording || r.Status == ScheduledRecordingStatus.Waiting)
                .OrderBy(r => r.ScheduledStart)
                .ToList();
        }

        public bool IsFrontRecordingActive()
        {
            lock (_gate)
                return _recordings.Values.Any(r => r.Type == RecordingType.Front
                    && (r.Status == ScheduledRecordingStatus.Recording || r.Status == ScheduledRecordingStatus.Waiting));
        }

        public bool IsRealtimeRecordingActive()
        {
            lock (_gate)
                return _recordings.Values.Any(r => r.Type == RecordingType.Realtime && r.Status == ScheduledRecordingStatus.Recording);
        }

        public bool CanStartFrontRecording()
        {
            lock (_gate)
                return !_recordings.Values.Any(r => (r.Type == RecordingType.Front || r.Type == RecordingType.Realtime)
                    && (r.Status == ScheduledRecordingStatus.Recording || r.Status == ScheduledRecordingStatus.Waiting));
        }

        public bool CanStartBackRecording()
        {
            lock (_gate)
                return _activeInstances.Count < _maxBackgroundRecordings;
        }

        public ScheduledRecordingInfo? Get(string id)
        {
            return _recordings.TryGetValue(id, out var info) ? info : null;
        }

        public void Add(ScheduledRecordingInfo info)
        {
            lock (_gate)
            {
                info.StatusLabel = GetStatusLabelCore(info.Status);
                info.SizeLabel = FormatSizeCore(info.SizeBytes);
                _recordings[info.Id] = info;
            }
            RecordingUpdated?.Invoke(this, info);
        }

        public void Remove(string id)
        {
            lock (_gate)
            {
                if (_activeInstances.ContainsKey(id)) return;
                _recordings.TryRemove(id, out _);
            }
        }

        public void UpdateStatus(string id, ScheduledRecordingStatus status, string? errorMessage = null)
        {
            ScheduledRecordingInfo? info;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info)) return;
                // Terminal outcomes are final. In particular a late failure continuation must not
                // overwrite a user's Stopped state or a completed recording.
                if (IsTerminal(info.Status) && info.Status != status) return;
                info.Status = status;
                info.StatusLabel = GetStatusLabelCore(status);
                if (errorMessage != null) info.ErrorMessage = errorMessage;
            }
            RecordingUpdated?.Invoke(this, info);
        }

        public void UpdateProgress(string id, long sizeBytes, TimeSpan elapsed)
        {
            ScheduledRecordingInfo? info;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info) || info.Status != ScheduledRecordingStatus.Recording) return;
                info.SizeBytes = sizeBytes;
                info.SizeLabel = FormatSizeCore(sizeBytes);
            }
            RecordingUpdated?.Invoke(this, info);
        }

        public void StartFrontRecording(ScheduledRecordingInfo info, Action<string> onRecordingStarted, Action<string> onRecordingStopped)
        {
            lock (_gate)
            {
                if (_recordings.Values.Any(r => !ReferenceEquals(r, info)
                        && (r.Type == RecordingType.Front || r.Type == RecordingType.Realtime)
                        && (r.Status == ScheduledRecordingStatus.Recording || r.Status == ScheduledRecordingStatus.Waiting)))
                    return;
                if (info.Status is ScheduledRecordingStatus.Completed or ScheduledRecordingStatus.Failed
                    or ScheduledRecordingStatus.Cancelled or ScheduledRecordingStatus.Stopped)
                    return;

                info.Type = RecordingType.Front;
                info.Status = ScheduledRecordingStatus.Recording;
                info.ActualStartTime = DateTime.Now;
                info.StatusLabel = GetStatusLabelCore(info.Status);
                info.SizeLabel = FormatSizeCore(0);
                _recordings[info.Id] = info;
            }

            onRecordingStarted?.Invoke(info.Id);
            RecordingStarted?.Invoke(this, info);
            RecordingUpdated?.Invoke(this, info);
        }

        public string? StartBackRecording(ScheduledRecordingInfo info, Func<string, string, int, BackgroundRecordingInstance> createInstance)
        {
            var now = DateTime.Now;
            BackgroundRecordingInstance? instance = null;
            bool started = false;
            lock (_gate)
            {
                if (_disposed || _activeInstances.Count >= _maxBackgroundRecordings)
                    return null;

                info.Type = RecordingType.Back;
                if (!RecordingTiming.CanStart(now, info.ScheduledEnd))
                {
                    FailLocked(info, "Scheduled recording time elapsed before background capture started");
                }
                else
                {
                    var durationSeconds = Math.Max(1, (int)Math.Ceiling(RecordingTiming.Remaining(now, info.ScheduledEnd).TotalSeconds));
                    info.Status = ScheduledRecordingStatus.Recording;
                    info.ActualStartTime = now;
                    info.StatusLabel = GetStatusLabelCore(info.Status);
                    info.SizeLabel = FormatSizeCore(0);
                    _recordings[info.Id] = info;

                    try
                    {
                        var created = createInstance(info.Id, info.ChannelId, durationSeconds);
                        created.Completed += (_, e) => OnBackCompleted(info, created, e);
                        instance = created;
                        _activeInstances[info.Id] = created;
                        started = true;
                    }
                    catch (Exception ex)
                    {
                        instance = null;
                        FailLocked(info, ex.Message);
                    }
                }
            }

            if (instance == null)
            {
                RecordingUpdated?.Invoke(this, info);
                return info.Id;
            }

            // Progress may arrive on a worker thread; the manager owns all terminal publication.
            instance.Progress += (_, e) => UpdateProgress(info.Id, e.SizeBytes, e.Elapsed);
            instance.Start();

            if (started && _activeInstances.ContainsKey(info.Id))
            {
                RecordingStarted?.Invoke(this, info);
                RecordingUpdated?.Invoke(this, info);
            }
            return info.Id;
        }

        private void OnBackCompleted(ScheduledRecordingInfo info, BackgroundRecordingInstance instance, RecordingCompletedEventArgs e)
        {
            if (!_activeInstances.TryRemove(info.Id, out _)) return;

            bool userStopped;
            bool alreadyPublished;
            string? failure = null;
            lock (_gate)
            {
                if (_disposed || !_recordings.TryGetValue(info.Id, out var current) || !ReferenceEquals(current, info))
                    return;

                // The recorder gives the authoritative terminal status. This matters for HTTP timeouts,
                // whose exception text contains "canceled" but which are failures rather than user stops.
                var recorderStatus = instance.Status;
                userStopped = RecordingOutcome.IsUserStopped(info.Status) || recorderStatus == ScheduledRecordingStatus.Cancelled;
                alreadyPublished = RecordingOutcome.IsUserStopped(info.Status);
                var outcomeCurrent = IsTerminal(recorderStatus) ? recorderStatus : info.Status;
                var outcome = RecordingOutcome.Resolve(e.Success, e.ErrorMessage, outcomeCurrent);
                info.Status = outcome;
                info.StatusLabel = GetStatusLabelCore(outcome);
                info.SizeBytes = e.SizeBytes;
                info.SizeLabel = FormatSizeCore(e.SizeBytes);

                if (!userStopped)
                {
                    info.ActualEndTime = DateTime.Now;
                    if (info.ActualStartTime.HasValue)
                        info.ActualDurationMin = RecordingTiming.ActualDurationMinutes(info.ActualStartTime.Value, info.ActualEndTime.Value);
                    if (!e.Success)
                        failure = string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Recording failed" : e.ErrorMessage;
                    if (!string.IsNullOrEmpty(e.ErrorMessage) && outcome == ScheduledRecordingStatus.Failed)
                        info.ErrorMessage = e.ErrorMessage;
                }
            }

            if (alreadyPublished)
            {
                // StopRecording already emitted Stopped; only refresh listeners with the final size.
                RecordingUpdated?.Invoke(this, info);
                return;
            }

            if (userStopped)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Info($"[Recording] user stopped recording id={info.Id} ch={info.ChannelName} status={info.Status}"); } catch { }
            }
            else
            {
                try
                {
                    var sizeLabel = FormatSizeCore(e.SizeBytes);
                    ToastService.ShowRecordingCompletion(
                        info.ChannelId, info.ChannelName, info.ProgramTitle, info.ChannelLogo,
                        "back", e.Success ? e.FilePath : null, e.Success ? sizeLabel : failure);
                }
                catch { }
            }

            RecordingCompleted?.Invoke(this, (info.Id, e.Success, failure ?? e.ErrorMessage));
            RecordingStopped?.Invoke(this, info);
            RecordingUpdated?.Invoke(this, info);
        }

        public void StopRecording(string id)
        {
            BackgroundRecordingInstance? instance = null;
            ScheduledRecordingInfo? info;
            bool isFront = false;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info)) return;
                if (info.Status != ScheduledRecordingStatus.Recording) return;

                info.Status = ScheduledRecordingStatus.Stopped;
                info.StatusLabel = GetStatusLabelCore(info.Status);
                info.ActualEndTime = DateTime.Now;
                if (info.ActualStartTime.HasValue)
                    info.ActualDurationMin = RecordingTiming.ActualDurationMinutes(info.ActualStartTime.Value, info.ActualEndTime.Value);

                if (info.Type == RecordingType.Front)
                {
                    isFront = true;
                }
                else if (info.Type == RecordingType.Back && _activeInstances.TryGetValue(id, out instance))
                {
                    // Keep the instance registered until its completion callback reports the final size.
                    // OnBackCompleted recognizes Stopped as a user outcome and does not publish twice.
                }
            }

            if (isFront)
            {
                StopFrontRecordingRequested?.Invoke(this, id);
                RecordingStopped?.Invoke(this, info!);
                RecordingUpdated?.Invoke(this, info!);
            }
            else if (instance != null)
            {
                instance.Stop();
                RecordingStopped?.Invoke(this, info!);
                RecordingUpdated?.Invoke(this, info!);
            }
        }

        public void CompleteFrontRecording(string id, long sizeBytes)
        {
            if (sizeBytes <= 0) return;
            ScheduledRecordingInfo? info;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info)) return;
                if (info.Type != RecordingType.Front || info.Status != ScheduledRecordingStatus.Recording) return;

                info.Status = ScheduledRecordingStatus.Completed;
                info.StatusLabel = GetStatusLabelCore(info.Status);
                info.ActualEndTime = DateTime.Now;
                if (info.ActualStartTime.HasValue)
                    info.ActualDurationMin = RecordingTiming.ActualDurationMinutes(info.ActualStartTime.Value, info.ActualEndTime.Value);
                info.SizeBytes = sizeBytes;
                info.SizeLabel = FormatSizeCore(sizeBytes);
            }

            try
            {
                ToastService.ShowRecordingCompletion(
                    info.ChannelId, info.ChannelName, info.ProgramTitle, info.ChannelLogo,
                    "front", info.FilePath, FormatSizeCore(sizeBytes));
            }
            catch { }

            RecordingCompleted?.Invoke(this, (id, true, null));
            RecordingStopped?.Invoke(this, info);
            RecordingUpdated?.Invoke(this, info);
        }

        public void CancelScheduled(string id)
        {
            ScheduledRecordingInfo? info;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info) || info.Status != ScheduledRecordingStatus.Waiting) return;
                info.Status = ScheduledRecordingStatus.Cancelled;
                info.StatusLabel = GetStatusLabelCore(info.Status);
            }
            RecordingStopped?.Invoke(this, info);
            RecordingUpdated?.Invoke(this, info);
        }

        public void RemoveCompleted(string id)
        {
            Remove(id);
        }

        private static bool IsTerminal(ScheduledRecordingStatus status)
            => status is ScheduledRecordingStatus.Completed or ScheduledRecordingStatus.Failed
                or ScheduledRecordingStatus.Cancelled or ScheduledRecordingStatus.Stopped;

        private void FailLocked(ScheduledRecordingInfo info, string error)
        {
            info.Status = ScheduledRecordingStatus.Failed;
            info.StatusLabel = GetStatusLabelCore(info.Status);
            info.ErrorMessage = error;
            info.ActualEndTime = DateTime.Now;
            _recordings[info.Id] = info;
        }

        public static string GetStatusLabelCore(ScheduledRecordingStatus status)
        {
            return status switch
            {
                ScheduledRecordingStatus.Waiting => Helpers.ResxLocalizer.Get("Recording_Waiting", "等待中"),
                ScheduledRecordingStatus.Recording => Helpers.ResxLocalizer.Get("Recording_Recording", "录制中"),
                ScheduledRecordingStatus.Completed => Helpers.ResxLocalizer.Get("Recording_Completed", "已完成"),
                ScheduledRecordingStatus.Failed => Helpers.ResxLocalizer.Get("Recording_Failed", "失败"),
                ScheduledRecordingStatus.Cancelled => Helpers.ResxLocalizer.Get("Recording_Cancelled", "已取消"),
                ScheduledRecordingStatus.Stopped => Helpers.ResxLocalizer.Get("Recording_Stopped", "已停止"),
                _ => ""
            };
        }

        public static string FormatSizeCore(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }

        public void Dispose()
        {
            List<BackgroundRecordingInstance> instances;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                instances = _activeInstances.Values.ToList();
                _activeInstances.Clear();
                _recordings.Clear();
            }

            foreach (var instance in instances)
            {
                try { instance.Dispose(); } catch { }
            }
        }
    }
}
