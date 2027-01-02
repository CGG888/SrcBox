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
        }

        private void OnFrontRecordingTimerTick(object? sender, EventArgs e)
        {
            try
            {
                var now = DateTime.Now;
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[ScheduledRecord] timer tick at {now:HH:mm:ss.fff}, recordingNow={_recordingNow}, endTime={_frontRecordingEndTime?.ToString("HH:mm:ss.fff") ?? "null"}");

                if (!_recordingNow || !_frontRecordingEndTime.HasValue)
                {
                    _frontRecordingTimer?.Stop();
                    return;
                }

                // Check if we've reached the scheduled end time
                if (now >= _frontRecordingEndTime.Value)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[ScheduledRecord] custom duration reached! now={now:HH:mm:ss} >= endTime={_frontRecordingEndTime.Value:HH:mm:ss}, stopping recording");
                    _ = StopRecording();
                    _frontRecordingTimer?.Stop();
                    _frontRecordingEndTime = null;
                }
                else
                {
                    var remaining = (_frontRecordingEndTime.Value - now).TotalSeconds;
                    if (remaining <= 10 || remaining % 30 < 1)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[ScheduledRecord] still waiting: {remaining:F0}s remaining until stop");
                    }
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[ScheduledRecord] timer tick error: {ex.Message}");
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
            catch { }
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
                            ScheduledRecordingManager.Instance.UpdateStatus(activeId, ScheduledRecordingStatus.Failed, "Recording stopped before any media was written");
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
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Recordings] ScheduleRefresh key={channelKey ?? "null"} pending={_recordingsRefreshPending}");
                if (channelKey != null) _recordingsRefreshChannelKey = channelKey;
                _recordingsRefreshPending = true;
                _recordingsRefreshTimer?.Stop();
                var intervalMs = string.IsNullOrWhiteSpace(channelKey) ? 260 : 90;
                if (force) intervalMs = 35;
                if (_recordingsRefreshTimer == null)
                {
                    // The watcher could not be created (see StartRecordingsWatcher): nothing to schedule on.
                    LibmpvIptvClient.Diagnostics.Logger.Warn("[Recordings] 刷新定时器不可用，跳过刷新调度");
                    return;
                }
                _recordingsRefreshTimer.Interval = TimeSpan.FromMilliseconds(intervalMs);
                _recordingsRefreshTimer.Start();
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Recordings] ScheduleRefresh Error: {ex}");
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
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Recordings] 文件监控: {e.ChangeType} {Path.GetFileName(e.FullPath)}");
                        var ch = ChannelFromFullPath(e.FullPath); 
                        if (!string.IsNullOrWhiteSpace(ch)) ScheduleRecordingsRefresh(ch); 
                        else ScheduleRecordingsRefresh(); 
                    } 
                    catch (Exception ex) { LibmpvIptvClient.Diagnostics.Logger.Error($"[Recordings] Watcher Error: {ex}"); ScheduleRecordingsRefresh(); } 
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
                        LibmpvIptvClient.Diagnostics.Logger.Debug("[Recordings] Timer Tick - Refreshing");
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
                    catch (Exception ex) { LibmpvIptvClient.Diagnostics.Logger.Error($"[Recordings] Timer Tick Error: {ex}"); }
                };
            }
            catch { }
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
            }
            catch { }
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
            }
            catch { }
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
            try { _window.TxtRecordingsSearch.Text = ""; } catch { }
        }

        public async void BtnRecordingsRefresh_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Debug("[Recording] 刷新录制列表"); } catch { }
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
                if (_shell.PlayerEngine == null || _shell.CurrentChannel == null) return;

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
            catch { }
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
                // A cancelled or already settled reservation must never start a late capture.
                if (info.Status != ScheduledRecordingStatus.Waiting) return;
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
                LibmpvIptvClient.Diagnostics.Logger.Info($"[ScheduledRecord] capture submitted: scheduledEnd={info.ScheduledEnd:HH:mm:ss}, remaining={RecordingTiming.Remaining(nowSetup, info.ScheduledEnd).TotalSeconds:F0}s");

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

                LibmpvIptvClient.Diagnostics.Logger.Info($"[ScheduledRecord] front recording confirmed: {info.ProgramTitle}");
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Error($"[ScheduledRecord] front recording error: {ex.Message}"); } catch { }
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
                            LibmpvIptvClient.Diagnostics.Logger.Info($"[ScheduledRecord] target playback ready: {expected.Name}, time-pos={timePos:0.##}");
                            return true;
                        }
                    }
                    catch { }
                }

                try { await Task.Delay(150, token); }
                catch (OperationCanceledException) { return false; }
            }
            return false;
        }

        public async void StopOwnedRecording(string recordingId)
        {
            try
            {
                if (!string.IsNullOrEmpty(recordingId)
                    && !string.Equals(recordingId, _activeRecordingId, StringComparison.Ordinal))
                    return;
                await StopRecording(userInitiated: true);
            }
            catch { }
        }

        private async Task StartRecording()
        {
            if (_closed || _recordingNow || _stopInProgress) return;
            var recEnabled = _shell.RecordingActions.ResolveRecordingEnabled(AppSettings.Current?.Recording?.Enabled);
            if (!recEnabled)
            {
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
            if (!RecordingTiming.IsAttemptCurrent(attempt, _recordingAttempt, token)) return;

            if (!dirReady || _recordingNow)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Warn("[Record] dir not ready " + dir); } catch { }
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
                try { LibmpvIptvClient.Diagnostics.Logger.Warn("[Record] realtime capture was not registered"); } catch { }
                return;
            }
            _activeRecordingId = realtimeInfo.Id;
            _recordingSizeTimer?.Start();
            try { WriteRecordingMeta(_recordFilePath, _recordStartUtc, null, false); } catch { }

            try { LibmpvIptvClient.Diagnostics.Logger.Info("[Recording] 开始录制 file=" + Path.GetFileName(_recordFilePath)); } catch { }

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
                return;
            }

            _recordViaHttp = false;

            // Disable recording mode to restore small cache
            _shell.PlayerEngine?.SetRecordingMode(false);

            UpdateRecordButtonState(false);
            
            try { LibmpvIptvClient.Diagnostics.Logger.Info("[Recording] 停止录制"); } catch { }
            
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
                    try { LibmpvIptvClient.Diagnostics.Logger.Error($"[StopRecording] failed to update scheduled recording status: {ex.Message}"); } catch { }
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
            try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Record] capture failed: {error}"); } catch { }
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
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Record] 正在启动录制: {activePath}");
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
                    LibmpvIptvClient.Diagnostics.Logger.Debug("[Record] 设置 stream-record 属性");
                }
                catch (Exception ex)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Error($"[Record] Failed to set stream-record: {ex.Message}");
                }

                try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return false; }
                if (!IsCaptureCurrent(attempt, token)) return false;

                // 验证文件是否创建，若未创建则尝试方案B: dump-cache
                if (!File.Exists(activePath))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn("[Record] File not created via stream-record, trying dump-cache...");
                    try
                    {
                        _shell.PlayerEngine?.SetPropertyString("ab-loop-a", "no");
                        _shell.PlayerEngine?.SetPropertyString("ab-loop-b", "no");
                        _shell.PlayerEngine?.SetPropertyString("stream-record", activePath);
                        LibmpvIptvClient.Diagnostics.Logger.Debug("[Record] 设置 stream-record 属性");
                    }
                    catch (Exception ex)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Error($"[Record] Retry failed: {ex.Message}");
                    }
                }

                var grew = await MonitorRecordingGrowth(activePath, attempt, token);
                if (!grew)
                {
                    // Auto-retry logic
                    var retries = Math.Max(0, AppSettings.Current?.Recording?.RetryCount ?? 1);
                    for (int retry = 1; retry <= retries && IsCaptureCurrent(attempt, token); retry++)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Warn("[Record] auto-retry begin");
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
                            if (grew2) return true;
                        }
                        else
                        {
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
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Record] TryStartStreamRecord Exception: {ex}");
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
                                return true;
                            }
                        }
                    }
                    catch { }
                }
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
                if (wd == null || !wd.Enabled || string.IsNullOrWhiteSpace(wd.BaseUrl)) return;
                
                _recordCts = new CancellationTokenSource();
                var ct = _recordCts.Token;
                var interval = Math.Max(2, recCfg.RealtimeUploadIntervalSec);
                var tempSuffix = string.IsNullOrWhiteSpace(recCfg.RemoteTempSuffix) ? ".part" : recCfg.RemoteTempSuffix;
                var remoteDir = (wd.RecordingsPath ?? "/srcbox/recordings/").TrimEnd('/') + "/" + safeChannel + "/";
                var cli = new WebDavClient(wd);
                
                _recordTask = Task.Run(async () =>
                {
                    try
                    {
                        await cli.EnsureCollectionAsync(remoteDir);
                        var tempUrl = cli.Combine(remoteDir + fileName + tempSuffix);
                        while (!ct.IsCancellationRequested && _recordingNow)
                        {
                            try
                            {
                                await cli.PutFileAsync(tempUrl, localPath, "video/MP2T", Math.Max(0, recCfg.UploadMaxKBps), ct);
                            }
                            catch { }
                            for (int i = 0; i < interval * 10 && !ct.IsCancellationRequested && _recordingNow; i++)
                            {
                                await Task.Delay(100, ct);
                            }
                        }
                    }
                    catch { }
                }, ct);
            }
            catch { }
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
                        LibmpvIptvClient.Diagnostics.Logger.Error($"[Recording] Metadata sidecar was not written: {sidecar}");
                }
                catch (Exception ex)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Error($"[Recording] Failed to write metadata sidecar for {Path.GetFileName(path)}: {ex.Message}");
                }
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Recording] Failed to build metadata for {(string.IsNullOrWhiteSpace(path) ? "<empty>" : Path.GetFileName(path))}: {ex.Message}"); } catch { }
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
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, Path.GetFileName(path ?? ""), logoForToast);
                    return;
                }
                var recCfg = AppSettings.Current?.Recording ?? new RecordingConfig();
                var mode = recCfg.SaveMode ?? "local_then_upload";
                if (string.Equals(mode, "local_only", StringComparison.OrdinalIgnoreCase)) return;
                var wd = AppSettings.Current.WebDav;
                if (wd == null || !wd.Enabled || string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Upload] SaveMode={mode} requires WebDAV, but it is not configured");
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, Path.GetFileName(path), logoForToast);
                    return;
                }

                var safe = SanName(channelLabel);
                var remoteDir = (wd.RecordingsPath ?? "/srcbox/recordings/").TrimEnd('/') + "/" + safe + "/";
                var fileName = Path.GetFileName(path);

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
                        TryShowOperationToast(ToastKind.UploadFailed, channelLabel, fileName, logoForToast);
                    return;
                }

                _ = Task.Run(() =>
                {
                    if (!UploadQueueService.Instance.Enqueue(path, remoteDir, fileName, wd, false, null, logoForToast))
                        TryShowOperationToast(ToastKind.UploadFailed, channelLabel, fileName, logoForToast);
                });
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Upload] Failed to queue recording: {ex.Message}"); } catch { }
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
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title);
                    return;
                }
                var wd = AppSettings.Current.WebDav;
                if (wd == null || !wd.Enabled || string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title);
                    return;
                }
                var cli = new WebDavClient(wd);
                var tsUrl = BuildRemoteUrlForRecording(wd, item, false);
                var jsonUrl = BuildRemoteUrlForRecording(wd, item, true);
                if (string.IsNullOrWhiteSpace(tsUrl))
                {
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

                try { LibmpvIptvClient.Diagnostics.Logger.Info("[Recording] 正在下载录制文件"); } catch { }
                var res = await cli.GetBytesAsync(tsUrl);
                if (!res.ok || res.bytes == null || res.bytes.Length == 0)
                {
                    try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Download] Failed to download recording: {fileName}"); } catch { }
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title, logoForToast);
                    return;
                }
                try
                {
                    File.WriteAllBytes(tempPath, res.bytes);
                    File.Move(tempPath, path, true);
                    if (!File.Exists(path))
                    {
                        TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title, logoForToast);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Download] Failed to save recording: {ex.Message}"); } catch { }
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    TryShowOperationToast(ToastKind.DownloadFailed, channelLabel, item.Title, logoForToast);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(jsonUrl))
                {
                    try
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Info("[Recording] 正在下载录制元数据"); } catch { }
                        var sideRes = await cli.GetBytesAsync(jsonUrl);
                        if (sideRes.ok && sideRes.bytes != null && sideRes.bytes.Length > 0)
                        {
                            var sidePath = Path.ChangeExtension(path, ".json");
                            File.WriteAllBytes(sidePath, sideRes.bytes);
                        }
                    }
                    catch (Exception ex)
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Download] Metadata download failed: {ex.Message}"); } catch { }
                    }
                }
                TryShowOperationToast(ToastKind.DownloadSuccess, channelLabel, item.Title, logoForToast, 10000);
                try { ScheduleRecordingsRefresh(safe); } catch { }
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Download] Unexpected failure: {ex.Message}"); } catch { }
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
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title);
                    return;
                }
                var wd = AppSettings.Current.WebDav;
                if (wd == null || !wd.Enabled || string.IsNullOrWhiteSpace(wd.BaseUrl))
                {
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title);
                    return;
                }

                var hrefTs = BuildRemoteUrlForRecording(wd, item, false);
                var cli = new WebDavClient(wd);
                var existsRemote = false;
                try { var head = await cli.HeadAsync(hrefTs); existsRemote = head.ok; } catch { existsRemote = false; }
                if (existsRemote)
                {
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title);
                    return;
                }

                var channel = string.IsNullOrWhiteSpace(channelLabel) ? "unknown" : channelLabel;
                var safe = SanName(channel);
                var remoteDir = (wd.RecordingsPath ?? "/srcbox/recordings/").TrimEnd('/') + "/" + safe + "/";
                var fileName = Path.GetFileName(item.PathOrUrl ?? "");
                if (string.IsNullOrWhiteSpace(fileName) || !File.Exists(item.PathOrUrl ?? ""))
                {
                    TryShowOperationToast(ToastKind.UploadFailed, channelLabel, item.Title);
                    return;
                }

                logoForToast = TryResolveChannelLogo(safe) ?? _shell.CurrentChannel?.Logo;
                if (!UploadQueueService.Instance.Enqueue(item.PathOrUrl!, remoteDir, fileName, wd, false, null, logoForToast))
                {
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
                try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Upload] Unexpected failure: {ex.Message}"); } catch { }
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
                        if (!ok) return;
                        var newPath = dlg.FileName;
                        if (string.Equals(newPath, path, StringComparison.OrdinalIgnoreCase)) return;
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
                            try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] Failed to move metadata sidecar after rename: {ex.Message}"); } catch { }
                        }
                        item.PathOrUrl = newPath;
                        item.Title = Path.GetFileNameWithoutExtension(newPath);
                        ScheduleRecordingsRefresh(ChannelFromFullPath(newPath));
                    }
                    catch (Exception ex)
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Recording] Failed to rename local recording: {ex.Message}"); } catch { }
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
                        if (!ok) return;
                        var choice = dlg.Choice;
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
                                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] Local delete {outcome} for {Path.GetFileName(item.PathOrUrl ?? "")}: {deleteError}"); } catch { }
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
                                        try { LibmpvIptvClient.Diagnostics.Logger.Info("[Recording] 正在删除远程录制"); } catch { }
                                        var mediaDeleted = await cli.DeleteAsync(hrefTs);
                                        var metadataDeleted = true;
                                        if (mediaDeleted && !string.IsNullOrWhiteSpace(hrefJson))
                                        {
                                            try { LibmpvIptvClient.Diagnostics.Logger.Info("[Recording] 正在删除远程元数据"); } catch { }
                                            metadataDeleted = await cli.DeleteAsync(hrefJson);
                                        }
                                        remoteDeleted = mediaDeleted && metadataDeleted;
                                        if (!remoteDeleted)
                                            try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Recording] Remote delete failed for {item.Title}"); } catch { }
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                try { LibmpvIptvClient.Diagnostics.Logger.Error($"[Recording] Remote delete threw for {item.Title}: {ex.Message}"); } catch { }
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
                            try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Recording] Open folder failed for {p}: {openError}"); } catch { }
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
                        if (!string.IsNullOrWhiteSpace(p)) System.Windows.Clipboard.SetText(p);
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
                if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(fileName)) return "";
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
