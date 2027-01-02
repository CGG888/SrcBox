using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Diagnostics;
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
        // Front and realtime captures are owned by the main window. The list asks its owner to
        // stop them; background captures are cancelled directly through their instance.
        public event EventHandler<string>? StopOwnedRecordingRequested;

        public int ActiveFrontRecordingCount
        {
            get
            {
                lock (_gate)
                    return _recordings.Values.Count(r =>
                        (r.Type == RecordingType.Front || r.Type == RecordingType.Realtime)
                        && r.Status == ScheduledRecordingStatus.Recording);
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

        internal ScheduledRecordingManager()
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
                try { Logger.Debug($"[Recording] 后台录制上限已刷新 max={MaxBackgroundRecordings}"); } catch { }
            }
            catch (Exception ex)
            {
                lock (_gate)
                    _maxBackgroundRecordings = 3;
                try { Logger.Warn($"[Recording] 读取后台录制上限失败，回退默认值 max=3 error={ex.GetType().Name} message={ex.Message}"); } catch { }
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
            try { Logger.Info($"[Recording] 预约录制已登记 id={info.Id} type={info.Type} ch={info.ChannelName} program={info.ProgramTitle} start={info.ScheduledStart:yyyy-MM-dd HH:mm:ss} end={info.ScheduledEnd:yyyy-MM-dd HH:mm:ss} durationMin={info.ScheduledDurationMin} file={info.FilePath}"); } catch { }
            RecordingUpdated?.Invoke(this, info);
        }

        public void Remove(string id)
        {
            bool removed = false;
            lock (_gate)
            {
                if (_activeInstances.ContainsKey(id))
                {
                    try { Logger.Debug($"[Recording] 录制仍在后台运行，暂不移除 id={id}"); } catch { }
                    return;
                }
                removed = _recordings.TryRemove(id, out _);
            }
            if (removed)
                try { Logger.Info($"[Recording] 已移除录制任务 id={id}"); } catch { }
        }

        public void UpdateStatus(string id, ScheduledRecordingStatus status, string? errorMessage = null)
        {
            ScheduledRecordingInfo? info;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info)) return;
                // Terminal outcomes are final. In particular a late failure continuation must not
                // overwrite a user's Stopped state or a completed recording.
                if (IsTerminal(info.Status) && info.Status != status)
                {
                    try { Logger.Debug($"[Recording] 忽略终态后的状态覆盖 id={id} current={info.Status} requested={status}"); } catch { }
                    return;
                }
                var previous = info.Status;
                info.Status = status;
                info.StatusLabel = GetStatusLabelCore(status);
                if (errorMessage != null) info.ErrorMessage = errorMessage;
                if (previous != status)
                {
                    if (status == ScheduledRecordingStatus.Failed)
                        try { Logger.Error($"[Recording] 录制失败 id={id} ch={info.ChannelName} program={info.ProgramTitle} type={info.Type} file={info.FilePath} error={errorMessage ?? info.ErrorMessage ?? "unknown"}"); } catch { }
                    else
                        try { Logger.Info($"[Recording] 录制状态变更 id={id} ch={info.ChannelName} program={info.ProgramTitle} type={info.Type} from={previous} to={status} file={info.FilePath} error={errorMessage ?? ""}"); } catch { }
                }
                else if (errorMessage != null)
                {
                    try { Logger.Debug($"[Recording] 录制状态未变化，记录错误信息 id={id} status={status} error={errorMessage}"); } catch { }
                }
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
            try { Logger.Debug($"[Recording] 录制进度 id={id} ch={info!.ChannelName} size={sizeBytes} sizeLabel={info.SizeLabel} elapsed={elapsed.TotalSeconds:F1}s"); } catch { }
            RecordingUpdated?.Invoke(this, info);
        }

        /// <summary>
        /// Registers a capture owned by the main window (scheduled front or manual realtime).
        /// Registration happens before capture startup so every attempt is visible in the live list;
        /// failures then settle the same row as Failed instead of disappearing.
        /// </summary>
        public bool TryStartForegroundRecording(ScheduledRecordingInfo info)
        {
            if (info.Type is not (RecordingType.Front or RecordingType.Realtime)
                || info.Status != ScheduledRecordingStatus.Waiting)
            {
                try { Logger.Debug($"[Recording] 前台录制注册被跳过 id={info.Id} type={info.Type} status={info.Status}"); } catch { }
                return false;
            }

            lock (_gate)
            {
                if (_disposed || IsTerminal(info.Status))
                {
                    try { Logger.Warn($"[Recording] 前台录制注册失败：管理器已释放或任务已终态 id={info.Id} status={info.Status}"); } catch { }
                    return false;
                }
                // A future reservation does not prevent a manual realtime capture from starting.
                // It still blocks any other capture from taking over the foreground slot while active.
                if (_recordings.Values.Any(r => !ReferenceEquals(r, info)
                        && (r.Type == RecordingType.Front || r.Type == RecordingType.Realtime)
                        && (r.Status == ScheduledRecordingStatus.Recording
                            || (info.Type == RecordingType.Front && r.Status == ScheduledRecordingStatus.Waiting))))
                {
                    var blocking = _recordings.Values.FirstOrDefault(r => !ReferenceEquals(r, info)
                        && (r.Type == RecordingType.Front || r.Type == RecordingType.Realtime)
                        && (r.Status == ScheduledRecordingStatus.Recording
                            || (info.Type == RecordingType.Front && r.Status == ScheduledRecordingStatus.Waiting)));
                    try { Logger.Warn($"[Recording] 前台录制注册被占用 id={info.Id} type={info.Type} ch={info.ChannelName} blockingId={blocking?.Id} blockingType={blocking?.Type} blockingStatus={blocking?.Status}"); } catch { }
                    return false;
                }

                info.Status = ScheduledRecordingStatus.Recording;
                info.ActualStartTime = DateTime.Now;
                info.ActualEndTime = null;
                info.ActualDurationMin = null;
                info.StatusLabel = GetStatusLabelCore(info.Status);
                info.SizeBytes = 0;
                info.SizeLabel = FormatSizeCore(0);
                _recordings[info.Id] = info;
                try { Logger.Info($"[Recording] 前台录制已注册 id={info.Id} type={info.Type} ch={info.ChannelName} program={info.ProgramTitle} start={info.ScheduledStart:yyyy-MM-dd HH:mm:ss} end={info.ScheduledEnd:yyyy-MM-dd HH:mm:ss} file={info.FilePath}"); } catch { }
            }

            RecordingStarted?.Invoke(this, info);
            RecordingUpdated?.Invoke(this, info);
            return true;
        }

        public string? StartBackRecording(ScheduledRecordingInfo info, Func<string, string, int, BackgroundRecordingInstance> createInstance)
        {
            var now = DateTime.Now;
            BackgroundRecordingInstance? instance = null;
            bool started = false;
            lock (_gate)
            {
                if (_disposed || _activeInstances.Count >= _maxBackgroundRecordings)
                {
                    try { Logger.Warn($"[Recording] 后台录制启动被跳过 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} reason={(_disposed ? "disposed" : "max_background_limit")} active={_activeInstances.Count} max={_maxBackgroundRecordings}"); } catch { }
                    return null;
                }

                info.Type = RecordingType.Back;
                if (!RecordingTiming.CanStart(now, info.ScheduledEnd))
                {
                    FailLocked(info, "Scheduled recording time elapsed before background capture started");
                    try { Logger.Warn($"[Recording] 后台录制启动被跳过 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} reason=time_elapsed scheduledEnd={info.ScheduledEnd:yyyy-MM-dd HH:mm:ss}"); } catch { }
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
                        try { Logger.Error($"[Recording] 后台录制实例创建失败 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} file={info.FilePath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    }
                }
            }

            if (instance == null)
            {
                RecordingUpdated?.Invoke(this, info);
                return null;
            }

            // The sidecar makes the live capture show its programme title in the channel list
            // while it is still recording, and carries the final times afterwards. Write it
            // before Start: a recorder that finishes synchronously would otherwise overwrite
            // the completed sidecar with this initial (no end time) version.
            try
            {
                RecordingFileOperations.WriteMetadataSidecar(
                    info.FilePath,
                    info.ChannelName,
                    info.ProgramTitle,
                    info.ScheduledStart.ToUniversalTime(),
                    null);
            }
            catch { }

            // Progress may arrive on a worker thread; the manager owns all terminal publication.
            instance.Progress += (_, e) => UpdateProgress(info.Id, e.SizeBytes, e.Elapsed);
            instance.Start();

            if (started && _activeInstances.ContainsKey(info.Id))
            {
                try { Logger.Info($"[Recording] 后台录制已开始 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} start={info.ScheduledStart:yyyy-MM-dd HH:mm:ss} end={info.ScheduledEnd:yyyy-MM-dd HH:mm:ss} file={info.FilePath} active={_activeInstances.Count}/{_maxBackgroundRecordings}"); } catch { }
                RecordingStarted?.Invoke(this, info);
                RecordingUpdated?.Invoke(this, info);
            }
            return info.Id;
        }

        private void OnBackCompleted(ScheduledRecordingInfo info, BackgroundRecordingInstance instance, RecordingCompletedEventArgs e)
        {
            if (!_activeInstances.TryRemove(info.Id, out _))
            {
                try { Logger.Debug($"[Recording] 后台录制完成回调被忽略：实例已移除 id={info.Id} success={e.Success} size={e.SizeBytes}"); } catch { }
                return;
            }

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
                // A user stop was already published by StopRecording. Keep that terminal status:
                // the late callback only supplies the final flushed size and end time.
                var outcome = alreadyPublished
                    ? info.Status
                    : RecordingOutcome.Resolve(e.Success, e.ErrorMessage, outcomeCurrent);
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
                else
                {
                    if (!info.ActualEndTime.HasValue) info.ActualEndTime = DateTime.Now;
                }
                // Refresh the sidecar so the recording list shows the actual capture window,
                // including user stops that kept a partial file.
                try
                {
                    RecordingFileOperations.WriteMetadataSidecar(
                        info.FilePath,
                        info.ChannelName,
                        info.ProgramTitle,
                        (info.ActualStartTime ?? info.ScheduledStart).ToUniversalTime(),
                        info.ActualEndTime?.ToUniversalTime());
                }
                catch (Exception ex)
                {
                    try { Logger.Warn($"[Recording] 后台录制元数据 sidecar 刷新失败 id={info.Id} file={info.FilePath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                }
            }

            try
            {
                var elapsed = info.ActualStartTime.HasValue && info.ActualEndTime.HasValue
                    ? (info.ActualEndTime.Value - info.ActualStartTime.Value)
                    : TimeSpan.Zero;
                if (!e.Success && !userStopped)
                    Logger.Error($"[Recording] 后台录制失败 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} file={info.FilePath} size={e.SizeBytes} elapsed={elapsed.TotalSeconds:F1}s error={failure ?? e.ErrorMessage ?? "unknown"}");
                else
                    Logger.Info($"[Recording] 后台录制结束 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} outcome={info.Status} success={e.Success} userStopped={userStopped} file={info.FilePath} size={e.SizeBytes} sizeLabel={FormatSizeCore(e.SizeBytes)} elapsed={elapsed.TotalSeconds:F1}s");
            }
            catch { }

            if (alreadyPublished)
            {
                // StopRecording already emitted Stopped; only refresh listeners with the final size.
                RecordingUpdated?.Invoke(this, info);
                return;
            }

            if (userStopped)
            {
                try { Logger.Info($"[Recording] 用户停止后台录制 id={info.Id} ch={info.ChannelName} program={info.ProgramTitle} status={info.Status} file={info.FilePath} size={e.SizeBytes}"); } catch { }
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
                catch (Exception ex)
                {
                    try { Logger.Debug($"[Recording] 后台录制完成提示显示失败 id={info.Id} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                }
            }

            RecordingCompleted?.Invoke(this, (info.Id, e.Success, failure ?? e.ErrorMessage));
            RecordingStopped?.Invoke(this, info);
            RecordingUpdated?.Invoke(this, info);
        }

        /// <summary>
        /// Publishes the measured size when a foreground capture is stopped externally through
        /// StopRecording. Its status is already Stopped, but the live list still needs final size.
        /// </summary>
        public void UpdateStoppedForegroundSize(string id, long sizeBytes)
        {
            if (sizeBytes <= 0)
            {
                try { Logger.Debug($"[Recording] 前台录制停止后未测得文件大小，跳过更新 id={id} size={sizeBytes}"); } catch { }
                return;
            }
            ScheduledRecordingInfo? info;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info)
                    || info.Status is not (ScheduledRecordingStatus.Recording or ScheduledRecordingStatus.Stopped)
                    || info.Type is not (RecordingType.Front or RecordingType.Realtime))
                {
                    try { Logger.Debug($"[Recording] 前台录制停止后的大小更新被忽略 id={id} size={sizeBytes}"); } catch { }
                    return;
                }
                info.SizeBytes = sizeBytes;
                info.SizeLabel = FormatSizeCore(sizeBytes);
                if (info.Status == ScheduledRecordingStatus.Recording) return;
            }
            try { Logger.Info($"[Recording] 前台录制停止后已更新文件大小 id={id} ch={info!.ChannelName} program={info.ProgramTitle} file={info.FilePath} size={sizeBytes} sizeLabel={info.SizeLabel}"); } catch { }
            RecordingUpdated?.Invoke(this, info);
        }

        public void StopRecording(string id)
        {
            BackgroundRecordingInstance? instance = null;
            ScheduledRecordingInfo? info;
            bool isFront = false;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info))
                {
                    try { Logger.Warn($"[Recording] 停止录制失败：未找到任务 id={id}"); } catch { }
                    return;
                }
                if (info.Status != ScheduledRecordingStatus.Recording)
                {
                    try { Logger.Debug($"[Recording] 停止录制被忽略：任务不在录制中 id={id} status={info.Status}"); } catch { }
                    return;
                }

                info.Status = ScheduledRecordingStatus.Stopped;
                info.StatusLabel = GetStatusLabelCore(info.Status);
                info.ActualEndTime = DateTime.Now;
                if (info.ActualStartTime.HasValue)
                    info.ActualDurationMin = RecordingTiming.ActualDurationMinutes(info.ActualStartTime.Value, info.ActualEndTime.Value);

                if (info.Type is RecordingType.Front or RecordingType.Realtime)
                {
                    isFront = true;
                }
                else if (info.Type == RecordingType.Back && _activeInstances.TryGetValue(id, out instance))
                {
                    // Keep the instance registered until its completion callback reports the final size.
                    // OnBackCompleted recognizes Stopped as a user outcome and does not publish twice.
                }
                try { Logger.Info($"[Recording] 已请求停止录制 id={id} type={info.Type} ch={info.ChannelName} program={info.ProgramTitle} file={info.FilePath}"); } catch { }
            }

            if (isFront)
            {
                StopOwnedRecordingRequested?.Invoke(this, id);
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

        public void CompleteForegroundRecording(string id, long sizeBytes)
        {
            if (sizeBytes <= 0)
            {
                try { Logger.Warn($"[Recording] 前台录制完成但未写入媒体，保持原状态 id={id} size={sizeBytes}"); } catch { }
                return;
            }
            ScheduledRecordingInfo? info;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info)) return;
                if (info.Type is not (RecordingType.Front or RecordingType.Realtime)
                    || info.Status != ScheduledRecordingStatus.Recording)
                {
                    try { Logger.Debug($"[Recording] 前台录制完成回调被忽略 id={id} type={info.Type} status={info.Status} size={sizeBytes}"); } catch { }
                    return;
                }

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
            catch (Exception ex)
            {
                try { Logger.Debug($"[Recording] 前台录制完成提示显示失败 id={id} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            try { Logger.Info($"[Recording] 前台录制完成 id={id} ch={info.ChannelName} program={info.ProgramTitle} file={info.FilePath} size={sizeBytes} sizeLabel={FormatSizeCore(sizeBytes)}"); } catch { }

            RecordingCompleted?.Invoke(this, (id, true, null));
            RecordingStopped?.Invoke(this, info);
            RecordingUpdated?.Invoke(this, info);
        }

        public void CancelScheduled(string id)
        {
            ScheduledRecordingInfo? info;
            lock (_gate)
            {
                if (!_recordings.TryGetValue(id, out info) || info.Status != ScheduledRecordingStatus.Waiting)
                {
                    try { Logger.Warn($"[Recording] 取消预约失败：任务不存在或不在等待中 id={id}"); } catch { }
                    return;
                }
                info.Status = ScheduledRecordingStatus.Cancelled;
                info.StatusLabel = GetStatusLabelCore(info.Status);
                try { Logger.Info($"[Recording] 已取消预约录制 id={id} type={info.Type} ch={info.ChannelName} program={info.ProgramTitle} start={info.ScheduledStart:yyyy-MM-dd HH:mm:ss}"); } catch { }
            }
            RecordingStopped?.Invoke(this, info);
            RecordingUpdated?.Invoke(this, info);
        }

        public void RemoveCompleted(string id)
        {
            Remove(id);
        }

        public bool CanRemove(string id)
        {
            lock (_gate)
            {
                return _recordings.ContainsKey(id) && !_activeInstances.ContainsKey(id);
            }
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
            int total;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                instances = _activeInstances.Values.ToList();
                _activeInstances.Clear();
                total = _recordings.Count;
                _recordings.Clear();
            }

            foreach (var instance in instances)
            {
                try { instance.Dispose(); }
                catch (Exception ex)
                {
                    try { Logger.Warn($"[Recording] 释放后台录制实例失败 id={instance.Id} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                }
            }
            try { Logger.Info($"[Recording] 录制管理器已释放 background={instances.Count} total={total}"); } catch { }
        }
    }
}
