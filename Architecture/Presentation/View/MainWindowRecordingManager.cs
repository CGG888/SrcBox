using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowRecordingManager
    {
        private readonly MainWindow _window;
        private readonly MainShellViewModel _shell;
        private readonly EpgService? _epgService;
        
        // Recording State
        private bool _recordingNow = false;
        private string _recordFilePath = "";
        private DateTime? _recordStartUtc = null;
        private DateTime? _recordFirstWriteUtc = null;
        private DateTime? _recordProgramLocalTime = null;
        private string _recordProgramTitle = "";
        private bool _recordViaHttp = false; // Not used in provided snippet but kept for compatibility
        private CancellationTokenSource? _recordCts;
        private Task? _recordTask;
        private CancellationTokenSource? _captureCts;
        private int _recordingAttempt;
        private bool _stopInProgress;
        private bool _closed;
        
        // Scheduled Recording Tracking
        private string? _activeRecordingId = null;

        // Recording Size Update Timer
        private DispatcherTimer? _recordingSizeTimer;

        // Front Recording Duration Timer (for custom duration)
        private DispatcherTimer? _frontRecordingTimer;
        private DateTime? _frontRecordingEndTime;

        // Watcher & Refresh
        private FileSystemWatcher? _recordingsWatcher;
        private DispatcherTimer? _recordingsRefreshTimer;
        private bool _recordingsRefreshPending = false;
        private string? _recordingsRefreshChannelKey = null;
        private Dictionary<string, DateTime> _channelRefreshLast = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, DateTime> _channelScheduleLast = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private DateTime _allScheduleLast = DateTime.MinValue;

        // Data
        private List<RecordingGroup> _recordingsGroupsAll = new List<RecordingGroup>();
        private List<RecordingEntry> _recordingsFlatAll = new List<RecordingEntry>();

        public MainWindowRecordingManager(MainWindow window, MainShellViewModel shell, EpgService? epgService)
        {
            _window = window;
            _shell = shell;
            _epgService = epgService;
        }

        private (int Attempt, CancellationToken Token) BeginCaptureAttempt()
        {
            _recordingAttempt++;
            try { _captureCts?.Cancel(); } catch { }
            try { _captureCts?.Dispose(); } catch { }
            _captureCts = new CancellationTokenSource();
            return (_recordingAttempt, _captureCts.Token);
        }

        private bool IsCaptureCurrent(int attempt, CancellationToken token)
            => _recordingNow && RecordingTiming.IsAttemptCurrent(attempt, _recordingAttempt, token);

        public void Initialize()
        {
            try { StartRecordingsWatcher(); } catch { }
            try { _ = LoadRecordingsLocalGrouped(); } catch { }
            // Stop requests for window-owned captures are handled in MainWindow.EventsAndStartup.partial.cs.

            // Initialize recording size update timer
            _recordingSizeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _recordingSizeTimer.Tick += OnRecordingSizeTimerTick;

            // Initialize front recording duration timer
            _frontRecordingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _frontRecordingTimer.Tick += OnFrontRecordingTimerTick;
            try { Logger.Info($"[Recording] 录制管理器已初始化 scanRoot={RecordingIndexService.ResolveLocalScanRoot()}"); } catch { }
        }

        private void OnFrontRecordingTimerTick(object? sender, EventArgs e)
        {
            try
            {
                var now = DateTime.Now;
                Logger.Debug($"[Recording] 预约录制截止定时器 tick now={now:HH:mm:ss.fff} recordingNow={_recordingNow} endTime={_frontRecordingEndTime?.ToString("HH:mm:ss.fff") ?? "null"} activeId={_activeRecordingId ?? ""}");

                if (!_recordingNow || !_frontRecordingEndTime.HasValue)
                {
                    _frontRecordingTimer?.Stop();
                    return;
                }

                // Check if we've reached the scheduled end time
                if (now >= _frontRecordingEndTime.Value)
                {
                    Logger.Info($"[Recording] 前台录制到达结束时间，正在停止 id={_activeRecordingId ?? ""} ch={_shell.CurrentChannel?.Name ?? ""} program={_recordProgramTitle} now={now:HH:mm:ss} endTime={_frontRecordingEndTime.Value:HH:mm:ss} file={_recordFilePath}");
                    _ = StopRecording();
                    _frontRecordingTimer?.Stop();
                    _frontRecordingEndTime = null;
                }
                else
                {
                    var remaining = (_frontRecordingEndTime.Value - now).TotalSeconds;
                    if (remaining <= 10 || remaining % 30 < 1)
                    {
                        Logger.Debug($"[Recording] 前台录制等待到达结束时间 id={_activeRecordingId ?? ""} file={_recordFilePath} remaining={remaining:F0}s endTime={_frontRecordingEndTime.Value:HH:mm:ss}");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[Recording] 预约录制截止定时器异常 id={_activeRecordingId ?? ""} file={_recordFilePath} error={ex.GetType().Name} message={ex.Message}");
            }
        }

        private void OnRecordingSizeTimerTick(object? sender, EventArgs e)
        {
            try
            {
                if (!_recordingNow || string.IsNullOrEmpty(_activeRecordingId))
                {
                    _recordingSizeTimer?.Stop();
                    return;
                }

                var path = _recordFilePath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                var elapsed = _recordFirstWriteUtc.HasValue
                    ? DateTime.UtcNow - _recordFirstWriteUtc.Value
                    : TimeSpan.Zero;
                Services.ScheduledRecordingManager.Instance.UpdateProgress(
                    _activeRecordingId!, new FileInfo(path).Length, elapsed);
            }
            catch (Exception ex)
            {
                try { Logger.Debug($"[Recording] 录制大小定时更新失败 id={_activeRecordingId ?? ""} file={_recordFilePath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        public void Close()
        {
            _closed = true;
            try { _recordingsWatcher?.Dispose(); } catch { }
            try { _recordingsWatcher = null; } catch { }
            try { _recordingsRefreshTimer?.Stop(); } catch { }
            try { _recordingsRefreshTimer = null; } catch { }
            // These two keep running after the window closes otherwise, and their ticks touch the channel
            // list and recording state of a closed window.
            try { _recordingSizeTimer?.Stop(); _recordingSizeTimer = null; } catch { }
            try { _frontRecordingTimer?.Stop(); _frontRecordingTimer = null; } catch { }
            FinalizeRecordingForClose();
            try { _recordCts?.Cancel(); } catch { }
            try { _captureCts?.Cancel(); } catch { }
            _recordingAttempt++;
            _recordingNow = false;
            try { Logger.Info($"[Recording] 录制管理器已关闭 activeId={_activeRecordingId ?? ""} file={_recordFilePath}"); } catch { }
        }

        private void FinalizeRecordingForClose()
        {
            if (!_recordingNow && !_stopInProgress) return;
            var activeId = _activeRecordingId;
            var path = _recordFilePath;
            var startUtc = _recordStartUtc;
            _recordingNow = false;
            _recordingAttempt++;
            try { _captureCts?.Cancel(); } catch { }
            try { _recordCts?.Cancel(); } catch { }
            try { _shell.PlayerEngine?.SetPropertyString("stream-record", ""); } catch { }
            try { _shell.PlayerEngine?.SetPropertyString("stream-record", "no"); } catch { }
            try { _shell.PlayerEngine?.SetRecordingMode(false); } catch { }

            // mpv writes from its own thread. Give it a short window to flush before disposing the player.
            try { Thread.Sleep(150); } catch { }
            long sizeBytes = 0;
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    sizeBytes = new FileInfo(path).Length;
            }
            catch { }
            if (sizeBytes > 0)
            {
                try { WriteRecordingMeta(path, startUtc, DateTime.UtcNow, true); } catch { }
                try { TryUploadRecording(path, _shell.CurrentChannel?.Logo); } catch { }
            }
            try { Logger.Info($"[Recording] 窗口关闭时结束录制 activeId={activeId ?? ""} file={path} size={sizeBytes} ch={_shell.CurrentChannel?.Name ?? ""}"); } catch { }
            if (!string.IsNullOrEmpty(activeId))
            {
                try
                {
                    var info = ScheduledRecordingManager.Instance.Get(activeId);
                    if (info != null && info.Status == ScheduledRecordingStatus.Recording)
                    {
                        if (sizeBytes > 0)
                            ScheduledRecordingManager.Instance.CompleteForegroundRecording(activeId, sizeBytes);
                        else
                        {
                            try { Logger.Warn($"[Recording] 窗口关闭时录制未写入任何媒体 activeId={activeId} file={path}"); } catch { }
                            ScheduledRecordingManager.Instance.UpdateStatus(activeId, ScheduledRecordingStatus.Failed, "Recording stopped before any media was written");
                        }
                    }
                }
                catch { }
            }
            _activeRecordingId = null;
            _recordFilePath = "";
            _recordStartUtc = null;
            _recordFirstWriteUtc = null;
            _recordProgramLocalTime = null;
            _recordProgramTitle = "";
            _stopInProgress = false;
        }

        // ========================================================================================================
        // Recording List Management
        // ========================================================================================================

        public void ScheduleRecordingsRefresh(string? channelKey = null, bool force = false)
        {
            try
            {
                var now = DateTime.UtcNow;
                if (!force)
                {
                    if (string.IsNullOrWhiteSpace(channelKey))
                    {
                        if ((now - _allScheduleLast).TotalMilliseconds < 600) return;
                        _allScheduleLast = now;
                    }
                    else
                    {
                        var k = channelKey!;
                        if (_channelScheduleLast.TryGetValue(k, out var last) && (now - last).TotalMilliseconds < 220) return;
                        _channelScheduleLast[k] = now;
                    }
                }
                Logger.Debug($"[Recording] 调度录制列表刷新 key={channelKey ?? "null"} pending={_recordingsRefreshPending} force={force}");
                if (channelKey != null) _recordingsRefreshChannelKey = channelKey;
                _recordingsRefreshPending = true;
                _recordingsRefreshTimer?.Stop();
                var intervalMs = string.IsNullOrWhiteSpace(channelKey) ? 260 : 90;
                if (force) intervalMs = 35;
                if (_recordingsRefreshTimer == null)
                {
                    // The watcher could not be created (see StartRecordingsWatcher): nothing to schedule on.
                    Logger.Warn($"[Recording] 录制列表刷新定时器不可用，跳过刷新调度 key={channelKey ?? "null"}");
                    return;
                }
                _recordingsRefreshTimer.Interval = TimeSpan.FromMilliseconds(intervalMs);
                _recordingsRefreshTimer.Start();
            }
            catch (Exception ex)
            {
                Logger.Error($"[Recording] 调度录制列表刷新异常 key={channelKey ?? "null"} error={ex.GetType().Name} message={ex.Message}");
            }
        }

        private void StartRecordingsWatcher()
        {
            try
            {
                var recRoot = RecordingIndexService.ResolveLocalScanRoot();
                if (!Directory.Exists(recRoot)) Directory.CreateDirectory(recRoot);
                
                _recordingsWatcher = new FileSystemWatcher(recRoot, "*.*");
                _recordingsWatcher.IncludeSubdirectories = true;
                _recordingsWatcher.EnableRaisingEvents = true;
                
                FileSystemEventHandler handler = (_, e) => 
                { 
                    try 
                    { 
                        if (!RecordingIndexService.IsSupportedVideoPath(e.FullPath)) return;
                        Logger.Debug($"[Recording] 录制文件监控事件 change={e.ChangeType} file={e.FullPath}");
                        var ch = ChannelFromFullPath(e.FullPath); 
                        if (!string.IsNullOrWhiteSpace(ch)) ScheduleRecordingsRefresh(ch); 
                        else ScheduleRecordingsRefresh(); 
                    } 
                    catch (Exception ex) { Logger.Error($"[Recording] 录制文件监控处理异常 error={ex.GetType().Name} message={ex.Message}"); ScheduleRecordingsRefresh(); }
                };
                
                _recordingsWatcher.Created += handler;
                _recordingsWatcher.Renamed += (s, e) => handler(s, e);
                _recordingsWatcher.Changed += handler;
                
                _recordingsRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _recordingsRefreshTimer.Tick += (s, e) =>
                {
                    _recordingsRefreshTimer?.Stop();
                    _recordingsRefreshPending = false;
                    try
                    {
                        Logger.Debug($"[Recording] 录制列表刷新定时器触发 key={_recordingsRefreshChannelKey ?? "null"}");
                        var key = _recordingsRefreshChannelKey;
                        _recordingsRefreshChannelKey = null;
                        if (!string.IsNullOrWhiteSpace(key))
                        {
                            _ = LoadRecordingsForChannel(key);
                        }
                        else
                        {
                            _ = LoadRecordingsLocalGrouped();
                        }
                    }
                    catch (Exception ex) { Logger.Error($"[Recording] 录制列表刷新定时器异常 error={ex.GetType().Name} message={ex.Message}"); }
                };
                Logger.Info($"[Recording] 录制文件监控已启动 root={recRoot} includeSubdirectories=true");
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 启动录制文件监控失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        private string ChannelFromFullPath(string fullPath)
        {
            // Both local and remote layouts put the channel in the recording file's parent folder.
            // Using the immediate parent also handles optional {source} segments and custom roots.
            return RecordingIndexService.ChannelKeyFromPath(fullPath);
        }

        public async Task LoadRecordingsLocalGrouped()
        {
            try
            {
                var groups = await _shell.RecordingActions.LoadRecordingsLocalGroupedAsync(_shell.Channels, _epgService);
                var wd = AppSettings.Current.WebDav;
                if (wd != null && wd.Enabled && !string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    _recordingsFlatAll = await _shell.RecordingActions.MergeRemoteRecordingsAsync(groups, _shell.Channels, _epgService);
                }
                else
                {
                    _recordingsFlatAll = groups.SelectMany(g => g.Items ?? new List<RecordingEntry>()).ToList();
                }
                _recordingsGroupsAll = groups;
                ApplyRecordingsFilter();
                try { Logger.Debug($"[Recording] 录制列表已加载 groups={groups.Count} entries={_recordingsFlatAll.Count} remoteEnabled={(wd != null && wd.Enabled && !string.IsNullOrWhiteSpace(wd.BaseUrl))}"); } catch { }
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 加载录制列表失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        private async Task LoadRecordingsForChannel(string key, bool force = false)
        {
            try
            {
                if (!force && _channelRefreshLast.TryGetValue(key ?? "", out var last) && (DateTime.UtcNow - last).TotalSeconds < 1.5) return;
                
                await _shell.RecordingActions.UpdateChannelRecordingsAsync(_recordingsGroupsAll, key, _shell.Channels, _epgService);
                
                _recordingsFlatAll = _recordingsGroupsAll.SelectMany(g => g.Items ?? new List<RecordingEntry>()).ToList();
                ApplyRecordingsFilter();
                _channelRefreshLast[key ?? ""] = DateTime.UtcNow;
                try { Logger.Debug($"[Recording] 频道录制列表已刷新 channel={key} total={_recordingsFlatAll.Count}"); } catch { }
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 刷新频道录制列表失败 channel={key} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        public void ApplyRecordingsFilter()
        {
            try
            {
                var res = _shell.RecordingActions.ApplyFilter(
                    _recordingsGroupsAll, 
                    _window.TxtRecordingsSearch?.Text ?? "", 
                    (k, fb) => ResxLocalizer.Get(k, fb));
                
                _window.ListRecordingsGrouped.ItemsSource = res.Groups;
                try { _window.ListRecordings.ItemsSource = null; } catch { } // Clean up old list if exists
                try { _window.TxtRecordingsCount.Text = res.CountText; } catch { }
            }
            catch { }
        }

        public void TxtRecordingsSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            try { ApplyRecordingsFilter(); } catch { }
        }

        public void BtnRecordingsSearchClear_Click(object sender, RoutedEventArgs e)
        {
            try { Logger.Debug("[Recording] 用户清空录制搜索条件"); } catch { }
            try { _window.TxtRecordingsSearch.Text = ""; } catch { }
        }

        public async void BtnRecordingsRefresh_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                try { Logger.Info("[Recording] 用户手动刷新录制列表"); } catch { }
                await LoadRecordingsLocalGrouped();
            }
            catch { }
        }

        // ========================================================================================================
        // Recording Control (Record Now)
        // ========================================================================================================

        public async void ToggleRecordNow()
        {
            try
            {
                if (_shell.PlayerEngine == null || _shell.CurrentChannel == null)
                {
                    try { Logger.Debug($"[Recording] 录制按钮被忽略 reason={(_shell.PlayerEngine == null ? "player_not_ready" : "channel_empty")}"); } catch { }
                    return;
                }
                try { Logger.Info($"[Recording] 用户点击录制按钮 recordingNow={_recordingNow} ch={_shell.CurrentChannel.Name} activeId={_activeRecordingId ?? ""}"); } catch { }

                if (!_recordingNow)
                {
                    await StartRecording();
                }
                else if (!string.IsNullOrEmpty(_activeRecordingId))
                {
                    // Route through the manager so the user's stop is recorded as Stopped,
                    // not mistaken for a natural end of the scheduled programme.
                    ScheduledRecordingManager.Instance.StopRecording(_activeRecordingId);
                }
                else
                {
                    await StopRecording(userInitiated: true);
                }
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[Recording] 切换录制状态异常 ch={_shell.CurrentChannel?.Name ?? ""} recordingNow={_recordingNow} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        public async void StartScheduledFrontRecording(
            Models.ScheduledRecordingInfo info,
            Models.Channel channel,
            string? previousPlaybackPath = null,
            bool requirePlaybackPathChange = false)
        {
            var attempt = 0;
            var token = CancellationToken.None;
            try
            {
                try { Logger.Debug($"[Recording] 预约前台录制启动 id={info.Id} ch={channel.Name} program={info.ProgramTitle} start={info.ScheduledStart:yyyy-MM-dd HH:mm:ss} end={info.ScheduledEnd:yyyy-MM-dd HH:mm:ss} file={info.FilePath ?? ""}"); } catch { }
                // A cancelled or already settled reservation must never start a late capture.
                if (info.Status != ScheduledRecordingStatus.Waiting)
                {
                    try { Logger.Debug($"[Recording] 预约前台录制启动被忽略：任务不在等待中 id={info.Id} status={info.Status}"); } catch { }
                    return;
                }
                if (_closed)
                {
                    ScheduledRecordingManager.Instance.UpdateStatus(info.Id, Models.ScheduledRecordingStatus.Failed, "Application is closing");
                    return;
                }
                if (_shell.PlayerEngine == null)
                {
                    ScheduledRecordingManager.Instance.UpdateStatus(info.Id, ScheduledRecordingStatus.Failed, "Player is not ready");
                    return;
                }

                var recEnabled = _shell.RecordingActions.ResolveRecordingEnabled(AppSettings.Current?.Recording?.Enabled);
                if (!recEnabled)
                {
                    ScheduledRecordingManager.Instance.UpdateStatus(info.Id, Models.ScheduledRecordingStatus.Failed, "Recording is disabled");
                    return;
                }
                if (_stopInProgress)
                {
                    ScheduledRecordingManager.Instance.UpdateStatus(info.Id, Models.ScheduledRecordingStatus.Failed, "Another recording is still stopping");
                    return;
                }
                if (_recordingNow)
                {
                    ScheduledRecordingManager.Instance.UpdateStatus(info.Id, Models.ScheduledRecordingStatus.Failed, "Another recording is already in progress");
                    return;
                }

                (attempt, token) = BeginCaptureAttempt();
                if (string.IsNullOrWhiteSpace(info.FilePath))
                {
                    var safeChannel = (channel.Name ?? "unknown").Replace(":", "_").Replace("/", "_").Replace("\\", "_");
                    var dir = ResolveRecordingDir(safeChannel);
                    var verify = AppSettings.Current?.Recording?.VerifyDirReady ?? true;
                    var dirReady = verify ? await EnsureRecordingDirReady(dir) : true;
                    if (!RecordingTiming.IsAttemptCurrent(attempt, _recordingAttempt, token)) return;
                    if (!dirReady)
                    {
                        ScheduledRecordingManager.Instance.UpdateStatus(info.Id, ScheduledRecordingStatus.Failed, "Recording directory is not ready");
                        return;
                    }
                    var startStr = info.ScheduledStart.ToString("yyyyMMdd_HHmmss");
                    var safeTitle = (info.ProgramTitle ?? "rec").Replace(":", "_").Replace("/", "_").Replace("\\", "_").Trim();
                    info.FilePath = Path.Combine(dir, $"{startStr}_{safeTitle}.ts").Replace("\\", "/");
                    try { Logger.Debug($"[Recording] 预约前台录制路径已解析 id={info.Id} ch={channel.Name} dir={dir} file={info.FilePath} verifyDir={verify} dirReady={dirReady}"); } catch { }
                }

                // Keep the scheduled end as an absolute deadline. The time spent switching channels or
                // preparing the directory must not extend the recording past the programme boundary.
                var nowSetup = DateTime.Now;
                if (!RecordingTiming.CanStart(nowSetup, info.ScheduledEnd))
                {
                    ScheduledRecordingManager.Instance.UpdateStatus(info.Id, ScheduledRecordingStatus.Failed, "Scheduled recording time elapsed before capture started");
                    return;
                }

                _recordFilePath = info.FilePath;
                _recordStartUtc = DateTime.UtcNow;
                _recordFirstWriteUtc = null;
                _recordProgramLocalTime = info.ScheduledStart;
                _recordProgramTitle = info.ProgramTitle ?? "";
                try { WriteRecordingMeta(_recordFilePath, _recordStartUtc, null, false); } catch { }

                // Register before starting mpv so the capture appears as "recording" immediately
                // and a startup failure updates this same row to Failed.
                if (!ScheduledRecordingManager.Instance.TryStartForegroundRecording(info))
                {
                    _recordingAttempt++;
                    try { _captureCts?.Cancel(); } catch { }
                    ScheduledRecordingManager.Instance.UpdateStatus(info.Id, ScheduledRecordingStatus.Failed, "Another recording is already in progress");
                    return;
                }
                _recordingNow = true;
                _activeRecordingId = info.Id;
                _recordingSizeTimer?.Start();

                // Enable recording mode for larger cache
                _shell.PlayerEngine?.SetRecordingMode(true);

                // Every finite scheduled recording needs the deadline timer, including short programmes.
                _frontRecordingEndTime = info.ScheduledEnd;
                _frontRecordingTimer?.Start();
                Logger.Info($"[Recording] 预约前台录制已提交 id={info.Id} ch={channel.Name} program={info.ProgramTitle} file={info.FilePath} start={info.ScheduledStart:yyyy-MM-dd HH:mm:ss} scheduledEnd={info.ScheduledEnd:HH:mm:ss} remaining={RecordingTiming.Remaining(nowSetup, info.ScheduledEnd).TotalSeconds:F0}s");

                UpdateRecordButtonState(true);

                try
                {
                    var k = ResolveChannelKey() ?? "";
                    ScheduleRecordingsRefresh(k, true);
                }
                catch { }

                // PlayChannel updates CurrentChannel before mpv has opened the new stream. Setting
                // stream-record at that point misses the live demuxer and leaves an empty capture.
                // Wait for the target stream to be audible/video-active before attaching the recorder.
                if (!await WaitForScheduledPlaybackAsync(info, channel, previousPlaybackPath, requirePlaybackPathChange, attempt, token))
                {
                    if (RecordingTiming.IsAttemptCurrent(attempt, _recordingAttempt, token))
                        FailCurrentRecording(attempt, "Target channel playback did not start before recording deadline");
                    return;
                }

                var grew = await TryStartStreamRecord(_recordFilePath, attempt, token);
                if (!grew || !IsCaptureCurrent(attempt, token)) return;

                Logger.Info($"[Recording] 预约前台录制已确认写入 id={info.Id} ch={channel.Name} program={info.ProgramTitle} file={_recordFilePath}");
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[Recording] 预约前台录制启动异常 id={info.Id} ch={channel.Name} program={info.ProgramTitle} file={info.FilePath ?? ""} attempt={attempt} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                if (attempt > 0 && RecordingTiming.IsAttemptCurrent(attempt, _recordingAttempt, token))
                    FailCurrentRecording(attempt, ex.Message);
                else
                    ScheduledRecordingManager.Instance.UpdateStatus(info.Id, Models.ScheduledRecordingStatus.Failed, ex.Message);
            }
        }

        private async Task<bool> WaitForScheduledPlaybackAsync(
            Models.ScheduledRecordingInfo info,
            Models.Channel expected,
            string? previousPlaybackPath,
            bool requirePlaybackPathChange,
            int attempt,
            CancellationToken token)
        {
            var timeoutSeconds = Math.Max(1, AppSettings.Current?.Recording?.GrowthTimeoutSec ?? 20);
            var deadlineUtc = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            var scheduledEndUtc = info.ScheduledEnd.ToUniversalTime();
            if (scheduledEndUtc < deadlineUtc) deadlineUtc = scheduledEndUtc;

            while (DateTime.UtcNow < deadlineUtc)
            {
                if (_closed || !RecordingTiming.IsAttemptCurrent(attempt, _recordingAttempt, token))
                    return false;

                var engine = _shell.PlayerEngine;
                var current = _shell.CurrentChannel;
                if (engine != null
                    && RecordingTiming.IsScheduledChannelCurrent(
                        expected.Id, expected.TvgId, expected.Name,
                        current?.Id, current?.TvgId, current?.Name))
                {
                    try
                    {
                        var path = engine.GetPropertyString("path");
                        var timePos = engine.GetTimePos();
                        if (RecordingTiming.IsPlaybackReadyForScheduledCapture(
                                previousPlaybackPath, path, timePos, requirePlaybackPathChange))
                        {
                            Logger.Info($"[Recording] 预约录制目标频道播放就绪 id={info.Id} ch={expected.Name} timePos={timePos:0.##} path={path}");
                            return true;
                        }
                    }
                    catch { }
                }

                try { await Task.Delay(150, token); }
                catch (OperationCanceledException) { return false; }
            }
            try { Logger.Warn($"[Recording] 等待预约录制目标频道播放就绪超时或取消 id={info.Id} ch={expected.Name} timeout={timeoutSeconds}s scheduledEnd={info.ScheduledEnd:yyyy-MM-dd HH:mm:ss} recordingNow={_recordingNow} currentCh={_shell.CurrentChannel?.Name ?? ""}"); } catch { }
            return false;
        }

        public async void StopOwnedRecording(string recordingId)
        {
            try
            {
                if (!string.IsNullOrEmpty(recordingId)
                    && !string.Equals(recordingId, _activeRecordingId, StringComparison.Ordinal))
                {
                    try { Logger.Debug($"[Recording] 停止自有录制请求被忽略 id={recordingId} activeId={_activeRecordingId ?? ""}"); } catch { }
                    return;
                }
                try { Logger.Debug($"[Recording] 收到停止自有录制请求 id={recordingId}"); } catch { }
                await StopRecording(userInitiated: true);
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[Recording] 停止自有录制异常 id={recordingId} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        private async Task StartRecording()
        {
            if (_closed || _recordingNow || _stopInProgress)
            {
                try { Logger.Debug($"[Recording] 实时录制启动被跳过 closed={_closed} recordingNow={_recordingNow} stopInProgress={_stopInProgress}"); } catch { }
                return;
            }
            var recEnabled = _shell.RecordingActions.ResolveRecordingEnabled(AppSettings.Current?.Recording?.Enabled);
            if (!recEnabled)
            {
                try { Logger.Info("[Recording] 实时录制未启动：录制功能已关闭"); } catch { }
                UpdateRecordButtonState(false);
                try { NotificationService.Instance.Show(ResxLocalizer.Get("Overlay_RecordNow", "实时录播"), ResxLocalizer.Get("Msg_Record_Disabled", "已关闭录播"), 4000); } catch { }
                return;
            }

            var (attempt, token) = BeginCaptureAttempt();
            var key = ResolveChannelKey();
            var safe = SanName(string.IsNullOrWhiteSpace(key) ? "unknown" : key);
            var dir = ResolveRecordingDir(safe);
            var verify = AppSettings.Current?.Recording?.VerifyDirReady ?? true;
            var dirReady = verify ? await EnsureRecordingDirReady(dir) : true;
            if (!RecordingTiming.IsAttemptCurrent(attempt, _recordingAttempt, token))
            {
                try { Logger.Debug($"[Recording] 实时录制启动被取消：尝试已过期 attempt={attempt} ch={_shell.CurrentChannel?.Name ?? ""}"); } catch { }
                return;
            }

            if (!dirReady || _recordingNow)
            {
                try { Logger.Warn($"[Recording] 实时录制未启动：录制目录未就绪或录制已开始 ch={_shell.CurrentChannel?.Name ?? ""} dir={dir} dirReady={dirReady} recordingNow={_recordingNow} verifyDir={verify}"); } catch { }
                return;
            }

            var name = DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".ts";
            _recordFilePath = Path.Combine(dir, name).Replace("\\", "/");
            _recordStartUtc = DateTime.UtcNow;
            _recordFirstWriteUtc = null;
            _activeRecordingId = null;
            _frontRecordingEndTime = null;
            _frontRecordingTimer?.Stop();
            _recordingSizeTimer?.Stop();
            _recordProgramLocalTime = _shell.GetPlaybackLocalTime();
            _recordProgramTitle = _shell.CurrentPlayingProgram?.Title ?? "";
            if (string.IsNullOrWhiteSpace(_recordProgramTitle)) _recordProgramTitle = ResolveProgramTitleNow();

            var startedAt = DateTime.Now;
            var realtimeInfo = new ScheduledRecordingInfo
            {
                Type = RecordingType.Realtime,
                ChannelId = _shell.CurrentChannel?.TvgId ?? _shell.CurrentChannel?.Id ?? key ?? "",
                ChannelName = _shell.CurrentChannel?.Name ?? "",
                ChannelLogo = _shell.CurrentChannel?.Logo ?? "",
                ProgramTitle = string.IsNullOrWhiteSpace(_recordProgramTitle)
                    ? ResxLocalizer.Get("Overlay_RecordNow", "实时录播")
                    : _recordProgramTitle,
                ScheduledStart = startedAt,
                ScheduledEnd = startedAt,
                ScheduledDurationMin = 0,
                FilePath = _recordFilePath
            };
            if (!ScheduledRecordingManager.Instance.TryStartForegroundRecording(realtimeInfo))
            {
                _recordingAttempt++;
                try { _captureCts?.Cancel(); } catch { }
                UpdateRecordButtonState(false);
                try { Logger.Warn($"[Recording] 实时录制未启动：任务未注册成功 ch={_shell.CurrentChannel?.Name ?? ""} file={_recordFilePath}"); } catch { }
                return;
            }
            _activeRecordingId = realtimeInfo.Id;
            _recordingSizeTimer?.Start();
            try { WriteRecordingMeta(_recordFilePath, _recordStartUtc, null, false); } catch { }

            try { Logger.Info($"[Recording] 实时录制已开始 id={realtimeInfo.Id} ch={_shell.CurrentChannel?.Name ?? ""} program={realtimeInfo.ProgramTitle} file={_recordFilePath} start={startedAt:yyyy-MM-dd HH:mm:ss}"); } catch { }

            // Enable recording mode for larger cache
            _shell.PlayerEngine?.SetRecordingMode(true);
            _recordingNow = true;
            UpdateRecordButtonState(true);
            try
            {
                var k = ResolveChannelKey() ?? "";
                ScheduleRecordingsRefresh(k, true);
                _window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { _ = LoadRecordingsForChannel(k, true); } catch { }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch { }

            var grew = await TryStartStreamRecord(_recordFilePath, attempt, token);
            if (!grew || !IsCaptureCurrent(attempt, token)) return;

            try { StartRealtimeUploadIfEnabled(_recordFilePath, safe, Path.GetFileName(_recordFilePath)); } catch { }

            try
            {
                var ch = _shell.CurrentChannel?.Name ?? "SrcBox";
                var prog = _shell.CurrentPlayingProgram?.Title;
                if (string.IsNullOrWhiteSpace(prog)) prog = ResolveProgramTitleNow();
                var logoPath = _shell.CurrentChannel?.Logo;
                var status = ResxLocalizer.Get("Msg_Record_Start", "开始录播");
                
                _window.Dispatcher?.Invoke(() =>
                {
                    if (!IsCaptureCurrent(attempt, token)) return;
                    try { ToastService.ShowSimple(ToastKind.RecordStart, ch, status, logoPath, 3000); }
                    catch { NotificationService.Instance.ShowWithLogo(ch, status, DateTime.Now, logoPath, 5000); }
                });
            }
            catch { }
        }

        private async Task StopRecording(bool userInitiated = false)
        {
            if (!_recordingNow) return;
            _stopInProgress = true;
            var scheduledId = _activeRecordingId;
            var path = _recordFilePath;
            var startUtc = _recordStartUtc;
            try { Logger.Debug($"[Recording] 开始停止录制 userInitiated={userInitiated} activeId={scheduledId ?? ""} file={path} ch={_shell.CurrentChannel?.Name ?? ""}"); } catch { }

            // Invalidate the capture attempt before the first await so monitor continuations and timer
            // ticks cannot resurrect the old session or finalize it a second time.
            _recordingNow = false;
            _recordingAttempt++;
            try { _captureCts?.Cancel(); } catch { }
            _frontRecordingEndTime = null;
            _frontRecordingTimer?.Stop();
            _recordingSizeTimer?.Stop();

            // 停止录播并清理所有副作用
            try { _shell.PlayerEngine?.SetPropertyString("stream-record", ""); } catch { }
            try { _shell.PlayerEngine?.SetPropertyString("stream-record", "no"); } catch { }
            try { _shell.PlayerEngine?.SetPropertyString("ab-loop-a", "no"); } catch { }
            try { _shell.PlayerEngine?.SetPropertyString("ab-loop-b", "no"); } catch { }
            
            // _mpv.Pause(false) -> PlayerEngine.Pause(false)
            // But PlayerEngine only has Pause(), Play(url), Stop(). 
            // If we want to unpause, we check if it is paused.
            // Assuming Pause(false) means "Resume" or "Ensure Playing".
            if (_shell.IsPaused) _shell.PlayerEngine?.SetPropertyString("pause", "no"); 
            
            try { _recordCts?.Cancel(); } catch { }
            try { await Task.Delay(150); } catch { }
            if (_closed)
            {
                _stopInProgress = false;
                try { Logger.Debug($"[Recording] 停止录制中断：窗口已关闭 activeId={scheduledId ?? ""} file={path}"); } catch { }
                return;
            }

            _recordViaHttp = false;

            // Disable recording mode to restore small cache
            _shell.PlayerEngine?.SetRecordingMode(false);

            UpdateRecordButtonState(false);
            
            try { Logger.Info($"[Recording] 停止录制 activeId={scheduledId ?? ""} userInitiated={userInitiated} ch={_shell.CurrentChannel?.Name ?? ""} program={_recordProgramTitle} file={path}"); } catch { }
            
            string? logoPathStop = _shell.CurrentChannel?.Logo;
            try
            {
                var ch = _shell.CurrentChannel?.Name ?? "SrcBox";
                var prog = _shell.CurrentPlayingProgram?.Title;
                if (string.IsNullOrWhiteSpace(prog)) prog = ResolveProgramTitleNow();
                var status = ResxLocalizer.Get("Msg_Record_Stop", "录播已停止");
                
                _window.Dispatcher?.Invoke(() =>
                {
                    try { ToastService.ShowSimple(ToastKind.RecordStop, ch, status, logoPathStop, 3000); }
                    catch { NotificationService.Instance.ShowWithLogo(ch, status, DateTime.Now, logoPathStop, 5000); }
                });
            }
            catch { }

            long sizeBytes = 0;
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    sizeBytes = new FileInfo(path).Length;
            }
            catch { }

            // Only publish files containing media. A stop raced before the first byte is a failed
            // capture, except when the user already chose Stopped/Cancelled.
            if (sizeBytes > 0)
            {
                try { WriteRecordingMeta(path, startUtc, DateTime.UtcNow, true); } catch { }
                TryUploadRecording(path, logoPathStop);
            }
            else
            {
                try { Logger.Warn($"[Recording] 停止录制时未写入媒体 activeId={scheduledId ?? ""} file={path} userInitiated={userInitiated}"); } catch { }
            }

            try 
            { 
                var k = ResolveChannelKey() ?? ""; 
                ScheduleRecordingsRefresh(k, true); 
                
                // Fix: Force immediate reload for current channel without waiting for timer if possible
                // This helps reduce the perceived delay after stopping a recording
                try
                {
                    _window.Dispatcher.BeginInvoke(new Action(() => 
                    {
                        try { _ = LoadRecordingsForChannel(k, true); } catch { }
                    }), System.Windows.Threading.DispatcherPriority.Background);
                }
                catch { }
            } 
            catch { }

            if (!string.IsNullOrEmpty(scheduledId))
            {
                try
                {
                    var info = ScheduledRecordingManager.Instance.Get(scheduledId);
                    if (info != null)
                    {
                        if (userInitiated)
                        {
                            ScheduledRecordingManager.Instance.UpdateStoppedForegroundSize(scheduledId, sizeBytes);
                            if (info.Status == ScheduledRecordingStatus.Recording)
                                ScheduledRecordingManager.Instance.UpdateStatus(scheduledId, ScheduledRecordingStatus.Stopped, "Stopped by user");
                        }
                        else if (info.Status == ScheduledRecordingStatus.Recording && sizeBytes > 0)
                            ScheduledRecordingManager.Instance.CompleteForegroundRecording(scheduledId, sizeBytes);
                        else if (info.Status == ScheduledRecordingStatus.Recording)
                            ScheduledRecordingManager.Instance.UpdateStatus(scheduledId, ScheduledRecordingStatus.Failed, "Recording stopped before any media was written");
                    }
                }
                catch (Exception ex)
                {
                    try { Logger.Error($"[Recording] 停止录制后更新任务状态失败 activeId={scheduledId} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                }
                _activeRecordingId = null;
            }

            // Reset stream if needed (e.g. if recording caused issues)
            // This was ResetAfterRecordingStopAsync() in MainWindow. 
            // We can just reload the stream if current url matches.
            try
            {
                // Simple reload for now if needed, or skip if player handles it well.
                // MainWindow used a complex Reset logic. Let's keep it simple or delegate back if critical.
                // For now, assume player is fine. If not, user can reload.
            }
            catch { }

            _recordFilePath = "";
            _recordStartUtc = null;
            _recordFirstWriteUtc = null;
            _recordProgramLocalTime = null;
            _recordProgramTitle = "";
            _activeRecordingId = null;
            _stopInProgress = false;
            try { Logger.Debug($"[Recording] 停止录制流程结束 activeId={scheduledId ?? ""} size={sizeBytes} file={path}"); } catch { }
        }

        private void FailCurrentRecording(int attempt, string error)
        {
            if (attempt != _recordingAttempt) return;
            _recordingAttempt++;
            _recordingNow = false;
            try { _captureCts?.Cancel(); } catch { }
            _frontRecordingEndTime = null;
            _frontRecordingTimer?.Stop();
            _recordingSizeTimer?.Stop();
            try { _shell.PlayerEngine?.SetPropertyString("stream-record", ""); } catch { }
            try { _shell.PlayerEngine?.SetPropertyString("stream-record", "no"); } catch { }
            try { _shell.PlayerEngine?.SetRecordingMode(false); } catch { }

            var scheduledId = _activeRecordingId;
            _activeRecordingId = null;
            _recordFilePath = "";
            _recordStartUtc = null;
            _recordFirstWriteUtc = null;
            _recordProgramLocalTime = null;
            _recordProgramTitle = "";
            UpdateRecordButtonState(false);

            if (!string.IsNullOrEmpty(scheduledId))
                ScheduledRecordingManager.Instance.UpdateStatus(scheduledId, ScheduledRecordingStatus.Failed, error);
            try { Logger.Error($"[Recording] 录制捕获失败 activeId={scheduledId ?? ""} ch={_shell.CurrentChannel?.Name ?? ""} attempt={attempt} error={error}"); } catch { }
        }

        private void UpdateRecordButtonState(bool isRecording)
        {
            try 
            { 
                _window.BtnRecordNow.IsChecked = isRecording; 
                _window.BtnRecordNow.ToolTip = _shell.RecordingActions.ResolveRecordingToolTip(isRecording, (k, fb) => ResxLocalizer.Get(k, fb)); 
            } 
            catch { }
        }

        private string ResolveProgramTitleNow()
        {
            var focusTime = _shell.GetPlaybackLocalTime();
            return _shell.RecordingActions.ResolveProgramTitle(
                _shell.CurrentChannel,
                _shell.CurrentPlayingProgram,
                focusTime,
                (id, tvgName, name) => _epgService?.GetPrograms(id, tvgName ?? _shell.CurrentChannel?.TvgName, name));
        }

        private string ResolveChannelKey()
        {
            try
            {
                var name = _shell.CurrentChannel?.Name;
                if (!string.IsNullOrWhiteSpace(name)) return name!;
                var id = _shell.CurrentChannel?.TvgId ?? _shell.CurrentChannel?.Id;
                if (!string.IsNullOrWhiteSpace(id)) return id!;
                var url = _shell.CurrentUrl ?? "";
                if (!string.IsNullOrWhiteSpace(url))
                {
                    try
                    {
                        var u = new Uri(url);
                        var last = Path.GetFileName(u.AbsolutePath);
                        if (!string.IsNullOrWhiteSpace(last)) return last;
                        if (!string.IsNullOrWhiteSpace(u.Host)) return u.Host;
                    }
                    catch
                    {
                        var last = Path.GetFileName(url);
                        if (!string.IsNullOrWhiteSpace(last)) return last;
                    }
                }
            }
            catch { }
            return "unknown";
        }

        private string SanName(string s)
        {
            s = s ?? "";
            s = s.Replace(":", "_").Replace("/", "_").Replace("\\", "_");
            return s.Trim();
        }

        private string ResolveRecordingDir(string safeChannel)
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var cfg = AppSettings.Current?.RecordingLocalDir ?? "";
            var source = GetSelectedSourceName();
            var safeSource = SanName(source);
            var path = (cfg ?? "").Replace("{source}", safeSource).Replace("{channel}", safeChannel);
            if (string.IsNullOrWhiteSpace(path)) path = Path.Combine(baseDir, "recordings", safeChannel);
            if (!Path.IsPathRooted(path)) path = Path.Combine(baseDir, path);
            if (!path.EndsWith(safeChannel, StringComparison.OrdinalIgnoreCase) && !(cfg ?? "").Contains("{channel}")) path = Path.Combine(path, safeChannel);
            return path;
        }

        private string GetSelectedSourceName()
        {
            try
            {
                var sel = AppSettings.Current?.SavedSources?.Find(s => s.IsSelected);
                if (sel != null && !string.IsNullOrWhiteSpace(sel.Name)) return sel.Name;
                var p = AppSettings.Current?.LastLocalM3uPath ?? "";
                if (!string.IsNullOrWhiteSpace(p)) return Path.GetFileNameWithoutExtension(p);
            }
            catch { }
            return "default";
        }

        private async Task<bool> EnsureRecordingDirReady(string dir)
        {
            try
            {
                for (int i = 0; i < 5; i++)
                {
                    try { Directory.CreateDirectory(dir); } catch { }
                    var ok = false;
                    try
                    {
                        var tf = Path.Combine(dir, ".dircheck.tmp");
                        try { if (File.Exists(tf)) File.Delete(tf); } catch { }
                        File.WriteAllText(tf, "ok");
                        ok = File.Exists(tf);
                        try { File.Delete(tf); } catch { }
                    }
                    catch { ok = false; }
                    if (ok) return true;
                    await Task.Delay(200 * (i + 1));
                }
            }
            catch { }
            return false;
        }

        private async Task<bool> TryStartStreamRecord(string path, int attempt, CancellationToken token)
        {
            var activePath = path;
            try
            {
                if (string.IsNullOrWhiteSpace(activePath) || !IsCaptureCurrent(attempt, token)) return false;
                activePath = activePath.Replace("\\", "/");
                Logger.Debug($"[Recording] 正在附加录制器 file={activePath} attempt={attempt} ch={_shell.CurrentChannel?.Name ?? ""}");
                try
                {
                    var pd = Path.GetDirectoryName(activePath) ?? "";
                    await EnsureRecordingDirReady(pd);
                }
                catch { }
                if (!IsCaptureCurrent(attempt, token)) return false;

                // 方案A: 尝试 stream-record 属性
                try
                {
                    // 确保缓存已开启
                    _shell.PlayerEngine?.SetPropertyString("cache", "yes");
                    _shell.PlayerEngine?.SetPropertyString("demuxer-max-bytes", AppSettings.Current.DemuxerMaxBytesMiB + "MiB");
                    _shell.PlayerEngine?.SetPropertyString("demuxer-max-back-bytes", AppSettings.Current.DemuxerMaxBackBytesMiB + "MiB");
                    _shell.PlayerEngine?.SetPropertyString("force-seekable", "yes");

                    _shell.PlayerEngine?.SetPropertyString("stream-record", activePath);
                    Logger.Debug($"[Recording] 已设置 stream-record 属性 file={activePath} attempt={attempt}");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Recording] 设置 stream-record 属性失败 file={activePath} attempt={attempt} error={ex.GetType().Name} message={ex.Message}");
                }

                try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return false; }
                if (!IsCaptureCurrent(attempt, token)) return false;

                // 验证文件是否创建，若未创建则尝试方案B: dump-cache
                if (!File.Exists(activePath))
                {
                    Logger.Warn($"[Recording] stream-record 未创建文件，重试设置录制路径 file={activePath} attempt={attempt}");
                    try
                    {
                        _shell.PlayerEngine?.SetPropertyString("ab-loop-a", "no");
                        _shell.PlayerEngine?.SetPropertyString("ab-loop-b", "no");
                        _shell.PlayerEngine?.SetPropertyString("stream-record", activePath);
                        Logger.Debug($"[Recording] 重试设置 stream-record 属性 file={activePath} attempt={attempt}");
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn($"[Recording] 重试设置 stream-record 失败 file={activePath} attempt={attempt} error={ex.GetType().Name} message={ex.Message}");
                    }
                }

                var grew = await MonitorRecordingGrowth(activePath, attempt, token);
                if (!grew)
                {
                    // Auto-retry logic
                    var retries = Math.Max(0, AppSettings.Current?.Recording?.RetryCount ?? 1);
                    for (int retry = 1; retry <= retries && IsCaptureCurrent(attempt, token); retry++)
                    {
                        Logger.Warn($"[Recording] 录制文件未增长，开始自动重试 file={activePath} retry={retry}/{retries} attempt={attempt}");
                        try { _shell.PlayerEngine?.SetPropertyString("stream-record", ""); } catch { }
                        try { _shell.PlayerEngine?.SetPropertyString("stream-record", "no"); } catch { }
                        try { await Task.Delay(200, token); } catch (OperationCanceledException) { return false; }
                        try
                        {
                            if (File.Exists(activePath))
                            {
                                var fi = new FileInfo(activePath);
                                if (fi.Length == 0) File.Delete(activePath);
                            }
                        }
                        catch { }
                        var dir2 = Path.GetDirectoryName(activePath) ?? "";
                        var ok = await EnsureRecordingDirReady(dir2);
                        if (!IsCaptureCurrent(attempt, token)) return false;
                        if (ok)
                        {
                            var name2 = DateTime.Now.ToString("yyyyMMdd_HHmmss") + $"_r{retry}.ts";
                            activePath = Path.Combine(dir2, name2).Replace("\\", "/");
                            _recordFilePath = activePath;
                            if (!string.IsNullOrEmpty(_activeRecordingId))
                            {
                                var info = ScheduledRecordingManager.Instance.Get(_activeRecordingId);
                                if (info != null) info.FilePath = activePath;
                            }
                            _recordFirstWriteUtc = null;
                            try { WriteRecordingMeta(activePath, _recordStartUtc, null, false); } catch { }
                            try { _shell.PlayerEngine?.SetPropertyString("stream-record", activePath); } catch { }
                            var grew2 = await MonitorRecordingGrowth(activePath, attempt, token);
                            if (grew2)
                            {
                                try { Logger.Info($"[Recording] 录制自动重试成功 file={activePath} retry={retry}/{retries}"); } catch { }
                                return true;
                            }
                        }
                        else
                        {
                            try { Logger.Warn($"[Recording] 录制自动重试终止：目录未就绪 file={activePath} retry={retry}/{retries} dir={dir2}"); } catch { }
                            break;
                        }
                    }
                }

                if (!IsCaptureCurrent(attempt, token)) return false;
                if (!grew)
                    FailCurrentRecording(attempt, "Recording produced no media data");
                return grew;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                Logger.Error($"[Recording] 启动录制捕获异常 file={activePath} attempt={attempt} error={ex.GetType().Name} message={ex.Message}");
                if (RecordingTiming.IsAttemptCurrent(attempt, _recordingAttempt, token))
                    FailCurrentRecording(attempt, ex.Message);
                return false;
            }
        }

        private async Task<bool> MonitorRecordingGrowth(string path, int attempt, CancellationToken token)
        {
            try
            {
                var secs = Math.Max(1, AppSettings.Current?.Recording?.GrowthTimeoutSec ?? 20);
                var loops = Math.Max(1, (int)Math.Ceiling(secs * 1000.0 / 500.0));
                try { Logger.Debug($"[Recording] 开始监控录制文件增长 file={path} timeout={secs}s attempt={attempt}"); } catch { }
                for (int i = 0; i < loops; i++)
                {
                    if (!IsCaptureCurrent(attempt, token)) return false;
                    await Task.Delay(500, token);
                    if (!IsCaptureCurrent(attempt, token)) return false;
                    try
                    {
                        if (File.Exists(path))
                        {
                            var info = new FileInfo(path);
                            if (info.Length > 0)
                            {
                                if (!_recordFirstWriteUtc.HasValue) _recordFirstWriteUtc = DateTime.UtcNow;
                                try { Logger.Debug($"[Recording] 录制文件已开始增长 file={path} size={info.Length} elapsed={((i + 1) * 0.5):F1}s attempt={attempt}"); } catch { }
                                return true;
                            }
                        }
                    }
                    catch { }
                }
                try { Logger.Warn($"[Recording] 录制文件在超时时间内未增长 file={path} timeout={secs}s attempt={attempt}"); } catch { }
                return false;
            }
            catch (OperationCanceledException) { return false; }
            catch { return false; }
        }

        private void StartRealtimeUploadIfEnabled(string localPath, string safeChannel, string fileName)
        {
            try
            {
                var recCfg = AppSettings.Current?.Recording ?? new RecordingConfig();
                if (!string.Equals(recCfg.SaveMode ?? "", "dual_realtime", StringComparison.OrdinalIgnoreCase)) return;
                var wd = AppSettings.Current.WebDav;
                if (wd == null || !wd.Enabled || string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    try { Logger.Warn($"[Recording] 实时上传未启动：WebDAV 未配置或未启用 saveMode={recCfg.SaveMode} file={localPath}"); } catch { }
                    return;
                }
                
                _recordCts = new CancellationTokenSource();
                var ct = _recordCts.Token;
                var interval = Math.Max(2, recCfg.RealtimeUploadIntervalSec);
                var tempSuffix = string.IsNullOrWhiteSpace(recCfg.RemoteTempSuffix) ? ".part" : recCfg.RemoteTempSuffix;
                var remoteDir = (wd.RecordingsPath ?? "/srcbox/recordings/").TrimEnd('/') + "/" + safeChannel + "/";
                var cli = new WebDavClient(wd);
                try { Logger.Info($"[WebDAV] 实时上传已启动 file={localPath} remoteDir={remoteDir} baseUrl={wd.BaseUrl} interval={interval}s tempSuffix={tempSuffix} maxKBps={recCfg.UploadMaxKBps}"); } catch { }
                
                _recordTask = Task.Run(async () =>
                {
                    try
                    {
                        var dirOk = await cli.EnsureCollectionAsync(remoteDir);
                        if (!dirOk)
                            try { Logger.Warn($"[WebDAV] 实时上传创建远程目录失败 remoteDir={remoteDir} file={fileName}"); } catch { }
                        var tempUrl = cli.Combine(remoteDir + fileName + tempSuffix);
                        int rounds = 0;
                        int failedRounds = 0;
                        while (!ct.IsCancellationRequested && _recordingNow)
                        {
                            try
                            {
                                var putOk = await cli.PutFileAsync(tempUrl, localPath, "video/MP2T", Math.Max(0, recCfg.UploadMaxKBps), ct);
                                rounds++;
                                if (!putOk)
                                {
                                    failedRounds++;
                                    try { Logger.Debug($"[WebDAV] 实时上传分片失败 url={tempUrl} local={localPath} round={rounds} failedRounds={failedRounds}"); } catch { }
                                }
                            }
                            catch (Exception pex)
                            {
                                failedRounds++;
                                try { Logger.Warn($"[WebDAV] 实时上传分片异常 url={tempUrl} local={localPath} round={rounds} failedRounds={failedRounds} error={pex.GetType().Name} message={pex.Message}"); } catch { }
                            }
                            for (int i = 0; i < interval * 10 && !ct.IsCancellationRequested && _recordingNow; i++)
                            {
                                await Task.Delay(100, ct);
                            }
                        }
                        try { Logger.Info($"[WebDAV] 实时上传结束 url={tempUrl} local={localPath} rounds={rounds} failedRounds={failedRounds} canceled={ct.IsCancellationRequested} recordingNow={_recordingNow}"); } catch { }
                    }
                    catch (OperationCanceledException)
                    {
                        try { Logger.Debug($"[WebDAV] 实时上传已取消 file={localPath} remoteDir={remoteDir}"); } catch { }
                    }
                    catch (Exception tex)
                    {
                        try { Logger.Error($"[WebDAV] 实时上传后台任务异常 file={localPath} remoteDir={remoteDir} error={tex.GetType().Name} message={tex.Message}"); } catch { }
                    }
                }, ct);
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Recording] 启动实时上传失败 file={localPath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        private bool WriteRecordingMeta(string path, DateTime? startUtc, DateTime? endUtc, bool requireMediaExists)
        {
            var written = false;
            var channelForToast = "SrcBox";
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return false;
                var exists = File.Exists(path);
                if (requireMediaExists && !exists) return false;
                DateTime? end = endUtc;
                if (!end.HasValue && exists)
                {
                    try { end = new FileInfo(path).LastWriteTimeUtc; } catch { }
                }
                var start = _recordFirstWriteUtc ?? startUtc;
                if (!start.HasValue) return false;
                var ch = ResolveChannelKey();
                if (!string.IsNullOrWhiteSpace(ch)) channelForToast = ch!;
                var source = GetSelectedSourceName();
                string title = "";
                try
                {
                    title = _recordProgramTitle;
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        var progs = _epgService?.GetPrograms(_shell.CurrentChannel?.TvgId, _shell.CurrentChannel?.TvgName, _shell.CurrentChannel?.Name);
                        var titleTime = _recordProgramLocalTime ?? _shell.GetPlaybackLocalTime() ?? start.Value.ToLocalTime();
                        var p = progs?.FirstOrDefault(x => x.Start <= titleTime && x.End > titleTime);
                        if (p != null && !string.IsNullOrWhiteSpace(p.Title)) title = p.Title!;
                    }
                }
                catch { }
                var meta = new
                {
                    channel = ch,
                    source = source,
                    start_utc = start.Value.ToString("o"),
                    end_utc = end.HasValue ? end.Value.ToString("o") : null,
                    duration_secs = end.HasValue ? (int)Math.Max(0, (end.Value - start.Value).TotalSeconds) : 0,
                    title = title
                };
                var json = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = false });
                try
                {
                    var sidecar = Path.ChangeExtension(path, ".json");
                    File.WriteAllText(sidecar, json);
                    written = File.Exists(sidecar);
                    if (!written)
                        Logger.Error($"[Recording] 录制元数据 sidecar 未写入 sidecar={sidecar} media={path}");
                    else
                        try { Logger.Debug($"[Recording] 录制元数据 sidecar 已写入 sidecar={sidecar} media={path} ch={ch} title={title} startUtc={start:o} endUtc={end:o}"); } catch { }
                }
                catch (Exception ex)
                {
                    Logger.Error($"[Recording] 写入录制元数据 sidecar 失败 file={path} error={ex.GetType().Name} message={ex.Message}");
                }
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[Recording] 构建录制元数据失败 file={(string.IsNullOrWhiteSpace(path) ? "<empty>" : path)} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            try
            {
                _window.Dispatcher?.Invoke(() => { try { _ = LoadRecordingsLocalGrouped(); } catch { } });
            }
            catch { }
            if (!written)
            {
                try { ToastService.ShowSimple(ToastKind.MetadataFailed, channelForToast, _recordProgramTitle, null, 8000); } catch { }
            }
            return written;
        }

        private void TryUploadRecording(string path, string? logoForToast)
        {
            var channelKey = ResolveChannelKey();
            var channelLabel = string.IsNullOrWhiteSpace(channelKey) ? "unknown" : channelKey!;
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    try { Logger.Warn($"[WebDAV] 录制上传被跳过：文件不存在 file={path ?? ""} channel={channelLabel}"); } catch { }
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, Path.GetFileName(path ?? ""), logoForToast);
                    return;
                }
                var recCfg = AppSettings.Current?.Recording ?? new RecordingConfig();
                var mode = recCfg.SaveMode ?? "local_then_upload";
                if (string.Equals(mode, "local_only", StringComparison.OrdinalIgnoreCase))
                {
                    try { Logger.Debug($"[WebDAV] 当前为仅本地保存模式，不上传 file={path}"); } catch { }
                    return;
                }
                var wd = AppSettings.Current.WebDav;
                if (wd == null || !wd.Enabled || string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    Logger.Warn($"[WebDAV] 录制上传被跳过：保存模式需要 WebDAV 但未配置 saveMode={mode} file={path} channel={channelLabel}");
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, Path.GetFileName(path), logoForToast);
                    return;
                }

                var safe = SanName(channelLabel);
                var remoteDir = (wd.RecordingsPath ?? "/srcbox/recordings/").TrimEnd('/') + "/" + safe + "/";
                var fileName = Path.GetFileName(path);
                try { Logger.Info($"[WebDAV] 录制完成准备上传 file={fileName} local={path} remoteDir={remoteDir} baseUrl={wd.BaseUrl} saveMode={mode}"); } catch { }

                // Use UploadQueueService directly for standard uploads
                if (!string.Equals(mode, "dual_realtime", StringComparison.OrdinalIgnoreCase))
                {
                    UploadQueueService.Instance.Configure(
                        Math.Max(1, recCfg.UploadMaxConcurrency),
                        Math.Max(0, recCfg.UploadRetry),
                        Math.Max(100, recCfg.UploadRetryBackoffMs),
                        Math.Max(0, recCfg.UploadMaxKBps)
                    );
                    var deleteLocal = string.Equals(mode, "remote_only", StringComparison.OrdinalIgnoreCase);
                    if (!UploadQueueService.Instance.Enqueue(path, remoteDir, fileName, wd, deleteLocal, null, logoForToast))
                    {
                        try { Logger.Warn($"[WebDAV] 录制上传入队失败 file={path} remoteDir={remoteDir} saveMode={mode}"); } catch { }
                        TryShowOperationToast(ToastKind.UploadFailed, channelLabel, fileName, logoForToast);
                    }
                    return;
                }

                _ = Task.Run(() =>
                {
                    if (!UploadQueueService.Instance.Enqueue(path, remoteDir, fileName, wd, false, null, logoForToast))
                    {
                        try { Logger.Warn($"[WebDAV] 录制上传入队失败（后台入队） file={path} remoteDir={remoteDir} saveMode={mode}"); } catch { }
                        TryShowOperationToast(ToastKind.UploadFailed, channelLabel, fileName, logoForToast);
                    }
                });
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[WebDAV] 录制上传入队异常 file={path} channel={channelLabel} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                TryShowOperationToast(ToastKind.UploadFailed, channelLabel, Path.GetFileName(path ?? ""), logoForToast);
            }
        }

        private void TryShowOperationToast(ToastKind kind, string? channelKey, string? subtitle, string? logoPath = null, int autoHideMs = 8000)
        {
            try
            {
                var title = string.IsNullOrWhiteSpace(channelKey) ? "SrcBox" : channelKey!;
                ToastService.ShowSimple(kind, title, subtitle ?? "", logoPath, autoHideMs);
            }
            catch { }
        }
        
        // Helper to read sidecar title (used in upload toast)
        private string? ReadSidecarTitle(string path)
        {
            try
            {
                var jsonPath = Path.ChangeExtension(path, ".json");
                if (File.Exists(jsonPath))
                {
                    var json = File.ReadAllText(jsonPath);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("title", out var el)) return el.GetString();
                }
            }
            catch { }
            return null;
        }

        // ========================================================================================================
        // Download, Upload & Context Menu
        // ========================================================================================================

        public async void DownloadRecording(RecordingEntry item)
        {
            var channelLabel = ChannelFromFullPath(item.PathOrUrl ?? "");
            if (string.IsNullOrWhiteSpace(channelLabel)) channelLabel = ResolveChannelKey() ?? "unknown";
            string? logoForToast = null;
            try
            {
                if (!string.Equals(item.Source ?? "", "Remote", StringComparison.OrdinalIgnoreCase))
                {
                    try { Logger.Debug($"[Recording] 下载录制被跳过：条目不是远程录制 title={item.Title} source={item.Source} path={item.PathOrUrl ?? ""}"); } catch { }
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title);
                    return;
                }
                var wd = AppSettings.Current.WebDav;
                if (wd == null || !wd.Enabled || string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    try { Logger.Warn($"[Recording] 下载录制被跳过：WebDAV 未配置或未启用 title={item.Title}"); } catch { }
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title);
                    return;
                }
                var cli = new WebDavClient(wd);
                var tsUrl = BuildRemoteUrlForRecording(wd, item, false);
                var jsonUrl = BuildRemoteUrlForRecording(wd, item, true);
                if (string.IsNullOrWhiteSpace(tsUrl))
                {
                    try { Logger.Warn($"[Recording] 下载录制被跳过：无法解析远程录制地址 title={item.Title} path={item.PathOrUrl ?? ""}"); } catch { }
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title);
                    return;
                }

                string channel = ChannelFromFullPath(item.PathOrUrl ?? "") ?? "";
                if (string.IsNullOrWhiteSpace(channel))
                {
                    try
                    {
                        var uu = new Uri(tsUrl);
                        var parts = uu.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                        for (int i = 0; i < parts.Length - 1; i++)
                        {
                            if (string.Equals(parts[i], "recordings", StringComparison.OrdinalIgnoreCase)) { channel = Uri.UnescapeDataString(parts[i + 1]); break; }
                        }
                    }
                    catch { }
                }
                channelLabel = string.IsNullOrWhiteSpace(channel) ? channelLabel : channel;
                var safe = SanName(string.IsNullOrWhiteSpace(channel) ? "unknown" : channel);
                var dir = ResolveRecordingDir(safe);
                await EnsureRecordingDirReady(dir);
                var fileName = Path.GetFileName(new Uri(tsUrl).AbsolutePath);
                var path = Path.Combine(dir, fileName);
                var tempPath = path + ".part";
                logoForToast = TryResolveChannelLogo(safe) ?? _shell.CurrentChannel?.Logo;

                try { Logger.Info($"[Recording] 开始下载录制文件 title={item.Title} file={fileName} url={tsUrl} local={path}"); } catch { }
                var res = await cli.GetBytesAsync(tsUrl);
                if (!res.ok || res.bytes == null || res.bytes.Length == 0)
                {
                    try { Logger.Error($"[Recording] 下载录制文件失败 title={item.Title} file={fileName} url={tsUrl} bytes={res.bytes?.Length ?? 0}"); } catch { }
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title, logoForToast);
                    return;
                }
                try
                {
                    File.WriteAllBytes(tempPath, res.bytes);
                    File.Move(tempPath, path, true);
                    if (!File.Exists(path))
                    {
                        try { Logger.Error($"[Recording] 下载录制文件保存后不存在 file={path} url={tsUrl} bytes={res.bytes.Length}"); } catch { }
                        TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title, logoForToast);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    try { Logger.Error($"[Recording] 保存下载的录制文件失败 file={path} url={tsUrl} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title, logoForToast);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(jsonUrl))
                {
                    try
                    {
                        try { Logger.Debug($"[Recording] 开始下载录制元数据 file={fileName} url={jsonUrl}"); } catch { }
                        var sideRes = await cli.GetBytesAsync(jsonUrl);
                        if (sideRes.ok && sideRes.bytes != null && sideRes.bytes.Length > 0)
                        {
                            var sidePath = Path.ChangeExtension(path, ".json");
                            File.WriteAllBytes(sidePath, sideRes.bytes);
                            try { Logger.Debug($"[Recording] 录制元数据已下载 sidecar={sidePath} url={jsonUrl} bytes={sideRes.bytes.Length}"); } catch { }
                        }
                        else
                        {
                            try { Logger.Warn($"[Recording] 下载录制元数据失败或为空 url={jsonUrl} ok={sideRes.ok} bytes={sideRes.bytes?.Length ?? 0}"); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        try { Logger.Warn($"[Recording] 下载录制元数据异常 url={jsonUrl} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    }
                }
                try { Logger.Info($"[Recording] 录制文件下载完成 title={item.Title} file={path} size={res.bytes.Length} url={tsUrl}"); } catch { }
                TryShowOperationToast(ToastKind.DownloadSuccess, channelLabel, item.Title, logoForToast, 10000);
                try { ScheduleRecordingsRefresh(safe); } catch { }
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[Recording] 下载录制异常 title={item.Title} path={item.PathOrUrl ?? ""} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title, logoForToast);
            }
        }

        public async void UploadRecording(RecordingEntry item)
        {
            var channelLabel = ChannelFromFullPath(item.PathOrUrl ?? "");
            if (string.IsNullOrWhiteSpace(channelLabel)) channelLabel = ResolveChannelKey() ?? "unknown";
            string? logoForToast = null;
            try
            {
                if (!string.Equals(item.Source ?? "", "Local", StringComparison.OrdinalIgnoreCase))
                {
                    try { Logger.Debug($"[WebDAV] 上传录制被跳过：条目不是本地录制 title={item.Title} source={item.Source} path={item.PathOrUrl ?? ""}"); } catch { }
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title);
                    return;
                }
                var wd = AppSettings.Current.WebDav;
                if (wd == null || !wd.Enabled || string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    try { Logger.Warn($"[WebDAV] 上传录制被跳过：WebDAV 未配置或未启用 title={item.Title}"); } catch { }
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title);
                    return;
                }

                var hrefTs = BuildRemoteUrlForRecording(wd, item, false);
                var cli = new WebDavClient(wd);
                var existsRemote = false;
                try { var head = await cli.HeadAsync(hrefTs); existsRemote = head.ok; } catch { existsRemote = false; }
                if (existsRemote)
                {
                    try { Logger.Warn($"[WebDAV] 上传录制被跳过：远程已存在同名文件 title={item.Title} url={hrefTs}"); } catch { }
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title);
                    return;
                }

                var channel = string.IsNullOrWhiteSpace(channelLabel) ? "unknown" : channelLabel;
                var safe = SanName(channel);
                var remoteDir = (wd.RecordingsPath ?? "/srcbox/recordings/").TrimEnd('/') + "/" + safe + "/";
                var fileName = Path.GetFileName(item.PathOrUrl ?? "");
                if (string.IsNullOrWhiteSpace(fileName) || !File.Exists(item.PathOrUrl ?? ""))
                {
                    try { Logger.Warn($"[WebDAV] 上传录制被跳过：本地文件不存在或文件名为空 title={item.Title} file={item.PathOrUrl ?? ""}"); } catch { }
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title);
                    return;
                }

                logoForToast = TryResolveChannelLogo(safe) ?? _shell.CurrentChannel?.Logo;
                try { Logger.Info($"[WebDAV] 用户请求上传本地录制 title={item.Title} file={fileName} local={item.PathOrUrl} remoteDir={remoteDir} baseUrl={wd.BaseUrl}"); } catch { }
                if (!UploadQueueService.Instance.Enqueue(item.PathOrUrl!, remoteDir, fileName, wd, false, null, logoForToast))
                {
                    try { Logger.Warn($"[WebDAV] 手动上传入队失败 title={item.Title} file={item.PathOrUrl} remoteDir={remoteDir}"); } catch { }
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title, logoForToast);
                    return;
                }
                try
                {
                    ToastService.ShowSimple(ToastKind.UploadQueued, channelLabel, item.Title, logoForToast, 3000);
                }
                catch { }
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[WebDAV] 上传录制异常 title={item.Title} path={item.PathOrUrl ?? ""} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title, logoForToast);
            }
        }

        public void ShowContextMenu(FrameworkElement fe, RecordingEntry item)
        {
            try
            {
                var cm = new ContextMenu();
                MenuItem Add(string key, string fallback, Action click, bool isEnabled = true)
                {
                    var mi = new MenuItem();
                    try { mi.Header = ResxLocalizer.Get(key, fallback); } catch { mi.Header = fallback; }
                    mi.IsEnabled = isEnabled;
                    mi.Click += (_, __) => { try { click(); } catch { } };
                    cm.Items.Add(mi);
                    return mi;
                }
                
                Add("Drawer_Recordings_Play", "播放", () =>
                {
                    try { Logger.Info($"[Recording] 用户从右键菜单播放录制 title={item.Title} source={item.Source} path={item.PathOrUrl ?? ""}"); } catch { }
                    _ = _shell.RecordingPlaybackActions.PlayRecording(item, null);
                }, true);
                
                Add("Drawer_Recordings_Download", "下载", () =>
                {
                    DownloadRecording(item);
                }, string.Equals(item.Source ?? "", "Remote", StringComparison.OrdinalIgnoreCase));
                
                cm.Items.Add(new Separator());
                
                Add("Common_Rename", "重命名", () =>
                {
                    try
                    {
                        var path = item.PathOrUrl ?? "";
                        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
                        var dir = Path.GetDirectoryName(path) ?? "";
                        var ext = Path.GetExtension(path);
                        var baseName = Path.GetFileNameWithoutExtension(path);
                        var dlg = new Microsoft.Win32.SaveFileDialog
                        {
                            InitialDirectory = dir,
                            FileName = baseName + ext,
                            Filter = "Video|*.ts;*.mp4;*.mkv;*.*"
                        };
                        var ok = dlg.ShowDialog() == true;
                        if (!ok)
                        {
                            try { Logger.Debug($"[Recording] 用户取消重命名录制 path={path}"); } catch { }
                            return;
                        }
                        var newPath = dlg.FileName;
                        if (string.Equals(newPath, path, StringComparison.OrdinalIgnoreCase))
                        {
                            try { Logger.Debug($"[Recording] 重命名未改变路径 path={path}"); } catch { }
                            return;
                        }
                        File.Move(path, newPath, true);
                        try
                        {
                            var sideOld = Path.ChangeExtension(path, ".json");
                            if (File.Exists(sideOld))
                            {
                                var sideNew = Path.ChangeExtension(newPath, ".json");
                                File.Move(sideOld, sideNew, true);
                            }
                        }
                        catch (Exception ex)
                        {
                            try { Logger.Warn($"[Recording] 重命名后移动录制元数据 sidecar 失败 old={path} new={newPath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                        }
                        item.PathOrUrl = newPath;
                        item.Title = Path.GetFileNameWithoutExtension(newPath);
                        try { Logger.Info($"[Recording] 已重命名本地录制 old={path} new={newPath}"); } catch { }
                        ScheduleRecordingsRefresh(ChannelFromFullPath(newPath));
                    }
                    catch (Exception ex)
                    {
                        try { Logger.Error($"[Recording] 重命名本地录制失败 path={item.PathOrUrl ?? ""} title={item.Title} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                        var key = ChannelFromFullPath(item.PathOrUrl ?? "");
                        if (string.IsNullOrWhiteSpace(key)) key = ResolveChannelKey() ?? "SrcBox";
                        TryShowOperationToast(ToastKind.Error, key, item.Title, _shell.CurrentChannel?.Logo);
                    }
                }, string.Equals(item.Source ?? "", "Local", StringComparison.OrdinalIgnoreCase));
                
                Add("UI_Delete", "删除…", async () =>
                {
                    try
                    {
                        var dlg = new DeleteRecordingDialog { Owner = _window };
                        var ok = dlg.ShowDialog() == true;
                        if (!ok)
                        {
                            try { Logger.Debug($"[Recording] 用户取消删除录制 title={item.Title} path={item.PathOrUrl ?? ""}"); } catch { }
                            return;
                        }
                        var choice = dlg.Choice;
                        try { Logger.Info($"[Recording] 用户确认删除录制 title={item.Title} choice={choice} source={item.Source} path={item.PathOrUrl ?? ""}"); } catch { }
                        var chKeyForToast = ResolveChannelKey();
                        var itemChannel = ChannelFromFullPath(item.PathOrUrl ?? "");
                        if (!string.IsNullOrWhiteSpace(itemChannel)) chKeyForToast = itemChannel;
                        if (string.IsNullOrWhiteSpace(chKeyForToast)) chKeyForToast = "SrcBox";
                        var allPartsDeleted = true;
                        if (choice == "local" || choice == "both")
                        {
                            var outcome = RecordingFileOperations.DeleteLocal(item.PathOrUrl, out var deleteError);
                            if (outcome != LocalRecordingDeleteOutcome.Deleted)
                            {
                                allPartsDeleted = false;
                                try { Logger.Warn($"[Recording] 删除本地录制失败 outcome={outcome} file={item.PathOrUrl ?? ""} title={item.Title} error={deleteError ?? ""}"); } catch { }
                            }
                            else
                            {
                                try { Logger.Info($"[Recording] 已删除本地录制 file={item.PathOrUrl ?? ""} title={item.Title}"); } catch { }
                            }
                        }
                        if (choice == "remote" || choice == "both")
                        {
                            var remoteDeleted = false;
                            try
                            {
                                var wd = AppSettings.Current.WebDav;
                                if (wd != null && wd.Enabled && !string.IsNullOrWhiteSpace(wd.BaseUrl))
                                {
                                    var hrefTs = BuildRemoteUrlForRecording(wd, item, false);
                                    var hrefJson = BuildRemoteUrlForRecording(wd, item, true);
                                    if (!string.IsNullOrWhiteSpace(hrefTs))
                                    {
                                        var cli = new WebDavClient(wd);
                                        try { Logger.Info($"[Recording] 开始删除远程录制 title={item.Title} url={hrefTs}"); } catch { }
                                        var mediaDeleted = await cli.DeleteAsync(hrefTs);
                                        var metadataDeleted = true;
                                        if (mediaDeleted && !string.IsNullOrWhiteSpace(hrefJson))
                                        {
                                            try { Logger.Info($"[Recording] 开始删除远程录制元数据 title={item.Title} url={hrefJson}"); } catch { }
                                            metadataDeleted = await cli.DeleteAsync(hrefJson);
                                        }
                                        remoteDeleted = mediaDeleted && metadataDeleted;
                                        if (!remoteDeleted)
                                            try { Logger.Error($"[Recording] 删除远程录制失败 title={item.Title} url={hrefTs} mediaDeleted={mediaDeleted} metadataUrl={hrefJson ?? ""} metadataDeleted={metadataDeleted}"); } catch { }
                                        else
                                            try { Logger.Info($"[Recording] 已删除远程录制 title={item.Title} url={hrefTs}"); } catch { }
                                    }
                                }
                                else
                                {
                                    try { Logger.Warn($"[Recording] 删除远程录制被跳过：WebDAV 未配置或未启用 title={item.Title}"); } catch { }
                                }
                            }
                            catch (Exception ex)
                            {
                                try { Logger.Error($"[Recording] 删除远程录制异常 title={item.Title} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                                remoteDeleted = false;
                            }
                            if (!remoteDeleted) allPartsDeleted = false;
                        }
                        try
                        {
                            var kind = !allPartsDeleted ? ToastKind.DeleteFailed
                                     : choice == "local" ? ToastKind.DeleteLocal
                                     : choice == "remote" ? ToastKind.DeleteRemote
                                     : ToastKind.DeleteBoth;
                            var logo = TryResolveChannelLogo(chKeyForToast) ?? _shell.CurrentChannel?.Logo;
                            TryShowOperationToast(kind, chKeyForToast, item.Title, logo, allPartsDeleted ? 3000 : 8000);
                            ScheduleRecordingsRefresh(chKeyForToast);
                        }
                        catch { }
                    }
                    catch { }
                }, true);
                
                cm.Items.Add(new Separator());
                
                Add("Drawer_OpenFolder", "打开文件夹", () =>
                {
                    try
                    {
                        var p = item.PathOrUrl ?? "";
                        var scanRoot = Services.RecordingIndexService.ResolveLocalScanRoot();
                        var ok = Services.RecordingFileOperations.OpenContainingFolder(p, scanRoot, out var openedFolder, out var openError);
                        if (!ok)
                        {
                            try { Logger.Warn($"[Recording] 打开录制文件夹失败 path={p} scanRoot={scanRoot} error={openError ?? ""}"); } catch { }
                            var key = ChannelFromFullPath(p);
                            if (string.IsNullOrWhiteSpace(key)) key = ResolveChannelKey() ?? "SrcBox";
                            TryShowOperationToast(ToastKind.Error, key, item.Title, _shell.CurrentChannel?.Logo);
                        }
                    }
                    catch { }
                }, true);
                
                Add("Drawer_CopyPath", "复制路径", () =>
                {
                    try
                    {
                        var p = item.PathOrUrl ?? "";
                        if (!string.IsNullOrWhiteSpace(p))
                        {
                            System.Windows.Clipboard.SetText(p);
                            try { Logger.Debug($"[Recording] 已复制录制路径 path={p}"); } catch { }
                        }
                    }
                    catch { }
                }, true);
                
                fe.ContextMenu = cm;
                cm.IsOpen = true;
            }
            catch { }
        }

        private string BuildRemoteUrlForRecording(WebDavConfig wd, RecordingEntry item, bool json)
        {
            try
            {
                var recBase = (wd.RecordingsPath ?? "/srcbox/recordings/").TrimEnd('/');
                string channel = "", fileName = "";
                var p = item.PathOrUrl ?? "";
                if (!string.IsNullOrWhiteSpace(p) && p.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    var u = new Uri(p);
                    var parts = u.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < parts.Length - 1; i++)
                    {
                        if (string.Equals(parts[i], "recordings", StringComparison.OrdinalIgnoreCase) && i + 2 <= parts.Length - 1)
                        {
                            channel = Uri.UnescapeDataString(parts[i + 1]);
                            fileName = Uri.UnescapeDataString(parts[i + 2]);
                            break;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(fileName)) fileName = Path.GetFileName(u.AbsolutePath);
                }
                if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(fileName))
                {
                    var lp = item.PathOrUrl ?? "";
                    if (!string.IsNullOrWhiteSpace(lp))
                    {
                        channel = ChannelFromFullPath(lp);
                        fileName = Path.GetFileName(lp);
                    }
                }
                if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(fileName))
                {
                    try { Logger.Debug($"[Recording] 无法解析远程录制地址 title={item.Title} path={p} json={json}"); } catch { }
                    return "";
                }
                if (json) fileName = Path.ChangeExtension(fileName, ".json");
                var cli = new WebDavClient(wd);
                return cli.Combine(recBase + "/" + SanName(channel) + "/" + fileName);
            }
            catch { return ""; }
        }

        private string? TryResolveChannelLogo(string channelKey)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(channelKey)) return null;
                var keySan = SanName(channelKey);
                var ch = _shell.Channels?.FirstOrDefault(c => string.Equals(c.Name, channelKey, StringComparison.OrdinalIgnoreCase));
                if (ch == null) ch = _shell.Channels?.FirstOrDefault(c => string.Equals(SanName(c.Name ?? ""), keySan, StringComparison.OrdinalIgnoreCase));
                return ch?.Logo;
            }
            catch { return null; }
        }
    }
}
