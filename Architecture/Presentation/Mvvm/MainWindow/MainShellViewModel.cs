using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ModernWpf.Controls;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow
{
    public class MainShellViewModel : ViewModelBase
    {
        public MainShellViewModel()
        {
            MenuActions = new MainWindowMenuActionsViewModel(this);
            ChannelPlaybackActions = new MainWindowChannelPlaybackActionsViewModel(this);
            RecordingPlaybackActions = new MainWindowRecordingPlaybackActionsViewModel(this);
            ShortcutActions = new MainWindowShortcutActionsViewModel(this);
            DragDropActions = new MainWindowDragDropActionsViewModel(this);
            MediaInfo = new MainWindowMediaInfoViewModel(this);
            RetryPlaybackCommand = new RelayCommand(RetryCurrentPlayback);

            // The VOD drawer shares the right-hand panel column with the channel drawer: opening it has to
            // widen that column (and the window) even while the channel drawer itself is collapsed.
            VodDock.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(VodDockViewModel.DrawerVisible))
                {
                    OnPropertyChanged(nameof(DrawerGridLength));
                }
            };
        }

        public event Action? RequestClose;
        public void CloseWindow() => RequestClose?.Invoke();

        /// <summary>
        /// Raised on the UI thread every time freshly loaded guide data has been merged (once per source
        /// and once when the load finishes). Playback starts long before the guide has been downloaded,
        /// so the EPG panel has to repaint as soon as data lands instead of waiting for its refresh tick.
        /// </summary>
        public event Action? EpgLoaded;

        /// <summary>
        /// Raised on the UI thread after every playback tick with the raw mpv position/duration. The
        /// VOD host uses it for intro/outro skipping and auto-next; live flows ignore it.
        /// </summary>
        public event Action<double?, double?>? VodPlaybackTick;

        /// <summary>
        /// Raised on the UI thread when stalled playback needs an upstream reachability probe. The host
        /// performs the probe off the UI thread and reports back through <see cref="ReportUpstreamProbeResult"/>.
        /// </summary>
        public event Action<PlaybackStallProbeRequest>? PlaybackStallProbeRequested;

        /// <summary>
        /// Lets the host reload the active VOD episode through its own resume-aware pipeline.
        /// Returns true when the host took ownership of the retry.
        /// </summary>
        public event Func<bool>? RetryVodPlaybackRequested;

        // Sub-ViewModels
        public MainWindowMenuActionsViewModel MenuActions { get; }
        public MainWindowChannelPlaybackActionsViewModel ChannelPlaybackActions { get; }
        public MainWindowRecordingPlaybackActionsViewModel RecordingPlaybackActions { get; }
        public MainWindowDialogActionsViewModel DialogActions { get; } = new();
        public MainWindowShortcutActionsViewModel ShortcutActions { get; }
        public MainWindowTitleBarActionsViewModel TitleBarActions { get; } = new();
        public MainWindowPlaybackActionsViewModel PlaybackActions { get; } = new();
        public MainWindowViewToggleActionsViewModel ViewToggleActions { get; } = new();
        public MainWindowOverlayBindingActionsViewModel OverlayBindingActions { get; } = new();
        public MainWindowOverlayPreviewActionsViewModel OverlayPreviewActions { get; } = new();
        public MainWindowEpgActionsViewModel EpgActions { get; } = new();
        public MainWindowEpgReminderActionsViewModel EpgReminderActions { get; } = new();
        public MainWindowEpgReminderSyncActionsViewModel EpgReminderSyncActions { get; } = new();
        public MainWindowEpgSelectionSyncActionsViewModel EpgSelectionSyncActions { get; } = new();
        public MainWindowChannelListActionsViewModel ChannelListActions { get; } = new();
        public MainWindowChannelInteractionActionsViewModel ChannelInteractionActions { get; } = new();
        public MainWindowChannelPlaybackSyncActionsViewModel ChannelPlaybackSyncActions { get; } = new();
        public MainWindowPlaybackStatusOverlaySyncActionsViewModel PlaybackStatusOverlaySyncActions { get; } = new();
        public MainWindowPlaybackSpeedOverlaySyncActionsViewModel PlaybackSpeedOverlaySyncActions { get; } = new();
        public MainWindowVolumeMuteOverlaySyncActionsViewModel VolumeMuteOverlaySyncActions { get; } = new();
        public MainWindowPlaybackPauseOverlaySyncActionsViewModel PlaybackPauseOverlaySyncActions { get; } = new();
        public MainWindowRecordingActionsViewModel RecordingActions { get; } = new();
        public MainWindowHistoryActionsViewModel HistoryActions { get; } = new();
        public MainWindowTimeshiftOverlaySyncActionsViewModel TimeshiftOverlaySyncActions { get; } = new();
        public MainWindowSourceLoaderViewModel SourceLoader { get; } = new();
        public MainWindowDragDropActionsViewModel DragDropActions { get; }
        public MainWindowWindowStateActionsViewModel WindowStateActions { get; } = new();

        /// <summary>Bottom VOD aggregation dock; hidden until the user enables it in Settings → VOD.</summary>
        public VodDockViewModel VodDock { get; } = new();
        public MainWindowMediaInfoViewModel MediaInfo { get; }
        public MainWindowUpdateBadgeActionsViewModel UpdateBadge { get; } = new();

        private double _volume = 60;
        public double Volume
        {
            get => _volume;
            set
            {
                if (SetProperty(ref _volume, value))
                {
                    _playerEngine?.SetVolume(value);
                }
            }
        }

        private bool _isMuted;
        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (SetProperty(ref _isMuted, value))
                {
                    _playerEngine?.SetMute(value);
                }
            }
        }

        private bool _isPaused;
        public bool IsPaused
        {
            get => _isPaused;
            set
            {
                if (SetProperty(ref _isPaused, value))
                {
                    _playerEngine?.Pause(value);
                    UpdatePlayPauseSymbol();
                }
            }
        }

        private Symbol _playPauseSymbol = Symbol.Play;
        public Symbol PlayPauseSymbol
        {
            get => _playPauseSymbol;
            set => SetProperty(ref _playPauseSymbol, value);
        }

        private double _playbackSpeed = 1.0;
        public double PlaybackSpeed
        {
            get => _playbackSpeed;
            set
            {
                if (SetProperty(ref _playbackSpeed, value))
                {
                    _playerEngine?.SetSpeed(value);
                }
            }
        }

        private EpgService? _epgService;
        private IPlayerEngine? _playerEngine;
        private UserDataStore? _userDataStore;
        private Action<double, double>? _overlayTimeSync;
        private Action<DateTime, DateTime>? _overlayRangeSync;
        private Action<DateTime, DateTime, bool>? _overlayTimeshiftLabelSync;
        private Action? _overlayTimelineSync;
        private System.Net.Http.HttpClient? _httpClient;

        public void SetHttpClient(System.Net.Http.HttpClient client) => _httpClient = client;

        public void InjectServices(
            EpgService epgService, 
            IPlayerEngine playerEngine,
            UserDataStore userDataStore,
            Action<double, double>? overlayTimeSync = null, 
            Action<DateTime, DateTime>? overlayRangeSync = null,
            Action<DateTime, DateTime, bool>? overlayTimeshiftLabelSync = null,
            Action? overlayTimelineSync = null)
        {
            _epgService = epgService;
            _playerEngine = playerEngine;
            _userDataStore = userDataStore;
            _overlayTimeSync = overlayTimeSync;
            _overlayRangeSync = overlayRangeSync;
            _overlayTimeshiftLabelSync = overlayTimeshiftLabelSync;
            _overlayTimelineSync = overlayTimelineSync;
        }

        public IPlayerEngine? PlayerEngine => _playerEngine;

        /// <summary>
        /// Releases the shell's reference to the player. Used on the exit path so timers and callbacks that
        /// are still winding down cannot reach a disposed mpv handle.
        /// </summary>
        public void DetachPlayerEngine() => _playerEngine = null;
        public EpgService? EpgService => _epgService;
        public UserDataStore? UserDataStore => _userDataStore;

        private EpgProgram? _currentPlayingProgram;
        public EpgProgram? CurrentPlayingProgram
        {
            get => _currentPlayingProgram;
            set => SetProperty(ref _currentPlayingProgram, value);
        }

        private double _currentTimePos;
        public double CurrentTimePos
        {
            get => _currentTimePos;
            set => SetProperty(ref _currentTimePos, value);
        }

        private DateTime _lastHistoryUpdate = DateTime.MinValue;

        public void UpdateHistoryProgress()
        {
            if (_userDataStore == null) return;
            var now = DateTime.UtcNow;
            if ((now - _lastHistoryUpdate).TotalSeconds < 5) return;
            _lastHistoryUpdate = now;
            try
            {
                var untitledLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("App_Untitled", "未命名");
                double dur = SeekMaximum;
                if (IsTimeshiftActive) dur = (TimeshiftMax - TimeshiftMin).TotalSeconds;

                HistoryActions.AddOrUpdateHistory(
                    _userDataStore,
                    CurrentTimePos,
                    dur,
                    CurrentChannel,
                    CurrentUrl,
                    IsTimeshiftActive,
                    CurrentPlayingProgram,
                    untitledLabel);
            }
            catch { }
        }

        /// <summary>
        /// Start instant of the currently loaded archive stream: mpv's time-pos is relative to it,
        /// which is not necessarily the program start after a mid-program seek.
        /// </summary>
        public DateTime? ArchiveAnchor => PlaybackFocusTime ?? CurrentPlayingProgram?.Start;

        public DateTime? GetPlaybackLocalTime()
        {
            try
            {
                if (IsTimeshiftActive)
                {
                    var total = Math.Max(1, (TimeshiftMax - TimeshiftMin).TotalSeconds);
                    var sec = Math.Max(0, Math.Min(total, TimeshiftCursorSec));
                    return TimeshiftMin.AddSeconds(sec);
                }
                if (CurrentPlayingProgram != null)
                {
                    // Use cached CurrentTimePos updated by HandlePlaybackTick, anchored on the start of
                    // the loaded catchup stream (not the program start, which drifts after a seek).
                    var anchor = ArchiveAnchor ?? CurrentPlayingProgram.Start;
                    return anchor.AddSeconds(Math.Max(0, CurrentTimePos));
                }
            }
            catch { }
            return null;
        }

        private string FormatTime(double sec)
        {
            if (sec < 0) sec = 0;
            var ts = TimeSpan.FromSeconds(sec);
            return ts.Hours > 0 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
        }

        public void HandlePlaybackTick(double? timePos, double? duration, bool isFirstFrameLogged)
        {
            CurrentTimePos = timePos ?? 0;
            RefreshArchiveAvailableHint();
            if (CurrentTimePos > 0) ChannelPlaybackActions.CheckPlaybackStarted(CurrentTimePos);
            ObservePlaybackHealth(timePos);

            if (CurrentRecordingPlaying != null)
            {
                if (PlayerEngine?.IsEofReached() == true)
                {
                    ClearRecordingPlayingIndicator();
                }
            }

            // Timeshift restarts the next catch-up window when this one reaches the live edge, before the tick
            // machinery freezes the meter at the window end.
            if (IsTimeshiftActive && TryChainTimeshiftAtStreamEnd()) return;

            if (IsTimeshiftActive)
            {
                TimeshiftMax = DateTime.Now;
                // Both hosted timelines (fullscreen overlay + windowed bottom bar) anchor their meter to the
                // timeshift window, so the bounds have to travel with every tick, not just while seeking.
                try { _overlayRangeSync?.Invoke(TimeshiftMin, TimeshiftMax); } catch { }
                var posMpv = timePos ?? 0;
                var currentPlaybackTime = TimeshiftStart.AddSeconds(posMpv);
                var current = (currentPlaybackTime - TimeshiftMin).TotalSeconds;
                var total = (TimeshiftMax - TimeshiftMin).TotalSeconds;
                
                if (!IsSeeking)
                {
                    TimeshiftCursorSec = Math.Max(0, Math.Min(total, current));
                    UpdateTimeshiftUi();
                }
                else
                {
                    try 
                    { 
                        DurationText = TimeshiftMax.ToString("yyyy-MM-dd HH:mm:ss");
                    } catch { }
                }

                if (CurrentChannel != null && EpgService != null)
                {
                    var programs = EpgService.GetPrograms(CurrentChannel.TvgId, CurrentChannel.TvgName, CurrentChannel.Name);
                    var programAtTime = programs?.FirstOrDefault(p => currentPlaybackTime >= p.Start && currentPlaybackTime < p.End);
                    if (programAtTime != null && programAtTime != CurrentPlayingProgram)
                    {
                        CurrentPlayingProgram = programAtTime;
                    }
                }
            }
            else if (PlaybackMode == PlaybackMode.Replay && ArchiveAnchor.HasValue && TryGetArchiveInterval(out var intervalStart, out var intervalEnd))
            {
                ObserveReplayEndOfStream(intervalEnd);
                // Replay: the loaded stream starts at the requested seek time, so mpv's time-pos is
                // relative to that instant. The progress bar must describe the *archive interval*
                // instead: the left label moves inside it while the right label keeps its length (before,
                // the right label shrank after every seek because it showed the remaining window reported
                // by mpv). The interval is the playing programme when the EPG has one, and otherwise the
                // window that was requested: an RTSP/PLTV catchup stream reports no usable duration, so
                // without that fallback the meter stayed empty and could not be dragged at all.
                var total = Math.Max(1, (intervalEnd - intervalStart).TotalSeconds);
                var pos = Math.Max(0, Math.Min(total, (ArchiveAnchor!.Value - intervalStart).TotalSeconds + CurrentTimePos));

                if (!IsSeeking)
                {
                    SeekMaximum = total;
                    SeekValue = pos;
                }
                ElapsedTimeText = FormatTime(pos);
                DurationText = FormatTime(total);
                _overlayTimeSync?.Invoke(pos, total);
            }
            else
            {
                if (!IsSeeking && duration.HasValue && duration.Value > 0)
                {
                    SeekMaximum = duration.Value;
                    SeekValue = timePos ?? 0;
                }
                ElapsedTimeText = FormatTime(timePos ?? 0);
                if (duration.HasValue) DurationText = FormatTime(duration.Value);
                
                if (timePos.HasValue && duration.HasValue)
                {
                    _overlayTimeSync?.Invoke(timePos.Value, duration.Value);
                }
            }
            // Feeds the overlay's EPG timeline (meter window, programme strip, detail row). Runs after the
            // branches above so CurrentPlayingProgram / TimeshiftCursorSec are already up to date.
            try { _overlayTimelineSync?.Invoke(); } catch { }
            UpdateHistoryProgress();
            RefreshPlaybackInfo();

            try { VodPlaybackTick?.Invoke(timePos, duration); } catch { }
        }

        /// <summary>
        /// The catch-up url behind a timeshift session is a bounded window: it ends at the live edge that existed
        /// when it was requested. When playback reaches that end, re-open the next window from where it stopped,
        /// so timeshift keeps rolling across programme boundaries instead of freezing on one programme. A stop
        /// that is already inside the enter-back margin of the live edge is handed back to the live stream.
        /// </summary>
        bool TryChainTimeshiftAtStreamEnd()
        {
            try
            {
                if (IsSeeking || CurrentChannel == null) return false;
                if (PlayerEngine?.IsEofReached() != true) return false;
                if ((DateTime.UtcNow - _timeshiftChainUtc).TotalSeconds < 3) return false;
                _timeshiftChainUtc = DateTime.UtcNow;

                // The requested window end is where the stream stopped; mpv may already have reset time-pos to
                // zero when the tick observes the eof flag, so fall back to the last loaded window end.
                var eofPos = CurrentTimePos;
                var windowEnd = ArchiveWindowEnd;
                var reached = windowEnd ?? TimeshiftStart.AddSeconds(Math.Max(0, CurrentTimePos));
                if (reached <= TimeshiftStart) reached = TimeshiftStart;

                var lag = (DateTime.Now - reached).TotalSeconds;
                var returnToLive = lag <= TimeshiftEnterBackSeconds + 15;
                try
                {
                    // Read-only NG observation (A-03): records EOF position, requested end, reached
                    // instant, lag and next start before the existing continuation decision runs.
                    var sample = ArchiveContinuationObservation.CaptureTimeshift(
                        TimeshiftStart, windowEnd ?? reached, reached, lag, eofPos, returnToLive);
                    Diagnostics.Logger.Info($"[Timeshift] {ArchiveContinuationObservation.Format(sample)}");
                }
                catch { }
                if (returnToLive)
                {
                    Diagnostics.Logger.Info($"[Timeshift] 时移已追到直播边缘，切回直播 channel={CurrentChannel?.Name ?? ""} lag={lag:0.#}s windowEnd={windowEnd:yyyy-MM-dd HH:mm:ss}");
                    IsTimeshiftActive = false;
                    return true;
                }

                Diagnostics.Logger.Info($"[Timeshift] 时移续窗 channel={CurrentChannel?.Name ?? ""} nextStart={reached:yyyy-MM-dd HH:mm:ss} windowEnd={windowEnd:yyyy-MM-dd HH:mm:ss} lag={lag:0.#}s");
                TimeshiftStart = reached;
                TimeshiftCursorSec = Math.Max(0, (reached - TimeshiftMin).TotalSeconds);
                ChannelPlaybackActions.PlayCatchupAt(CurrentChannel, reached, keepTimeshiftMode: true);
                return true;
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Timeshift] 续窗处理失败: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        private bool _isTimeshiftActive;
        private bool _timeshiftSeeked;
        private bool _timeshiftSeekedForUi;
        private bool _timeshiftReturnHasStatus;
        private PlaybackStatusKind _timeshiftReturnKind = PlaybackStatusKind.Live;
        private bool _suppressTimeshiftAutoReturn;
        private EpgProgram? _timeshiftReturnProgram;

        /// <summary>How far behind the live edge a timeshift session starts, so there is archive
        /// content to pause/rewind right away (and the requested window is not zero length).</summary>
        internal const int TimeshiftEnterBackSeconds = 30;
        /// <summary>Last time a timeshift window was chained, so a sticky eof flag cannot spin the chain loop.</summary>
        private DateTime _timeshiftChainUtc;
        /// <summary>Replay URL whose end-of-stream was already recorded, so the observation logs once.</summary>
        private string _replayEofObservedUrl = "";

        /// <summary>
        /// Read-only NG observation (A-03) for a replay that reached EOF. Records whether the stream
        /// stopped before or at/after the requested programme end; never changes replay behaviour.
        /// </summary>
        private void ObserveReplayEndOfStream(DateTime requestedEnd)
        {
            try
            {
                if (PlayerEngine?.IsEofReached() != true) return;
                var url = CurrentUrl ?? "";
                if (string.Equals(_replayEofObservedUrl, url, StringComparison.Ordinal)) return;
                _replayEofObservedUrl = url;
                var anchor = ArchiveAnchor ?? requestedEnd;
                var sample = ArchiveContinuationObservation.CaptureReplayEof(
                    anchor, requestedEnd, CurrentTimePos, DateTime.Now);
                Diagnostics.Logger.Info($"[Replay] {ArchiveContinuationObservation.Format(sample)}");
            }
            catch { }
        }
        private PlaybackState _playbackState = PlaybackState.Default;

        // Stall watchdog and upstream notice state. The watchdog only observes raw stream signals; the shell
        // translates its observations into a user-facing reason and (for long stalls) an upstream probe.
        private readonly PlaybackStallWatchdog _playbackStallWatchdog = new();
        private int _playbackGeneration;
        private PlaybackStallState _lastStallState = PlaybackStallState.Healthy;
        private bool _upstreamProbeInFlight;
        private DateTime _probeStartedUtc;
        // Live reconnect: keep the channel and retry within a bounded wait budget instead of dropping playback.
        private readonly LiveReconnectController _liveReconnect = new();
        private bool _issuingReconnectReload;
        // True while a manual retry re-issues the load: a new load event must not reset the retry counter.
        private bool _issuingRetryReload;
        // Consecutive manual retry count, kept for the retry log only.
        private int _playbackRetryAttempt;
        private bool _reconnectProbeSawReachable;
        private double _reconnectStartPos;
        private double _reconnectAttemptBaselinePos;
        internal LiveReconnectController LiveReconnect => _liveReconnect;
        internal int PlaybackGenerationForTests => _playbackGeneration;
        /// <summary>True while the reconnect wait owns the session (waiting, attempting or exhausted).</summary>
        internal bool IsLiveReconnectHolding => _liveReconnect.IsActive || _liveReconnect.IsExhausted;
        private PlaybackNoticeKind _playbackNoticeKind = PlaybackNoticeKind.None;
        // True while the VOD loading page is shown from play-start until the first frame arrives or
        // the session ends; keeps the short healthy gap from hiding the notice before the stall grace.
        private bool _vodStartupBuffering;

        public bool IsTimeshiftActive
        {
            get => _isTimeshiftActive;
            set
            {
                if (_isTimeshiftActive != value)
                {
                    if (value)
                    {
                        // Attempting to enable
                        if (!CanEnableTimeshift())
                        {
                            // Revert UI if bound
                            OnPropertyChanged(nameof(IsTimeshiftActive));
                            return;
                        }
                    }

                    SetProperty(ref _isTimeshiftActive, value);
                    HandleTimeshiftChanged(value);
                }
            }
        }

        private bool CanEnableTimeshift()
        {
            if (_playerEngine == null)
            {
                Diagnostics.Logger.Warn($"[Timeshift] 无法开启时移 reason=no_player channel={CurrentChannel?.Name ?? ""}");
                return false;
            }
            if (CurrentRecordingPlaying != null)
            {
                Diagnostics.Logger.Warn($"[Timeshift] 无法开启时移 reason=recording_playing channel={CurrentChannel?.Name ?? ""}");
                return false;
            }
            if (string.IsNullOrWhiteSpace(CurrentUrl))
            {
                Diagnostics.Logger.Warn($"[Timeshift] 无法开启时移 reason=no_current_url channel={CurrentChannel?.Name ?? ""}");
                return false;
            }
            bool hasSource = CurrentChannel != null && !string.IsNullOrEmpty(CurrentChannel.CatchupSource);
            bool hasFallback = AppSettings.Current.Timeshift.Enabled && !string.IsNullOrEmpty(AppSettings.Current.Timeshift.UrlFormat);
            if (!hasSource && !hasFallback)
            {
                Diagnostics.Logger.Warn($"[Timeshift] 无法开启时移 reason=no_archive_source channel={CurrentChannel?.Name ?? ""} hasCatchupSource={hasSource} timeshiftEnabled={AppSettings.Current.Timeshift.Enabled} hasUrlFormat={!string.IsNullOrWhiteSpace(AppSettings.Current.Timeshift.UrlFormat)}");
            }
            return hasSource || hasFallback;
        }

        private void HandleTimeshiftChanged(bool on)
        {
            try 
            {
                Diagnostics.Logger.Info(on
                    ? $"[Timeshift] 时移已开启 channel={CurrentChannel?.Name ?? ""} mode={PlaybackMode}"
                    : $"[Timeshift] 时移已关闭 channel={CurrentChannel?.Name ?? ""} seeked={_timeshiftSeeked} suppressAutoReturn={_suppressTimeshiftAutoReturn}");
            } 
            catch { }

            // ClearRecordingPlayingIndicator logic (implied by not being recording state)

            if (on)
            {
                _timeshiftSeeked = false;
                _timeshiftSeekedForUi = false;
                _timeshiftReturnHasStatus = false;
                _timeshiftReturnProgram = CurrentPlayingProgram;
                if (CurrentRecordingPlaying != null)
                {
                    _timeshiftReturnHasStatus = true;
                    _timeshiftReturnKind = PlaybackStatusKind.Record;
                }
                else if (CurrentPlayingProgram != null)
                {
                    _timeshiftReturnHasStatus = true;
                    _timeshiftReturnKind = PlaybackStatusKind.Playback;
                }
                else if (!string.IsNullOrWhiteSpace(CurrentUrl))
                {
                    _timeshiftReturnHasStatus = true;
                    _timeshiftReturnKind = PlaybackStatusKind.Live;
                }
                if (CurrentPlayingProgram != null)
                {
                    CurrentPlayingProgram = null;
                }
                var range = TimeshiftOverlaySyncActions.CalculateTimeshiftRange(
                    CurrentChannel,
                    _epgService,
                    AppSettings.Current.Timeshift.DurationHours);

                TimeshiftMin = range.Min;
                TimeshiftMax = range.Max;
                TimeshiftStart = range.Start;
                TimeshiftCursorSec = range.CursorSec;
                Diagnostics.Logger.Info($"[Timeshift] 进入时移窗口 channel={CurrentChannel?.Name ?? ""} min={TimeshiftMin:yyyy-MM-dd HH:mm:ss} max={TimeshiftMax:yyyy-MM-dd HH:mm:ss} start={TimeshiftStart:yyyy-MM-dd HH:mm:ss} cursor={TimeshiftCursorSec:0.#}s enterBack={TimeshiftEnterBackSeconds}s");
                DispatchPlaybackEvent(new StartTimeshiftPlayback(
                    CurrentChannel?.TvgId ?? CurrentChannel?.Id ?? CurrentChannel?.Name ?? "",
                    TimeshiftMin.AddSeconds(TimeshiftCursorSec),
                    null,
                    CurrentUrl));
                
                // Initial UI Sync
                UpdateTimeshiftUi();
                SyncPlaybackSpeed(true, true, false);

                // Really switch to the archive stream. Previously entering timeshift only flipped the UI
                // state, so the picture stayed live and pause/rewind had nothing to act on.
                if (CurrentChannel != null)
                {
                    var start = TimeshiftMax.AddSeconds(-TimeshiftEnterBackSeconds);
                    if (start < TimeshiftMin) start = TimeshiftMin;
                    TimeshiftStart = start;
                    TimeshiftCursorSec = Math.Max(0, (start - TimeshiftMin).TotalSeconds);
                    Diagnostics.Logger.Info($"[Timeshift] 回退进入时移 channel={CurrentChannel.Name} start={start:yyyy-MM-dd HH:mm:ss} back={TimeshiftEnterBackSeconds}s cursor={TimeshiftCursorSec:0.#}s");
                    ChannelPlaybackActions.PlayCatchupAt(CurrentChannel, start, keepTimeshiftMode: true);
                    UpdateTimeshiftUi();
                }
            }
            else
            {
                var shouldReturnLive = _timeshiftSeeked && !_suppressTimeshiftAutoReturn;
                _timeshiftSeeked = false;
                _suppressTimeshiftAutoReturn = false;

                if (shouldReturnLive)
                {
                    Diagnostics.Logger.Info($"[Timeshift] 退出时移，回到直播 channel={CurrentChannel?.Name ?? ""} reason=seeked_return_live");
                    if (CurrentChannel != null)
                    {
                        try { ChannelPlaybackActions.PlayChannel(CurrentChannel); } catch { }
                    }
                    SyncPlaybackSpeed(false, true, true);
                    return;
                }

                if (_timeshiftReturnHasStatus)
                {
                    Diagnostics.Logger.Info($"[Timeshift] 退出时移，恢复原播放状态 channel={CurrentChannel?.Name ?? ""} reason=restore_{_timeshiftReturnKind}");
                    if (_timeshiftReturnKind == PlaybackStatusKind.Playback && _timeshiftReturnProgram != null)
                    {
                        CurrentPlayingProgram = _timeshiftReturnProgram;
                    }
                    _timeshiftReturnProgram = null;
                    if (_timeshiftReturnKind == PlaybackStatusKind.Record)
                    {
                        DispatchPlaybackEvent(new StartRecordingPlayback(CurrentUrl));
                    }
                    else if (_timeshiftReturnKind == PlaybackStatusKind.Playback)
                    {
                        DispatchPlaybackEvent(new StartReplayPlayback(
                            CurrentChannel?.TvgId ?? CurrentChannel?.Id ?? CurrentChannel?.Name ?? "",
                            _timeshiftReturnProgram,
                            CurrentUrl));
                    }
                    else
                    {
                        DispatchPlaybackEvent(new StartLivePlayback(
                            CurrentChannel?.TvgId ?? CurrentChannel?.Id ?? CurrentChannel?.Name ?? "",
                            _timeshiftReturnProgram,
                            CurrentUrl));
                    }
                    var enableSpeed = _timeshiftReturnKind == PlaybackStatusKind.Playback || _timeshiftReturnKind == PlaybackStatusKind.Record;
                    SyncPlaybackSpeed(enableSpeed, true, !enableSpeed);
                }
                else
                {
                    Diagnostics.Logger.Info($"[Timeshift] 退出时移，停止播放 channel={CurrentChannel?.Name ?? ""} reason=stopped");
                    DispatchPlaybackEvent(new StopPlayback(false));
                    SyncPlaybackSpeed(false, true, true);
                }
            }
        }

        internal void DispatchPlaybackEvent(PlaybackEvent ev)
        {
            var next = PlaybackStateReducer.Reduce(_playbackState, ev);
            _playbackState = next;
            PlaybackMode = next.Mode;
            PlaybackWindowForm = next.WindowForm;
            PlaybackFocusTime = next.FocusTime;
            if (ev is StartLivePlayback or StartReplayPlayback or StartTimeshiftPlayback or StartRecordingPlayback or StartLocalFilePlayback or StartVodPlayback)
            {
                // A reconnect reload is still the same live session: keep the reconnect state and
                // its waiting notice, only the stall watchdog restarts for the freshly loaded stream.
                var preserveReconnect = _issuingReconnectReload && ev is StartLivePlayback;
                if (!_issuingRetryReload) _playbackRetryAttempt = 0;
                IsPaused = false;
                UpdatePlayPauseSymbol();
                // Every new load starts a fresh playback generation: stale probe results and stall timers
                // from the previous stream must not leak into the new one.
                PlayerEngine?.SetPlaybackBufferMode(PlaybackCacheProfiles.ForPlaybackModeName(next.Mode.ToString()));
                _playbackGeneration++;
                _playbackStallWatchdog.Reset();
                _lastStallState = PlaybackStallState.Healthy;
                _upstreamProbeInFlight = false;
                if (!preserveReconnect)
                {
                    ResetLiveReconnectState();
                    HidePlaybackNotice();
                }
                if (ev is StartVodPlayback)
                {
                    // Clear the previous title's meter while the new VOD stream opens so the bar
                    // never lingers at the previous episode's duration (e.g. 0:00 / 1:52).
                    SeekValue = 0;
                    ElapsedTimeText = "00:00";
                    DurationText = "00:00";
                }
            }
            else if (next.Mode == PlaybackMode.Stopped)
            {
                _playbackGeneration++;
                _playbackStallWatchdog.Reset();
                _lastStallState = PlaybackStallState.Healthy;
                _upstreamProbeInFlight = false;
                ResetLiveReconnectState();
                MediaInfoPanelVisible = false;
                HidePlaybackNotice();
            }
            ApplyPlaybackProjection(next);
        }

        internal void RefreshPlaybackProjection()
        {
            ApplyPlaybackProjection(_playbackState);
        }

        private void ApplyPlaybackProjection(PlaybackState state)
        {
            if (state.Mode == PlaybackMode.Stopped)
            {
                PlaybackStatusText = "";
                PlaybackStatusBrush = ResolvePlaybackStatusBrush(PlaybackStatusBrushKind.Live);
                IsSpeedEnabled = false;
                IsPaused = false;
                UpdatePlayPauseSymbol();
                RefreshPlaybackInfo();
                return;
            }

            var text = ResolvePlaybackStatusText(state.Mode);
            var brushKind = ResolvePlaybackStatusBrushKind(state.Mode);
            PlaybackStatusOverlaySyncActions.Sync(
                new PlaybackStatusState(text, brushKind),
                ResolvePlaybackStatusBrush,
                (t, b) =>
                {
                    PlaybackStatusText = t;
                    PlaybackStatusBrush = b;
                },
                null,
                null
            );

            IsSpeedEnabled = MainWindowPlaybackSpeedOverlaySyncActionsViewModel.IsSpeedMode(state.Mode);
            UpdatePlayPauseSymbol();
            RefreshPlaybackInfo();
        }

        private void UpdatePlayPauseSymbol()
        {
            PlayPauseSymbol = PlaybackMode == PlaybackMode.Stopped || IsPaused
                ? Symbol.Play
                : Symbol.Pause;
        }

        private string ResolvePlaybackStatusText(PlaybackMode mode)
        {
            return mode switch
            {
                PlaybackMode.Timeshift => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Timeshift", "时移"),
                PlaybackMode.Replay => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Playback", "回放"),
                PlaybackMode.RecordingPlayback => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Record", "录播"),
                PlaybackMode.LocalFile => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_LocalFile", "本地"),
            PlaybackMode.Vod => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Vod", "点播"),
                _ => LibmpvIptvClient.Helpers.ResxLocalizer.Get("EPG_Status_Live", "直播")
            };
        }

        internal PlaybackStatusBrushKind ResolvePlaybackStatusBrushKind(PlaybackMode mode)
        {
            return mode switch
            {
                PlaybackMode.Timeshift => PlaybackStatusBrushKind.Timeshift,
                PlaybackMode.Replay => PlaybackStatusBrushKind.Replay,
                PlaybackMode.Vod => PlaybackStatusBrushKind.Vod,
                PlaybackMode.RecordingPlayback => PlaybackStatusBrushKind.Recording,
                PlaybackMode.LocalFile => PlaybackStatusBrushKind.Local,
                _ => PlaybackStatusBrushKind.Live
            };
        }

        // Helper to resolve brush (need to replicate logic or inject service)
        // For now, we can use a simplified version or assume View handles brush conversion if we expose Kind.
        // But existing code uses Brush. 
        // We will need a way to get resources. 
        // Hack: Application.Current.FindResource or pass a provider.
        // Better: Use a dedicated Service for Resource/Brush resolution.
        // For this step, I'll use Application.Current.FindResource carefully.
        
        internal System.Windows.Media.Brush ResolvePlaybackStatusBrush(PlaybackStatusBrushKind kind)
        {
            try
            {
                return kind switch
                {
                    PlaybackStatusBrushKind.Orange => (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("StatusTimeshiftBrush"),
                    PlaybackStatusBrushKind.Timeshift => (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("StatusTimeshiftBrush"),
                    PlaybackStatusBrushKind.Replay => (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("StatusReplayBrush"),
                    PlaybackStatusBrushKind.Vod => (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("StatusVodBrush"),
                    PlaybackStatusBrushKind.Recording => (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("StatusRecordingBrush"),
                    PlaybackStatusBrushKind.Local => (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("StatusLocalBrush"),
                    _ => (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("StatusLiveBrush")
                };
            }
            catch
            {
                return System.Windows.Media.Brushes.White;
            }
        }

        public void MarkTimeshiftSeeked()
        {
            _timeshiftSeeked = true;
            _timeshiftSeekedForUi = true;
            var archiveTag = IsTimeshiftActive || PlaybackMode == PlaybackMode.Timeshift ? "[Timeshift]" : "[Replay]";
            Diagnostics.Logger.Debug($"{archiveTag} 标记时间轴已定位 channel={CurrentChannel?.Name ?? ""} mode={PlaybackMode} cursor={TimeshiftCursorSec:0.#}s");
        }

        public bool ConsumeTimeshiftSeekedForUi()
        {
            if (!_timeshiftSeekedForUi) return false;
            _timeshiftSeekedForUi = false;
            return true;
        }

        public void DisableTimeshiftForStop()
        {
            if (!IsTimeshiftActive)
            {
                _suppressTimeshiftAutoReturn = false;
                return;
            }
            Diagnostics.Logger.Info($"[Timeshift] 停止播放，关闭时移 channel={CurrentChannel?.Name ?? ""} reason=stop");
            _suppressTimeshiftAutoReturn = true;
            IsTimeshiftActive = false;
        }

        public void UpdateTimeshiftUi()
        {
             try
            {
                if (!IsTimeshiftActive) return;
                
                // We don't have _mpv here directly for GetTimePos used in BuildState.
                // However, BuildState uses _mpv for normal playback (IsActive=false).
                // For Timeshift (IsActive=true), BuildState uses internal calculations mostly, 
                // BUT it might use _mpv if we passed it?
                // Let's check MainWindowTimeshiftOverlaySyncActionsViewModel.BuildState
                // It takes MpvInterop mpv.
                // In Timeshift mode, it sets state.Max = DateTime.Now and calculates offsets.
                // It does NOT use mpv in IsActive=true block.
                
                var state = TimeshiftOverlaySyncActions.BuildState(
                    true,
                    TimeshiftMin,
                    TimeshiftMax,
                    TimeshiftCursorSec,
                    null, // MPV not needed for Timeshift Active calculation in BuildState
                    IsSeeking,
                    SeekValue);

                TimeshiftOverlaySyncActions.Sync(
                    state,
                    (val, max) => 
                    { 
                        SeekMaximum = max; 
                        if (!IsSeeking) SeekValue = val; 
                    },
                    (elapsed, duration) => 
                    { 
                        ElapsedTimeText = elapsed;
                        DurationText = duration;
                    },
                    (cur, total) => { try { _overlayTimeSync?.Invoke(cur, total); } catch { } },
                    (min, max) => { try { _overlayRangeSync?.Invoke(min, max); } catch { } },
                    (cursor, max, seeking) => { try { _overlayTimeshiftLabelSync?.Invoke(cursor, max, seeking); } catch { } });
            }
            catch { }
        }

        private void SyncPlaybackSpeed(bool enabled, bool syncMpv, bool resetLocalSpeedWhenDisabled)
        {
             try
            {
                IsSpeedEnabled = enabled;
                var state = PlaybackSpeedOverlaySyncActions.BuildState(PlaybackSpeed, enabled);
                if (!enabled && resetLocalSpeedWhenDisabled)
                {
                    PlaybackSpeed = state.Speed;
                }
                SpeedText = state.Label;
                
                // Sync MPV via Action if needed, or rely on property change if MPV observes it
                if (syncMpv)
                {
                     // We need a way to set MPV speed. 
                     // Currently MainWindow.xaml.cs handles this via OnShellPropertyChanged?
                     // No, MainWindow calls _shell.PlaybackActions.TrySetSpeed(_mpv, speed).
                     // But here we are in VM.
                     // We can rely on `PlaybackSpeed` property change to trigger MainWindow's listener 
                     // if we set `PlaybackSpeed`.
                     // But if `PlaybackSpeed` doesn't change (e.g. just enabling/disabling), we might need explicit sync.
                     // However, `SyncPlaybackSpeed` in MainWindow also called `TrySetSpeed`.
                     // Let's rely on PropertyChanged for now, or add a request action.
                     // Actually, `IsSpeedEnabled` change might need to trigger UI update.
                }
            }
            catch { }
        }


        private DateTime _timeshiftMin;
        public DateTime TimeshiftMin
        {
            get => _timeshiftMin;
            set => SetProperty(ref _timeshiftMin, value);
        }

        private DateTime _timeshiftMax;
        public DateTime TimeshiftMax
        {
            get => _timeshiftMax;
            set => SetProperty(ref _timeshiftMax, value);
        }

        private DateTime _timeshiftStart;
        public DateTime TimeshiftStart
        {
            get => _timeshiftStart;
            set => SetProperty(ref _timeshiftStart, value);
        }

        private double _timeshiftCursorSec;
        public double TimeshiftCursorSec
        {
            get => _timeshiftCursorSec;
            set => SetProperty(ref _timeshiftCursorSec, value);
        }

        private List<Channel> _channels = new List<Channel>();
        public List<Channel> Channels
        {
            get => _channels;
            set => SetProperty(ref _channels, value);
        }

        private Channel? _currentChannel;
        public Channel? CurrentChannel
        {
            get => _currentChannel;
            set
            {
                if (SetProperty(ref _currentChannel, value))
                {
                    // Per-playlist memory: remember what the user is watching in the playlist it came from.
                    SourceLoader.RememberChannel(CurrentSourceUrl, value);
                }
            }
        }

        /// <summary>
        /// Remembers the stream variant the user explicitly picked for a channel, so playing that
        /// channel again (or in the next session) starts on the same variant.
        /// </summary>
        public void RememberChannelSource(Channel? channel, Source? source)
        {
            if (channel == null || source == null || string.IsNullOrWhiteSpace(source.Url)) return;
            if (!AppSettings.Current.RememberChannelSource) return;
            try
            {
                UserDataStore?.SetPreferredSource(UserDataStore.ComputeChannelKey(channel), source.Url);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Source] 记住频道源失败 channel={channel.Name} source={source.Name}: {ex.Message}");
            }
        }

        /// <summary>
        /// Selects the stream variant the user picked for this channel before, when that variant is
        /// still available. Never applied to the channel that is already playing, otherwise the
        /// automatic health-based degrade (which replays the same channel) would be undone.
        /// </summary>
        public void ApplyRememberedChannelSource(Channel? channel)
        {
            // The channel that is already on the air keeps whatever variant it currently plays.
            if (channel == null || ReferenceEquals(channel, CurrentChannel)) return;
            if (!AppSettings.Current.RememberChannelSource) return;
            try
            {
                var store = UserDataStore;
                if (store == null) return;

                var preferred = store.GetPreferredSource(UserDataStore.ComputeChannelKey(channel));
                if (string.IsNullOrWhiteSpace(preferred)) return;

                var match = SourceLoader.BuildSourcesForChannel(channel, Channels)
                    .FirstOrDefault(s => s != null && string.Equals(s.Url, preferred, StringComparison.OrdinalIgnoreCase));
                if (match == null || ReferenceEquals(channel.Tag, match)) return;

                channel.Tag = match;
                LibmpvIptvClient.Diagnostics.Logger.Debug(
                    $"[Source] 恢复记住的频道源 channel={channel.Name} source={match.Name ?? match.Url}");
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Source] 应用记住的频道源失败 channel={channel.Name}: {ex.Message}");
            }
        }

        private List<Source> _currentSources = new List<Source>();
        public List<Source> CurrentSources
        {
            get => _currentSources;
            set => SetProperty(ref _currentSources, value);
        }

        private string? _selectedGroup;
        public string? SelectedGroup
        {
            get => _selectedGroup;
            set
            {
                if (SetProperty(ref _selectedGroup, value))
                {
                    ApplyChannelFilter();
                }
            }
        }

        private IReadOnlyList<Channel> _filteredChannels = new List<Channel>();
        public IReadOnlyList<Channel> FilteredChannels
        {
            get => _filteredChannels;
            set => SetProperty(ref _filteredChannels, value);
        }

        private IReadOnlyList<ChannelGroupItem> _channelGroups = new List<ChannelGroupItem>();
        public IReadOnlyList<ChannelGroupItem> ChannelGroups
        {
            get => _channelGroups;
            set => SetProperty(ref _channelGroups, value);
        }

        private IReadOnlyList<Channel> _favorites = new List<Channel>();
        public IReadOnlyList<Channel> Favorites
        {
            get => _favorites;
            set => SetProperty(ref _favorites, value);
        }
        
        private IReadOnlyList<HistoryItem> _history = new List<HistoryItem>();
        public IReadOnlyList<HistoryItem> History
        {
            get => _history;
            set => SetProperty(ref _history, value);
        }

        private string _searchText = "";
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    ApplyChannelFilter();
                }
            }
        }
        
        private string _filterCountText = "";
        public string FilterCountText
        {
            get => _filterCountText;
            set => SetProperty(ref _filterCountText, value);
        }

        public void ApplyChannelFilter()
        {
            var result = ChannelListActions.BuildChannelFilterResult(Channels, SearchText, SelectedGroup);
            FilteredChannels = result.Channels;
            FilterCountText = result.CountText;
            UpdateGroups();
        }

        public void UpdateGroups()
        {
            ChannelGroups = ChannelListActions.BuildGroups(Channels, CurrentSourceUrl);
        }

        public void UpdateFavorites()
        {
            if (UserDataStore == null) return;
            Favorites = ChannelInteractionActions.BuildFavoriteList(Channels, c => UserDataStore.ComputeKey(c));
        }

        /// <summary>
        /// 修复 Bug #1：从 UserDataStore 的持久化收藏列表还原所有 Channel.Favorite 标记。
        /// 必须在 LoadChannels 后、UpdateFavorites 前调用。
        /// 之前漏掉了这一步，导致重启后 Channel.Favorite 全部为 false，收藏目录永远为空。
        /// </summary>
        public void ApplyFavoritesFromStore(List<Channel> channels)
        {
            if (UserDataStore == null || channels == null) return;
            foreach (var c in channels)
            {
                if (c == null) continue;
                try
                {
                    var key = UserDataStore.ComputeKey(c);
                    c.Favorite = UserDataStore.IsFavorite(key);
                }
                catch { }
            }
        }

        public void LoadHistory()
        {
            if (UserDataStore != null)
                History = UserDataStore.GetHistory();
        }


        public void InitializeServices()
        {
            M3UParser = new LibmpvIptvClient.Services.M3UParser();
            var checker = new LibmpvIptvClient.Services.IptvCheckerClient(M3UParser, "", "/api/export/json", "/api/export/m3u", "");
            ChannelService = new LibmpvIptvClient.Services.ChannelService(M3UParser, checker);
        }

        public LibmpvIptvClient.Services.M3UParser? M3UParser { get; private set; }
        public LibmpvIptvClient.Services.ChannelService? ChannelService { get; private set; }
        /// <summary>True only when the most recent standard channel load produced channels and updated the UI.</summary>
        public bool LastChannelLoadSucceeded { get; private set; }

        public async System.Threading.Tasks.Task LoadChannels(string url, bool forceRefresh = false)
        {
            LastChannelLoadSucceeded = false;
            CurrentSourceUrl = url;
            if (ChannelService == null) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 正在加载频道 url={url} forceRefresh={forceRefresh}");

                var (loadedChannels, loadedTvgUrl) = await SourceLoader.LoadChannelsAsync(ChannelService, url, msg => LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] {msg}"), forceRefresh);

                ChannelListActions.ComputeGlobalIndices(loadedChannels);
                ApplyFavoritesFromStore(loadedChannels);

                if (loadedChannels.Count == 0)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Playlist] 未解析到频道 url={url} elapsed={sw.ElapsedMilliseconds}ms");
                    return;
                }

                var epgUrls = AppSettings.Current.Epg.GetEffectiveUrlsForSource(url, AppSettings.Current.SavedSources);
                if (!string.IsNullOrWhiteSpace(loadedTvgUrl) &&
                    !epgUrls.Contains(loadedTvgUrl.Trim(), System.StringComparer.OrdinalIgnoreCase))
                {
                    epgUrls.Add(loadedTvgUrl.Trim());
                }

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Channels = loadedChannels;
                    FilteredChannels = loadedChannels;
                    FilterCountText = string.Format(LibmpvIptvClient.Helpers.ResxLocalizer.Get("Drawer_CountAll", "共 {0} 个频道"), loadedChannels.Count);
                    LoadHistory();
                    RestoreRememberedChannel(loadedChannels);
                });
                LastChannelLoadSucceeded = true;
                // ChannelService already logs the completion summary under [Channel]; this line records
                // that the UI has applied the list, so keep it as detail to avoid duplicate "加载完成" lines.
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Playlist] 频道列表已应用到界面 channels={loadedChannels.Count} elapsed={sw.ElapsedMilliseconds}ms url={url}");

                // No full-list health scan here: sources are probed only when their channel
                // starts playing (SourceHealthService.ProbeChannelSourcesAsync), keeping
                // ONU/modem line limits free for playback startup.
                try
                {
                    // NEW-14: Run DNS prefetch and connection preheat in parallel instead of sequentially
                    _ = Task.WhenAll(
                        Task.Run(() => LibmpvIptvClient.Services.DnsPrefetcher.PrefetchForChannels(loadedChannels, maxHosts: 60)),
                        Task.Run(() => LibmpvIptvClient.Services.ConnectionPreheater.PreheatForChannels(loadedChannels, maxHosts: 30))
                    );
                }
                catch { }

                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        var filterResult = ChannelListActions.BuildChannelFilterResult(loadedChannels, SearchText, SelectedGroup);
                        var groupsResult = ChannelListActions.BuildGroups(loadedChannels, url);
                        var favoritesResult = ChannelInteractionActions.BuildFavoriteList(loadedChannels, c => UserDataStore.ComputeKey(c));
                        System.Windows.Application.Current.Dispatcher.Invoke(() =>
                        {
                            FilteredChannels = filterResult.Channels;
                            FilterCountText = filterResult.CountText;
                            ChannelGroups = groupsResult;
                            Favorites = favoritesResult;
                        });
                    }
                    catch (Exception ex)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Warn($"[Channel] 频道筛选/分组构建失败: {ex.Message}");
                    }
                });

                if (epgUrls.Count > 0 && _epgService != null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[EPG] 开始加载节目单 sources={epgUrls.Count}");
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        try
                        {
                            // The service reports after every merged source: the channel titles and the
                            // guide panel are updated with the first source instead of the last one.
                            // The report runs on the EPG background thread, so Post instead of Invoke and
                            // coalesce overlapping updates: a sync Invoke here blocks on the UI thread
                            // right after a channel load and is the suspected cause of the startup hang
                            // reported in issue #46.
                            var titleSyncQueued = 0;
                            await _epgService.LoadEpgAsync(epgUrls, () =>
                            {
                                if (System.Threading.Interlocked.Exchange(ref titleSyncQueued, 1) == 1) return;
                                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    System.Threading.Interlocked.Exchange(ref titleSyncQueued, 0);
                                    try
                                    {
                                        EpgActions.SyncChannelCurrentProgramTitles(loadedChannels, ch => _epgService.GetCurrentProgram(ch.TvgId, ch.TvgName, ch.Name));
                                        EpgLoaded?.Invoke();
                                    }
                                    catch { }
                                }));
                            });
                            System.Windows.Application.Current.Dispatcher.Invoke(async () =>
                            {
                                try { await RecordingActions.LoadRecordingsLocalGroupedAsync(loadedChannels, _epgService); } catch { }
                            });
                        }
                        catch (Exception ex) { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Playlist] 节目单加载失败: {ex.Message}"); }
                    });
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Playlist] 加载频道失败 url={url} elapsed={sw.ElapsedMilliseconds}ms: {ex.Message}");
            }
        }

        /// <summary>Plays the channel the user last watched in the playlist that just finished loading.
        /// Only a user playlist switch arms the restore, so auto-loading at startup stays silent.</summary>
        private void RestoreRememberedChannel(List<Channel> loadedChannels)
        {
            // Memory off: switching playlists must not start playback on its own.
            if (!AppSettings.Current.RememberChannelPerPlaylist) return;
            try
            {
                var key = SourceLoader.TakePendingRestoreKey(CurrentSourceUrl);
                if (string.IsNullOrWhiteSpace(key)) return;

                // Already watching that very channel (same playlist reloaded): do not reconnect it.
                if (CurrentChannel != null &&
                    string.Equals(UserDataStore.ComputeChannelKey(CurrentChannel), key, StringComparison.Ordinal)) return;

                var target = MainWindowSourceLoaderViewModel.FindChannelByKey(loadedChannels, key);
                if (target == null) return;

                LibmpvIptvClient.Diagnostics.Logger.Info($"[Channel] 恢复列表记忆频道 channel={target.Name}");
                ChannelPlaybackActions.PlayChannel(target);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Channel] 恢复列表记忆频道失败: {ex.Message}");
            }
        }

        /// <summary>
        /// Startup resume: plays the channel the user last watched in the auto-loaded playlist. Called
        /// by the startup manager only after the window is shown and the list is ready, so a launch
        /// never starts playback on the critical path (the #51/#46 hang). No-op when something already
        /// plays (the user picked a channel first) or when the playlist memory is off.
        /// </summary>
        public void TryResumeLastChannel()
        {
            try
            {
                if (!AppSettings.Current.AutoLoadLastSource) return;
                if (!AppSettings.Current.RememberChannelPerPlaylist) return;
                if (PlayerEngine == null || CurrentChannel != null) return;
                if (string.IsNullOrWhiteSpace(CurrentSourceUrl) || Channels == null || Channels.Count == 0) return;

                var key = AppSettings.Current.SavedSources?
                    .FirstOrDefault(s => string.Equals(s.Url, CurrentSourceUrl, StringComparison.OrdinalIgnoreCase))?
                    .LastChannelKey;
                if (string.IsNullOrWhiteSpace(key)) return;

                var target = MainWindowSourceLoaderViewModel.FindChannelByKey(Channels, key);
                if (target == null) return;

                LibmpvIptvClient.Diagnostics.Logger.Info($"[Channel] 启动恢复上次频道 channel={target.Name}");
                ChannelPlaybackActions.PlayChannel(target);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Channel] 启动恢复上次频道失败: {ex.Message}");
            }
        }

        public async System.Threading.Tasks.Task ForceRefreshChannels(string url)
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Playlist] 强制刷新频道列表 url={url}");
            // Do not rely on deleting the cache file: deletion is best-effort and may fail while
            // the old cache remains readable. Bypass cache reads explicitly and overwrite the cache
            // only after a successful download so a failed refresh keeps the last good playlist.
            await LoadChannels(url, forceRefresh: true);
        }

        public void LoadSingleStream(string url)
        {
            CurrentSourceUrl = null;
            Channels.Clear();
            var streamLabel = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Stream_Network", "网络流");
            Channels = SourceLoader.LoadSingleStream(url, streamLabel);
            
            ChannelListActions.ComputeGlobalIndices(Channels);
            
            ApplyChannelFilter();
            
            if (Channels.Count > 0)
            {
                ChannelPlaybackActions.PlayChannel(Channels[0], null);
            }
        }

        private IReadOnlyList<LibmpvIptvClient.Services.RecordingGroup> _recordingGroups = new List<LibmpvIptvClient.Services.RecordingGroup>();
        public IReadOnlyList<LibmpvIptvClient.Services.RecordingGroup> RecordingGroups
        {
            get => _recordingGroups;
            set => SetProperty(ref _recordingGroups, value);
        }

        private IReadOnlyList<LibmpvIptvClient.Services.RecordingEntry> _filteredRecordings = new List<LibmpvIptvClient.Services.RecordingEntry>();
        public IReadOnlyList<LibmpvIptvClient.Services.RecordingEntry> FilteredRecordings
        {
            get => _filteredRecordings;
            set => SetProperty(ref _filteredRecordings, value);
        }

        private bool _isDrawerCollapsed = true;
        public bool IsDrawerCollapsed
        {
            get => _isDrawerCollapsed;
            set
            {
                if (SetProperty(ref _isDrawerCollapsed, value))
                {
                    OnPropertyChanged(nameof(DrawerGridLength));
                }
            }
        }

        private bool _isMinimalMode;
        public bool IsMinimalMode
        {
            get => _isMinimalMode;
            set => SetProperty(ref _isMinimalMode, value);
        }

        private double _drawerWidth = 380;
        public double DrawerWidth
        {
            get => _drawerWidth;
            set
            {
                if (SetProperty(ref _drawerWidth, value))
                {
                    OnPropertyChanged(nameof(DrawerGridLength));
                }
            }
        }

        public GridLength DrawerGridLength
        {
            get
            {
                // Minimal/fullscreen modes hide the panel columns entirely; the VOD drawer must not keep
                // the column reserved there even while its own flag is still set.
                if (IsMinimalMode || WindowStateActions.IsFullscreen) return new GridLength(0);
                return (IsDrawerCollapsed && !VodDock.DrawerVisible)
                    ? new GridLength(0)
                    : new GridLength(DrawerWidth > 0 ? DrawerWidth : 380);
            }
        }

        private string _playbackStatusText = "";
        public string PlaybackStatusText
        {
            get => _playbackStatusText;
            set => SetProperty(ref _playbackStatusText, value);
        }

        private PlaybackMode _playbackMode = PlaybackMode.Stopped;
        public PlaybackMode PlaybackMode
        {
            get => _playbackMode;
            set
            {
                if (SetProperty(ref _playbackMode, value))
                    RefreshArchiveAvailableHint();
            }
        }

        private string _archiveAvailableHint = "";
        /// <summary>Opt-in S2-09 display: catch-up window start shown beside the playback meter.</summary>
        public string ArchiveAvailableHint => _archiveAvailableHint;
        public bool HasArchiveAvailableHint => _archiveAvailableHint.Length > 0;

        internal void RefreshArchiveAvailableHint()
        {
            var next = "";
            try
            {
                if (AppSettings.Current.Optimizations?.EnableArchiveWindowGuard == true
                    && (PlaybackMode == PlaybackMode.Replay || PlaybackMode == PlaybackMode.Timeshift))
                {
                    var configuredHours = PlaybackMode == PlaybackMode.Timeshift
                        ? AppSettings.Current.Timeshift?.DurationHours ?? 6
                        : AppSettings.Current.Replay?.DurationHours ?? 72;
                    var hours = Services.ArchiveWindowMemory.GetEffectiveHours(
                        UserDataStore, CurrentChannel, configuredHours, DateTime.UtcNow);
                    if (hours > 0)
                    {
                        var start = Services.ArchiveAvailableHint.WindowStart(
                            DateTime.Now, Math.Max(1, (int)Math.Floor(hours)));
                        var template = LibmpvIptvClient.Helpers.ResxLocalizer.Get(
                            "UI_Replay_AvailableUntil", "可回看至 {0:MM-dd HH:mm}");
                        next = Services.ArchiveAvailableHint.Build(start, template);
                    }
                }
            }
            catch { next = ""; }
            if (string.Equals(_archiveAvailableHint, next, StringComparison.Ordinal)) return;
            _archiveAvailableHint = next;
            OnPropertyChanged(nameof(ArchiveAvailableHint));
            OnPropertyChanged(nameof(HasArchiveAvailableHint));
        }

        private PlaybackWindowForm _playbackWindowForm = PlaybackWindowForm.Window;
        public PlaybackWindowForm PlaybackWindowForm
        {
            get => _playbackWindowForm;
            set => SetProperty(ref _playbackWindowForm, value);
        }

        private DateTime? _playbackFocusTime;
        public DateTime? PlaybackFocusTime
        {
            get => _playbackFocusTime;
            set => SetProperty(ref _playbackFocusTime, value);
        }

        /// <summary>
        /// End of the archive window that <see cref="PlaybackFocusTime"/> starts. It is the programme end
        /// when the replay request came from the EPG, and otherwise (RTSP/PLTV channels without EPG, or a
        /// timeshift drag) the window end that was actually requested. The progress bar uses it as a
        /// fallback range so such a stream stays draggable even when mpv reports no duration.
        /// </summary>
        public DateTime? ArchiveWindowEnd { get; set; }
        /// <summary>Start instant requested by the current archive load; used to learn window depth on failure.</summary>
        public DateTime? ArchiveRequestedStart { get; set; }

        /// <summary>
        /// Wall-clock interval the archive meter covers: the playing programme when there is one, else the
        /// window of the last catchup request.
        /// </summary>
        public bool TryGetArchiveInterval(out DateTime start, out DateTime end)
        {
            start = default;
            end = default;
            if (CurrentPlayingProgram != null && CurrentPlayingProgram.End > CurrentPlayingProgram.Start)
            {
                start = CurrentPlayingProgram.Start;
                end = CurrentPlayingProgram.End;
                return true;
            }
            if (ArchiveAnchor.HasValue && ArchiveWindowEnd.HasValue && ArchiveWindowEnd.Value > ArchiveAnchor.Value)
            {
                start = ArchiveAnchor.Value;
                end = ArchiveWindowEnd.Value;
                return true;
            }
            return false;
        }

        private System.Windows.Media.Brush _playbackStatusBrush = System.Windows.Media.Brushes.White;
        public System.Windows.Media.Brush PlaybackStatusBrush
        {
            get => _playbackStatusBrush;
            set => SetProperty(ref _playbackStatusBrush, value);
        }

        private string _currentAspect = "default";
        public string CurrentAspect
        {
            get => _currentAspect;
            set
            {
                if (!SetProperty(ref _currentAspect, value)) return;
                // Picture ratio is a per-channel preference: remember the pick so reopening that
                // channel (or the app) restores it instead of falling back to the default. The same
                // pick is stored as a global fallback too: channel keys change between sessions
                // (playlist urls with tokens) and the app opens without a playing channel, so the
                // per-channel entry alone would silently lose the choice (issue #55).
                try
                {
                    var channel = CurrentChannel;
                    if (_userDataStore != null)
                    {
                        if (channel != null)
                        {
                            _userDataStore.SetAspectRatio(UserDataStore.ComputeChannelKey(channel), value);
                        }
                        _userDataStore.SetGlobalAspectRatio(value);
                    }
                }
                catch { }
            }
        }

        private string _currentUrl = "";
        public string CurrentUrl
        {
            get => _currentUrl;
            set => SetProperty(ref _currentUrl, value);
        }

        // Current M3U source URL (runtime only, not persisted). Used to key per-source group order.
        public string? CurrentSourceUrl { get; set; }

        private bool _isSeeking;
        public bool IsSeeking
        {
            get => _isSeeking;
            set => SetProperty(ref _isSeeking, value);
        }

        private List<DateTime> _availableDates = new List<DateTime>();
        public List<DateTime> AvailableDates
        {
            get => _availableDates;
            set => SetProperty(ref _availableDates, value);
        }

        private DateTime _currentEpgDate = DateTime.Today;
        public DateTime CurrentEpgDate
        {
            get => _currentEpgDate;
            set => SetProperty(ref _currentEpgDate, value);
        }

        private string _elapsedTimeText = "00:00";
        public string ElapsedTimeText
        {
            get => _elapsedTimeText;
            set => SetProperty(ref _elapsedTimeText, value);
        }

        private string _durationText = "00:00";
        public string DurationText
        {
            get => _durationText;
            set => SetProperty(ref _durationText, value);
        }

        private string _speedText = "1.0x";
        public string SpeedText
        {
            get => _speedText;
            set => SetProperty(ref _speedText, value);
        }

        private bool _isSpeedEnabled = false;
        public bool IsSpeedEnabled
        {
            get => _isSpeedEnabled;
            set => SetProperty(ref _isSpeedEnabled, value);
        }

        private double _seekValue;
        public double SeekValue
        {
            get => _seekValue;
            set => SetProperty(ref _seekValue, value);
        }

        private double _seekMaximum = 100;
        public double SeekMaximum
        {
            get => _seekMaximum;
            set => SetProperty(ref _seekMaximum, value);
        }

        private LibmpvIptvClient.Services.RecordingEntry? _currentRecordingPlaying;
        public LibmpvIptvClient.Services.RecordingEntry? CurrentRecordingPlaying
        {
            get => _currentRecordingPlaying;
            set
            {
                if (value != _currentRecordingPlaying)
                {
                    if (_currentRecordingPlaying != null) _currentRecordingPlaying.IsPlaying = false;
                    SetProperty(ref _currentRecordingPlaying, value);
                    if (value != null) value.IsPlaying = true;
                }
            }
        }

        public void ClearRecordingPlayingIndicator()
        {
            CurrentRecordingPlaying = null;
        }

        // ----- Unified playback information (title bar centre + video top overlay) -----

        private string _playbackInfoModeText = "";
        public string PlaybackInfoModeText
        {
            get => _playbackInfoModeText;
            private set => SetProperty(ref _playbackInfoModeText, value);
        }

        private System.Windows.Media.Brush _playbackInfoModeBrush = System.Windows.Media.Brushes.Gray;
        public System.Windows.Media.Brush PlaybackInfoModeBrush
        {
            get => _playbackInfoModeBrush;
            private set => SetProperty(ref _playbackInfoModeBrush, value);
        }

        private string _playbackInfoTitle = "";
        public string PlaybackInfoTitle
        {
            get => _playbackInfoTitle;
            private set => SetProperty(ref _playbackInfoTitle, value);
        }

        private string _playbackInfoSubtitle = "";
        public string PlaybackInfoSubtitle
        {
            get => _playbackInfoSubtitle;
            private set => SetProperty(ref _playbackInfoSubtitle, value);
        }

        private string _playbackInfoSource = "";
        public string PlaybackInfoSource
        {
            get => _playbackInfoSource;
            private set => SetProperty(ref _playbackInfoSource, value);
        }

        public bool PlaybackInfoVisible =>
            PlaybackMode != PlaybackMode.Stopped && !string.IsNullOrWhiteSpace(PlaybackInfoTitle);

        /// <summary>
        /// Domain tag matching the playback that is actually on screen, so buffering/recovery logs are
        /// grouped under the same module the user picked (Live/Replay/Timeshift/Vod) instead of a
        /// generic [Playback].
        /// </summary>
        public string PlaybackLogTag() => PlaybackMode switch
        {
            PlaybackMode.Live => "[Live]",
            PlaybackMode.Vod => "[Vod]",
            PlaybackMode.Replay => "[Replay]",
            PlaybackMode.Timeshift => "[Timeshift]",
            PlaybackMode.RecordingPlayback => "[Recording]",
            _ => "[Playback]"
        };

        /// <summary>
        /// Identity fields for playback logs. VOD and recordings never name a stale live channel:
        /// VOD logs title/episode/site, live/archive logs channel (plus programme for replay/timeshift).
        /// </summary>
        public string PlaybackLogSubject()
        {
            switch (PlaybackMode)
            {
                case PlaybackMode.Vod:
                {
                    var title = VodDock.NowTitle;
                    if (string.IsNullOrWhiteSpace(title)) title = PlaybackInfoTitle;
                    var site = VodDock.NowSourceName;
                    var episode = VodDock.NowPlayingEpisode;
                    return string.IsNullOrWhiteSpace(site)
                        ? $"title={title} episode={episode}"
                        : $"title={title} episode={episode} site={site}";
                }
                case PlaybackMode.RecordingPlayback:
                    return $"recording={CurrentRecordingPlaying?.Title ?? ""}";
                case PlaybackMode.LocalFile:
                    return $"file={System.IO.Path.GetFileName(CurrentUrl ?? "")}";
                default:
                {
                    var chName = ResolvePlaybackChannel()?.Name ?? CurrentChannel?.Name ?? "";
                    var program = CurrentPlayingProgram?.Title ?? "";
                    var includeProgram = PlaybackMode == PlaybackMode.Replay || PlaybackMode == PlaybackMode.Timeshift;
                    return includeProgram && !string.IsNullOrWhiteSpace(program)
                        ? $"channel={chName} program={program}"
                        : $"channel={chName}";
                }
            }
        }

        // Tab-toggled PotPlayer-style media info panel over the video area.
        private bool _mediaInfoPanelVisible;
        public bool MediaInfoPanelVisible
        {
            get => _mediaInfoPanelVisible;
            private set => SetProperty(ref _mediaInfoPanelVisible, value);
        }

        public void ToggleMediaInfoPanel()
        {
            MediaInfoPanelVisible = !MediaInfoPanelVisible;
            if (MediaInfoPanelVisible)
            {
                try
                {
                    RefreshPlaybackInfo();
                    MediaInfo.RefreshDetails(_playerEngine);
                }
                catch { }
            }
        }

        /// <summary>Rebuilds the shared info model used by the title bar and the video overlay.</summary>
        public void RefreshPlaybackInfo()
        {
            var wasVisible = PlaybackInfoVisible;
            if (PlaybackMode == PlaybackMode.Stopped)
            {
                PlaybackInfoModeText = "";
                PlaybackInfoTitle = "";
                PlaybackInfoSubtitle = "";
                PlaybackInfoSource = "";
                if (wasVisible != PlaybackInfoVisible)
                    OnPropertyChanged(nameof(PlaybackInfoVisible));
                return;
            }

            var mode = PlaybackMode;
            PlaybackInfoModeText = ResolvePlaybackStatusText(mode);
            // The title bar is the visual reference for every desktop playback-status surface.
            PlaybackInfoModeBrush = ResolvePlaybackStatusBrush(ResolvePlaybackStatusBrushKind(mode));

            string title = "";
            string subtitle = "";
            string source = "";
            switch (mode)
            {
                case PlaybackMode.Vod:
                    title = VodDock.NowTitle;
                    subtitle = VodDock.NowPlayingEpisode > 0
                        ? string.Format(LibmpvIptvClient.Helpers.ResxLocalizer.Get("PlaybackInfo_EpisodeFormat", "第 {0} 集"), VodDock.NowPlayingEpisode)
                        : "";
                    source = VodDock.NowSourceName;
                    break;
                case PlaybackMode.Timeshift:
                    var shiftChannel = ResolvePlaybackChannel();
                    title = shiftChannel?.Name ?? "";
                    var delay = Math.Max(0, (DateTime.Now - TimeshiftStart.AddSeconds(CurrentTimePos)).TotalSeconds);
                    var delayText = string.Format(LibmpvIptvClient.Helpers.ResxLocalizer.Get("PlaybackInfo_TimeshiftDelay", "延迟 {0}"), FormatTime(Math.Floor(delay)));
                    subtitle = string.IsNullOrWhiteSpace(CurrentPlayingProgram?.Title)
                        ? delayText
                        : $"{CurrentPlayingProgram!.Title} · {delayText}";
                    source = shiftChannel?.Tag?.Name ?? "";
                    break;
                case PlaybackMode.Replay:
                    var replayChannel = ResolvePlaybackChannel();
                    title = replayChannel?.Name ?? "";
                    var prog = CurrentPlayingProgram;
                    var range = prog != null ? $"{prog.Start:HH:mm}–{prog.End:HH:mm}" : "";
                    subtitle = string.IsNullOrWhiteSpace(prog?.Title)
                        ? range
                        : string.IsNullOrEmpty(range) ? prog!.Title : $"{prog!.Title} · {range}";
                    source = replayChannel?.Tag?.Name ?? "";
                    break;
                case PlaybackMode.RecordingPlayback:
                    title = CurrentRecordingPlaying?.Title ?? "";
                    subtitle = "";
                    source = CurrentRecordingPlaying?.SourceLabel ?? "";
                    break;
                case PlaybackMode.LocalFile:
                    title = CurrentPlayingProgram?.Title ?? System.IO.Path.GetFileName(CurrentUrl ?? "");
                    subtitle = CurrentPlayingProgram?.Title ?? "";
                    source = "";
                    break;
                case PlaybackMode.Live:
                    var liveChannel = ResolvePlaybackChannel();
                    title = liveChannel?.Name ?? "";
                    subtitle = ResolveLiveProgramTitle(liveChannel);
                    source = liveChannel?.Tag?.Name ?? "";
                    break;
                default:
                    var fallbackChannel = ResolvePlaybackChannel();
                    title = fallbackChannel?.Name ?? "";
                    subtitle = CurrentPlayingProgram?.Title ?? "";
                    source = fallbackChannel?.Tag?.Name ?? "";
                    break;
            }

            PlaybackInfoTitle = title ?? "";
            PlaybackInfoSubtitle = subtitle ?? "";
            PlaybackInfoSource = string.IsNullOrWhiteSpace(source)
                ? ""
                : string.Format(LibmpvIptvClient.Helpers.ResxLocalizer.Get("PlaybackInfo_SourceFormat", "源：{0}"), source);
            // Called on every playback tick: only notify when availability actually flips, so
            // the overlay timer is not restarted and the title bar is not re-evaluated needlessly.
            if (wasVisible != PlaybackInfoVisible)
                OnPropertyChanged(nameof(PlaybackInfoVisible));
        }

        // ------------------------------------------------------------------------------------------------
        // Playback stall notices
        // ------------------------------------------------------------------------------------------------

        /// <summary>Whether the video area is covered by a playback notice (buffering, offline, ...).</summary>
        private bool _playbackNoticeVisible;
        public bool PlaybackNoticeVisible
        {
            get => _playbackNoticeVisible;
            private set => SetProperty(ref _playbackNoticeVisible, value);
        }

        private string _playbackNoticeTitle = "";
        public string PlaybackNoticeTitle
        {
            get => _playbackNoticeTitle;
            private set => SetProperty(ref _playbackNoticeTitle, value);
        }

        private string _playbackNoticeMessage = "";
        public string PlaybackNoticeMessage
        {
            get => _playbackNoticeMessage;
            private set => SetProperty(ref _playbackNoticeMessage, value);
        }

        /// <summary>Buffering percentage (0-100) shown on the notice progress bar; 0 when unavailable.</summary>
        private double _playbackNoticeProgress;
        public double PlaybackNoticeProgress
        {
            get => _playbackNoticeProgress;
            private set => SetProperty(ref _playbackNoticeProgress, value);
        }

        /// <summary>True when no real buffering percentage is known and the bar should animate.</summary>
        private bool _playbackNoticeProgressIndeterminate = true;
        public bool PlaybackNoticeProgressIndeterminate
        {
            get => _playbackNoticeProgressIndeterminate;
            private set => SetProperty(ref _playbackNoticeProgressIndeterminate, value);
        }

        /// <summary>Live transfer detail (speed, buffered seconds) shown under the notice message.</summary>
        private string _playbackNoticeDetail = "";
        public string PlaybackNoticeDetail
        {
            get => _playbackNoticeDetail;
            private set => SetProperty(ref _playbackNoticeDetail, value);
        }

        /// <summary>Reloads the current stream after a stall or upstream failure.</summary>
        public RelayCommand RetryPlaybackCommand { get; }

        /// <summary>Identifies the notice currently shown; <see cref="PlaybackNoticeKind.None"/> when hidden.</summary>
        public PlaybackNoticeKind PlaybackNoticeKind => _playbackNoticeKind;

        private void ShowPlaybackNotice(PlaybackNoticeKind kind, string title, string message,
            double? progress = null, string? detail = null)
        {
            var nextProgress = progress ?? 0;
            var nextIndeterminate = !progress.HasValue;
            var nextDetail = detail ?? "";
            if (_playbackNoticeKind == kind && PlaybackNoticeVisible
                && PlaybackNoticeTitle == title && PlaybackNoticeMessage == message
                && Math.Abs(_playbackNoticeProgress - nextProgress) < 0.5
                && _playbackNoticeProgressIndeterminate == nextIndeterminate
                && _playbackNoticeDetail == nextDetail)
                return;
            var kindChanged = _playbackNoticeKind != kind;
            _playbackNoticeKind = kind;
            PlaybackNoticeTitle = title;
            PlaybackNoticeMessage = message;
            PlaybackNoticeProgress = nextProgress;
            PlaybackNoticeProgressIndeterminate = nextIndeterminate;
            PlaybackNoticeDetail = nextDetail;
            PlaybackNoticeVisible = true;
            if (kindChanged) OnPropertyChanged(nameof(PlaybackNoticeKind));
        }

        private void HidePlaybackNotice()
        {
            var kindChanged = _playbackNoticeKind != PlaybackNoticeKind.None;
            _playbackNoticeKind = PlaybackNoticeKind.None;
            PlaybackNoticeVisible = false;
            PlaybackNoticeTitle = "";
            PlaybackNoticeMessage = "";
            PlaybackNoticeProgress = 0;
            PlaybackNoticeProgressIndeterminate = true;
            PlaybackNoticeDetail = "";
            if (kindChanged) OnPropertyChanged(nameof(PlaybackNoticeKind));
        }

        /// <summary>
        /// Duration (in seconds) during initial VOD startup before the calm "Loading" wording
        /// escalates to the generic "network slow / upstream interrupted" buffering message.
        /// </summary>
        internal const double VodCalmLoadingGraceSeconds = 3.5;

        /// <summary>
        /// Shows the VOD loading/buffering page immediately after "播放" is pressed instead of waiting
        /// for the generic stall grace. It reuses the playback notice so it carries the VOD poster
        /// collage; the stall watchdog keeps updating its progress and transfer rate.
        /// </summary>
        public void BeginVodBufferingNotice()
        {
            _vodStartupBuffering = true;
            ShowVodLoadingNotice();
        }

        private void ShowVodLoadingNotice(double? progress = null, string? detail = null)
        {
            ShowPlaybackNotice(
                PlaybackNoticeKind.Buffering,
                NoticeText("PlaybackNotice_VodLoading_Title", "正在加载"),
                NoticeText("PlaybackNotice_VodLoading_Message", "正在连接点播源，请稍候…"),
                progress,
                detail);
        }

        /// <summary>Drops the VOD loading page once the first frame arrived or the session ended.</summary>
        public void EndVodBufferingNotice()
        {
            if (!_vodStartupBuffering) return;
            _vodStartupBuffering = false;
            if (_playbackNoticeKind == PlaybackNoticeKind.Buffering)
                HidePlaybackNotice();
        }

        /// <summary>Formats a transfer rate for the buffering notice, e.g. "1.2 MB/s".</summary>
        internal static string FormatTransferRate(double bytesPerSecond)
        {
            if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond < 0)
                bytesPerSecond = 0;
            if (bytesPerSecond >= 1024 * 1024)
                return (bytesPerSecond / (1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB/s";
            if (bytesPerSecond >= 1024)
                return (bytesPerSecond / 1024).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " KB/s";
            return bytesPerSecond.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " B/s";
        }

        /// <summary>Builds the per-tick detail line (percentage, speed, buffered duration) for buffering notices.</summary>
        internal static string BuildBufferingDetail(PlaybackStallObservation observation)
        {
            var parts = new System.Collections.Generic.List<string>(3);
            if (observation.BufferingPercent.HasValue)
            {
                parts.Add(string.Format(
                    NoticeText("PlaybackNotice_ProgressFormat", "缓冲 {0}%"),
                    (int)Math.Round(observation.BufferingPercent.Value)));
            }
            if (observation.InputRateBytesPerSec.HasValue)
            {
                parts.Add(string.Format(
                    NoticeText("PlaybackNotice_RateFormat", "网速 {0}"),
                    FormatTransferRate(observation.InputRateBytesPerSec.Value)));
            }
            if (observation.CacheDurationSeconds.HasValue)
            {
                parts.Add(string.Format(
                    NoticeText("PlaybackNotice_BufferedFormat", "已缓冲 {0} 秒"),
                    observation.CacheDurationSeconds.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));
            }
            return string.Join(" · ", parts);
        }

        private void ShowBufferingNotice(PlaybackStallObservation observation)
        {
            if (_vodStartupBuffering && !observation.DataFlowing && observation.StalledSeconds < VodCalmLoadingGraceSeconds)
            {
                ShowVodLoadingNotice(observation.BufferingPercent, BuildBufferingDetail(observation));
                return;
            }
            var messageKey = observation.DataFlowing ? "PlaybackNotice_Buffering_Slow_Message" : "PlaybackNotice_Buffering_Message";
            var fallback = observation.DataFlowing
                ? "正在以较慢的速度接收数据，请稍候…"
                : "网络较慢或上游数据暂时中断，正在等待更多数据…";
            ShowPlaybackNotice(
                PlaybackNoticeKind.Buffering,
                NoticeText("PlaybackNotice_Buffering_Title", "正在缓冲"),
                NoticeText(messageKey, fallback),
                observation.BufferingPercent,
                BuildBufferingDetail(observation));
        }

        private static string NoticeText(string key, string fallback)
            => LibmpvIptvClient.Helpers.ResxLocalizer.Get(key, fallback);

        private static bool IsStallNotice(PlaybackNoticeKind kind)
            => kind != PlaybackNoticeKind.None;

        private string NoticeChannelName()
            => CurrentChannel?.Name ?? ResolvePlaybackChannel()?.Name ?? "";

        /// <summary>
        /// Feeds one playback tick into the stall watchdog and updates the video-area notice. A frozen
        /// position becomes "buffering" after a short grace period; a long stall additionally asks the
        /// host to probe the upstream endpoint so the user learns whether the network or the source failed.
        /// </summary>
        private void ObservePlaybackHealth(double? timePos) => ObservePlaybackHealth(timePos, DateTime.UtcNow);

        /// <summary>Clock-injectable overload used by tests to drive stalls deterministically.</summary>
        internal void ObservePlaybackHealth(double? timePos, DateTime nowUtc)
        {
            var engine = _playerEngine;
            if (engine == null) return;
            if (PlaybackMode == PlaybackMode.Stopped)
            {
                _vodStartupBuffering = false;
                _playbackStallWatchdog.Reset();
                _lastStallState = PlaybackStallState.Healthy;
                ResetLiveReconnectState();
                return;
            }
            if (PlaybackMode != PlaybackMode.Vod) _vodStartupBuffering = false;
            if (IsSeeking)
            {
                // Seeking legitimately freezes the reported position; do not treat it as a stall
                // and drop any stall notice left over from before the seek.
                _playbackStallWatchdog.Reset();
                if (_lastStallState != PlaybackStallState.Healthy || IsStallNotice(_playbackNoticeKind))
                {
                    HidePlaybackNotice();
                }
                _lastStallState = PlaybackStallState.Healthy;
                _upstreamProbeInFlight = false;
                ResetLiveReconnectState();
                return;
            }

            var signals = PlaybackStallWatchdog.Capture(engine, timePos, IsPaused);
            var now = nowUtc;

            // While a live reconnect is waiting or exhausted, the reconnect controller owns the
            // notice and the reload cadence; the generic stall path must not overwrite it.
            if (PlaybackMode == PlaybackMode.Live && (_liveReconnect.IsActive || _liveReconnect.IsExhausted))
            {
                if (IsPaused || signals.UserPaused)
                {
                    CancelLiveReconnect("paused");
                    HidePlaybackNotice();
                    return;
                }
                DriveLiveReconnect(timePos, signals, now);
                return;
            }

            // mpv's playlist prefetch (FCC/multicast neighbours) may auto-advance into a neighbour
            // channel when the active stream ends with an error/EOF. That must never look like a
            // successful channel change: stop the neighbour immediately, keep the original channel
            // and enter the bounded reconnect wait for it.
            if (PlaybackMode == PlaybackMode.Live && !IsPaused && !signals.UserPaused && !_issuingReconnectReload)
            {
                bool playingNeighbor = false;
                try { playingNeighbor = engine.IsPlayingPrefetchedNeighbor(); } catch { }
                if (playingNeighbor)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn(
                        $"[Live] 检测到 mpv 自动前进到预取邻台，已停止并保持原频道重连 channel={NoticeChannelName()} action=reconnect reason=neighbor_autoadvance");
                    try { engine.Stop(); } catch { }
                    BeginLiveReconnect(timePos, signals with { EofReached = true }, PlaybackStallState.Unresponsive, now);
                    return;
                }
            }

            var observation = _playbackStallWatchdog.Observe(now, signals);
            var state = observation.State;
            var channel = NoticeChannelName();
            var stallTag = PlaybackLogTag();
            var subject = PlaybackLogSubject();

            // Live signal loss: mpv reached EOF (the backend closed the stream) or the watchdog saw
            // no bytes for a sustained period. Keep the current channel and start the bounded wait.
            if (PlaybackMode == PlaybackMode.Live && !IsPaused && !signals.UserPaused
                && !string.IsNullOrWhiteSpace(CurrentUrl)
                && (signals.EofReached || state == PlaybackStallState.Unresponsive))
            {
                BeginLiveReconnect(timePos, signals, state, now);
                return;
            }
            if (state == PlaybackStallState.Healthy)
            {
                var keepVodLoadingPage = _vodStartupBuffering
                    && PlaybackMode == PlaybackMode.Vod
                    && _playbackNoticeKind == PlaybackNoticeKind.Buffering;
                if (!keepVodLoadingPage
                    && (_lastStallState != PlaybackStallState.Healthy || IsStallNotice(_playbackNoticeKind)))
                {
                    if (!signals.UserPaused)
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Info(
                            $"{stallTag} 播放已恢复 {subject} mode={PlaybackMode}");
                    }
                    HidePlaybackNotice();
                }
                _lastStallState = PlaybackStallState.Healthy;
                _upstreamProbeInFlight = false;
                return;
            }

            if (state == PlaybackStallState.Buffering)
            {
                if (_lastStallState != PlaybackStallState.Buffering)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info(
                        $"{stallTag} 检测到缓冲 {subject} mode={PlaybackMode} stalled={observation.StalledSeconds:0.0}s dataFlowing={observation.DataFlowing} rate={FormatTransferRate(observation.InputRateBytesPerSec ?? 0)}");
                }
                _lastStallState = state;
                ShowBufferingNotice(observation);
                return;
            }

            // Unresponsive: no bytes arrived for a sustained period and the startup grace passed.
            if (_lastStallState != PlaybackStallState.Unresponsive)
            {
                RecordLivePlaybackFailure("steady_stall", steady: true);
                var rawUrl = CurrentUrl ?? "";
                Services.UpstreamReachabilityProbe.TryGetEndpoint(rawUrl, out var host, out var port, out _);
                var endpoint = port > 0 ? $"{host}:{port}" : host;
                LibmpvIptvClient.Diagnostics.Logger.Warn(
                    $"{stallTag} 上游长时间无数据 {subject} mode={PlaybackMode} stalled={observation.StalledSeconds:0.0}s endpoint={endpoint} url={CurrentUrl} probing=true");
            }
            _lastStallState = state;

            // A probe that never reports back (handler fault) must not block later probes forever.
            if (_upstreamProbeInFlight && (now - _probeStartedUtc).TotalSeconds >= 8)
            {
                _upstreamProbeInFlight = false;
                LibmpvIptvClient.Diagnostics.Logger.Warn(
                    $"[Probe] 上游探测超时未回传 {subject} mode={PlaybackMode} timeout=8s");
            }

            // Once a probe explained the stall (offline / source silent / inconclusive), keep that
            // explanation visible between probe cycles instead of falling back to the generic wording.
            var hasProbeOutcome = _playbackNoticeKind == PlaybackNoticeKind.UpstreamOffline
                || _playbackNoticeKind == PlaybackNoticeKind.SourceSilent
                || _playbackNoticeKind == PlaybackNoticeKind.ProbeInconclusive;
            if (_upstreamProbeInFlight || !observation.ShouldProbe)
            {
                if (!hasProbeOutcome)
                {
                    ShowPlaybackNotice(
                        PlaybackNoticeKind.Unresponsive,
                        NoticeText("PlaybackNotice_Unresponsive_Title", "上游无响应"),
                        NoticeText("PlaybackNotice_Unresponsive_Message", "长时间没有收到音视频数据，正在检测网络连接…"),
                        observation.BufferingPercent,
                        BuildBufferingDetail(observation));
                }
                return;
            }

            var handler = PlaybackStallProbeRequested;
            if (handler == null)
            {
                // Headless hosts (tests, scripts) have no probe runner: still tell the truth.
                ShowProbeFallbackNotice();
                return;
            }

            _upstreamProbeInFlight = true;
            _probeStartedUtc = now;
            if (!hasProbeOutcome)
            {
                ShowPlaybackNotice(
                    PlaybackNoticeKind.Unresponsive,
                    NoticeText("PlaybackNotice_Unresponsive_Title", "上游无响应"),
                    NoticeText("PlaybackNotice_Unresponsive_Message", "长时间没有收到音视频数据，正在检测网络连接…"),
                    observation.BufferingPercent,
                    BuildBufferingDetail(observation));
            }
            try
            {
                handler(new PlaybackStallProbeRequest(
                    _playbackGeneration,
                    CurrentUrl ?? "",
                    channel,
                    PlaybackMode.ToString()));
            }
            catch (Exception ex)
            {
                _upstreamProbeInFlight = false;
                LibmpvIptvClient.Diagnostics.Logger.Warn(
                    $"[Probe] 发起上游探测失败 {subject}: {ex.GetType().Name}");
                ShowProbeFallbackNotice();
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Live reconnect wait (bounded retry while keeping the current channel)
        // ------------------------------------------------------------------------------------------------

        private void BeginLiveReconnect(double? timePos, PlaybackStreamSignals signals, PlaybackStallState state, DateTime nowUtc)
        {
            var waitSeconds = AppSettings.Current?.LiveReconnectWaitSec ?? LiveReconnectController.DefaultWaitSeconds;
            _liveReconnect.Start(nowUtc, waitSeconds);
            _reconnectStartPos = timePos ?? 0;
            _reconnectProbeSawReachable = false;
            ChannelPlaybackActions.SuppressAutoDegrade = true;

            var reason = signals.EofReached ? "stream_eof" : "steady_stall";
            if (state == PlaybackStallState.Unresponsive || signals.EofReached)
                RecordLivePlaybackFailure(reason, steady: true);

            Services.UpstreamReachabilityProbe.TryGetEndpoint(CurrentUrl, out var host, out var port, out _);
            var endpoint = port > 0 ? $"{host}:{port}" : host;
            LibmpvIptvClient.Diagnostics.Logger.Warn(
                $"[Live] 直播信号中断，保持频道并等待恢复 channel={NoticeChannelName()} reason={reason} wait={_liveReconnect.WaitSeconds}s endpoint={endpoint} url={CurrentUrl} attempt=0");

            _lastStallState = PlaybackStallState.Healthy;
            ShowReconnectNotice(nowUtc);
            // Probe right away: a backend that restarts quickly is detected without waiting for backoff.
            TryRequestReconnectProbe(nowUtc);
        }

        private void DriveLiveReconnect(double? timePos, PlaybackStreamSignals signals, DateTime nowUtc)
        {
            if (_liveReconnect.IsExhausted)
            {
                ShowReconnectExhaustedNotice();
                return;
            }

            var eof = signals.EofReached || signals.IdleActive;

            if (_liveReconnect.Phase == LiveReconnectPhase.Attempting)
            {
                var pos = timePos ?? 0;
                var elapsed = (nowUtc - _liveReconnect.LastAttemptUtc).TotalSeconds;
                // Recovery condition: the freshly loaded stream is actually playing (not EOF, not
                // waiting for cache, position advancing past the start) rather than merely connected.
                // The position must also differ from the pre-reload value so a stale old position
                // lingering on the first tick after loadfile cannot be mistaken for recovery.
                var positionChanged = Math.Abs(pos - _reconnectAttemptBaselinePos) > 0.05;
                if (!eof && !signals.PausedForCache && pos > 0.1 && positionChanged && elapsed >= 0.25)
                {
                    CompleteLiveReconnect(nowUtc);
                    return;
                }

                if (eof || nowUtc >= _liveReconnect.AttemptDeadlineUtc)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn(
                        $"[Live] 直播重连尝试未恢复 channel={NoticeChannelName()} attempt={_liveReconnect.Attempts} elapsed={_liveReconnect.ElapsedSeconds(nowUtc):0.#}s");
                    _liveReconnect.MarkAttemptFailed(nowUtc);
                    if (_liveReconnect.IsExhausted)
                    {
                        ExhaustLiveReconnect(nowUtc);
                        return;
                    }
                    ShowReconnectNotice(nowUtc);
                    return;
                }

                ShowReconnectNotice(nowUtc);
                return;
            }

            // The old stream recovered on its own before a reload was needed.
            if (!eof && timePos.HasValue && timePos.Value > _reconnectStartPos + 0.05)
            {
                CompleteLiveReconnect(nowUtc);
                return;
            }

            if (_reconnectProbeSawReachable)
            {
                _reconnectProbeSawReachable = false;
                _liveReconnect.RequestImmediateRetry(nowUtc);
            }

            var action = _liveReconnect.Tick(nowUtc);
            if (action == LiveReconnectAction.IssueAttempt)
            {
                IssueLiveReconnectAttempt(nowUtc);
                ShowReconnectNotice(nowUtc);
                return;
            }
            if (action == LiveReconnectAction.Exhausted)
            {
                ExhaustLiveReconnect(nowUtc);
                return;
            }
            if (action == LiveReconnectAction.Probe)
            {
                TryRequestReconnectProbe(nowUtc);
            }

            ShowReconnectNotice(nowUtc);
        }

        private void IssueLiveReconnectAttempt(DateTime nowUtc)
        {
            var channel = CurrentChannel;
            if ((channel == null || channel.Tag is not Source) && string.IsNullOrWhiteSpace(CurrentUrl))
            {
                ExhaustLiveReconnect(nowUtc);
                return;
            }

            _liveReconnect.MarkAttemptIssued(nowUtc);
            _reconnectAttemptBaselinePos = CurrentTimePos;
            LibmpvIptvClient.Diagnostics.Logger.Info(
                $"[Live] 直播重连尝试 channel={NoticeChannelName()} attempt={_liveReconnect.Attempts} elapsed={_liveReconnect.ElapsedSeconds(nowUtc):0.#}s remaining={_liveReconnect.RemainingSeconds(nowUtc):0.#}s");

            _issuingReconnectReload = true;
            try
            {
                if (channel != null && channel.Tag is Source)
                {
                    // Re-run the normal live load for the same channel (re-signs gateway credentials,
                    // keeps the current source and playback mode); never switches channel/source.
                    ChannelPlaybackActions.PlayChannel(channel, null, viaZap: false, reconnecting: true);
                }
                else
                {
                    var engine = _playerEngine;
                    if (engine == null)
                    {
                        ExhaustLiveReconnect(nowUtc);
                        return;
                    }
                    engine.SetPlaybackBufferMode(PlaybackBufferMode.Live);
                    engine.EnsureReadyForLoad();
                    engine.Play(CurrentUrl!);
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn(
                    $"[Live] 直播重连加载失败 channel={NoticeChannelName()} attempt={_liveReconnect.Attempts}: {ex.GetType().Name}: {ex.Message}");
                _liveReconnect.MarkAttemptFailed(nowUtc);
            }
            finally
            {
                _issuingReconnectReload = false;
            }
        }

        private void TryRequestReconnectProbe(DateTime nowUtc)
        {
            if (_upstreamProbeInFlight && (nowUtc - _probeStartedUtc).TotalSeconds < 8) return;
            _liveReconnect.MarkProbeIssued(nowUtc);

            var handler = PlaybackStallProbeRequested;
            if (handler == null) return;

            _upstreamProbeInFlight = true;
            _probeStartedUtc = nowUtc;
            try
            {
                handler(new PlaybackStallProbeRequest(
                    _playbackGeneration,
                    CurrentUrl ?? "",
                    NoticeChannelName(),
                    PlaybackMode.ToString()));
            }
            catch (Exception ex)
            {
                _upstreamProbeInFlight = false;
                LibmpvIptvClient.Diagnostics.Logger.Warn(
                    $"[Probe] 发起直播重连探测失败 channel={NoticeChannelName()}: {ex.GetType().Name}");
            }
        }

        private void CompleteLiveReconnect(DateTime nowUtc)
        {
            var elapsed = _liveReconnect.ElapsedSeconds(nowUtc);
            var attempts = _liveReconnect.Attempts;
            _liveReconnect.Reset();
            _reconnectProbeSawReachable = false;
            _issuingReconnectReload = false;
            ChannelPlaybackActions.SuppressAutoDegrade = false;
            _playbackStallWatchdog.Reset();
            _lastStallState = PlaybackStallState.Healthy;
            _upstreamProbeInFlight = false;
            HidePlaybackNotice();
            LibmpvIptvClient.Diagnostics.Logger.Info(
                $"[Live] 直播已恢复 channel={NoticeChannelName()} elapsed={elapsed:0.#}s attempts={attempts}");
        }

        private void ExhaustLiveReconnect(DateTime nowUtc)
        {
            _liveReconnect.MarkExhausted();
            _reconnectProbeSawReachable = false;
            _upstreamProbeInFlight = false;
            // Keep SuppressAutoDegrade armed while exhausted: the channel must stay on its own
            // source until the user retries/switches, not silently degrade to another source.
            // ResetLiveReconnectState (manual retry, stop, channel switch) clears it.
            LibmpvIptvClient.Diagnostics.Logger.Warn(
                $"[Live] 直播重连放弃 channel={NoticeChannelName()} reason=wait_exhausted elapsed={_liveReconnect.ElapsedSeconds(nowUtc):0.#}s attempts={_liveReconnect.Attempts}");
            ShowReconnectExhaustedNotice();
        }

        private void CancelLiveReconnect(string reason)
        {
            if (!_liveReconnect.IsActive && !_liveReconnect.IsExhausted) return;
            var elapsed = _liveReconnect.ElapsedSeconds(DateTime.UtcNow);
            var attempts = _liveReconnect.Attempts;
            ResetLiveReconnectState();
            LibmpvIptvClient.Diagnostics.Logger.Info(
                $"[Live] 结束直播重连等待 channel={NoticeChannelName()} reason={reason} elapsed={elapsed:0.#}s attempts={attempts}");
        }

        private void ResetLiveReconnectState()
        {
            _liveReconnect.Reset();
            _reconnectProbeSawReachable = false;
            _issuingReconnectReload = false;
            _reconnectStartPos = 0;
            _reconnectAttemptBaselinePos = 0;
            ChannelPlaybackActions.SuppressAutoDegrade = false;
        }

        private void ShowReconnectNotice(DateTime nowUtc)
        {
            var remaining = _liveReconnect.RemainingSeconds(nowUtc);
            var elapsed = _liveReconnect.ElapsedSeconds(nowUtc);
            var title = NoticeText("PlaybackNotice_Reconnecting_Title", "信号中断，正在等待恢复");
            var message = string.Format(
                NoticeText("PlaybackNotice_Reconnecting_Message", "当前频道信号暂时中断，正在保持频道并自动重连，剩余约 {0} 秒…"),
                remaining);
            var detail = _liveReconnect.Phase == LiveReconnectPhase.Attempting
                ? string.Format(
                    NoticeText("PlaybackNotice_Reconnecting_Attempting", "正在重新连接原频道（第 {0} 次尝试）…"),
                    _liveReconnect.Attempts)
                : string.Format(
                    NoticeText("PlaybackNotice_Reconnecting_Detail", "已等待 {0} 秒 / 最长 {1} 秒 · 已尝试 {2} 次"),
                    elapsed, _liveReconnect.WaitSeconds, _liveReconnect.Attempts);
            ShowPlaybackNotice(PlaybackNoticeKind.Reconnecting, title, message, null, detail);
        }

        private void ShowReconnectExhaustedNotice()
        {
            var title = NoticeText("PlaybackNotice_ReconnectExhausted_Title", "频道暂时无法恢复");
            var message = string.Format(
                NoticeText("PlaybackNotice_ReconnectExhausted_Message", "已等待 {0} 秒仍无法恢复当前频道信号，已停止自动重连。频道保持不变，可点击画面重试。"),
                _liveReconnect.WaitSeconds);
            ShowPlaybackNotice(PlaybackNoticeKind.ReconnectExhausted, title, message);
        }

        /// <summary>
        /// Opt-in CAP-HEALTH: records a live playback failure for the current channel's source.
        /// No-ops when the switch is off or the current item is not a live source.
        /// </summary>
        private void RecordLivePlaybackFailure(string reason, bool steady)
        {
            if (AppSettings.Current.Optimizations?.EnableSourceHealthMemory != true) return;
            if (PlaybackMode != PlaybackMode.Live) return;
            var channel = CurrentChannel;
            if (channel?.Tag is not Source source || string.IsNullOrWhiteSpace(source.Url)) return;
            try
            {
                Services.PlaybackHealthMemory.RecordFailure(
                    UserDataStore,
                    Services.UserDataStore.ComputeChannelKey(channel),
                    source.Url,
                    reason,
                    steady,
                    DateTime.UtcNow);
            }
            catch { }
        }

        private void ShowProbeFallbackNotice()
        {
            ShowPlaybackNotice(
                PlaybackNoticeKind.ProbeInconclusive,
                NoticeText("PlaybackNotice_Inconclusive_Title", "播放中断"),
                NoticeText("PlaybackNotice_Inconclusive_Message", "长时间没有收到音视频数据，可能是上游网络中断或源站异常。请检查网络连接后重试。"));
        }

        /// <summary>
        /// Applies the result of an asynchronous upstream probe. Results from an older playback generation
        /// or a stream that already recovered are logged and ignored so they cannot overwrite a healthy picture.
        /// </summary>
        public void ReportUpstreamProbeResult(int generation, UpstreamProbeResult result)
        {
            var subject = PlaybackLogSubject();
            if (generation != _playbackGeneration)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug(
                    $"[Probe] 忽略过期的上游探测结果 {subject} reason=stale_generation outcome={result.Outcome} detail={result.Detail}");
                return;
            }

            if (_liveReconnect.IsActive)
            {
                _upstreamProbeInFlight = false;
                LibmpvIptvClient.Diagnostics.Logger.Debug(
                    $"[Probe] 直播重连探测结果 {subject} endpoint={result.Endpoint} outcome={result.Outcome} detail={result.Detail}");
                // Reachable pulls the next reload forward; the reload itself confirms playback.
                if (result.IsReachable) _reconnectProbeSawReachable = true;
                return;
            }
            if (_liveReconnect.IsExhausted)
            {
                _upstreamProbeInFlight = false;
                return;
            }

            if (_playbackStallWatchdog.State != PlaybackStallState.Unresponsive)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug(
                    $"[Probe] 忽略过期的上游探测结果 {subject} reason=stream_recovered outcome={result.Outcome} detail={result.Detail}");
                return;
            }

            _upstreamProbeInFlight = false;
            LibmpvIptvClient.Diagnostics.Logger.Warn(
                $"[Probe] 上游探测结果 {subject} endpoint={result.Endpoint} url={CurrentUrl} outcome={result.Outcome} detail={result.Detail}");

            switch (result.Outcome)
            {
                case UpstreamProbeOutcome.Offline:
                    ShowPlaybackNotice(
                        PlaybackNoticeKind.UpstreamOffline,
                        NoticeText("PlaybackNotice_Offline_Title", "上游网络不可用"),
                        string.Format(
                            NoticeText("PlaybackNotice_Offline_Message", "无法连接上游服务器 {0}，网络可能已断开或源站不可用。请检查网络连接后重试。"),
                            result.Endpoint));
                    break;
                case UpstreamProbeOutcome.Reachable:
                    {
                        // Live wording mentions the channel being off air; VOD faults are source or rate-limit issues.
                        var isVod = PlaybackMode == PlaybackMode.Vod || PlaybackMode == PlaybackMode.LocalFile;
                        var messageKey = isVod ? "PlaybackNotice_SourceSilent_Vod_Message" : "PlaybackNotice_SourceSilent_Message";
                        var fallback = isVod
                            ? "已连接到上游服务器 {0}，但长时间没有收到音视频数据。可能是源站异常或连接受到限制。"
                            : "已连接到上游服务器 {0}，但长时间没有收到音视频数据。可能是源站异常、限流或该频道暂时停播。";
                        ShowPlaybackNotice(
                            PlaybackNoticeKind.SourceSilent,
                            NoticeText("PlaybackNotice_SourceSilent_Title", "上游无响应"),
                            string.Format(NoticeText(messageKey, fallback), result.Endpoint));
                    }
                    break;
                default:
                    ShowPlaybackNotice(
                        PlaybackNoticeKind.ProbeInconclusive,
                        NoticeText("PlaybackNotice_Inconclusive_Title", "播放中断"),
                        NoticeText("PlaybackNotice_Inconclusive_Message", "长时间没有收到音视频数据，可能是上游网络中断或源站异常。请检查网络连接后重试。"));
                    break;
            }
        }

        /// <summary>
        /// Reloads the current stream after a stall, refreshing gateway credentials for archives and
        /// re-running the normal channel playback path for live streams.
        /// </summary>
        public void RetryCurrentPlayback()
        {
            var engine = _playerEngine;
            if (engine == null) return;
            var raw = CurrentUrl;
            if (string.IsNullOrWhiteSpace(raw))
            {
                HidePlaybackNotice();
                return;
            }

            var mode = PlaybackMode;
            var subject = PlaybackLogSubject();
            var retryTag = PlaybackLogTag();
            var attempt = ++_playbackRetryAttempt;
            LibmpvIptvClient.Diagnostics.Logger.Info($"{retryTag} 重试播放 {subject} mode={mode} attempt={attempt} reason=manual_retry");

            _playbackGeneration++;
            _playbackStallWatchdog.Reset();
            _lastStallState = PlaybackStallState.Healthy;
            _upstreamProbeInFlight = false;
            ResetLiveReconnectState();
            HidePlaybackNotice();

            _issuingRetryReload = true;
            try
            {
                if (mode == PlaybackMode.Vod)
                {
                    var retryVod = RetryVodPlaybackRequested;
                    if (retryVod != null && retryVod()) return;
                }

                if (mode == PlaybackMode.Live && CurrentChannel != null)
                {
                    ChannelPlaybackActions.PlayChannel(CurrentChannel);
                    return;
                }

                var url = raw;
                if (mode == PlaybackMode.Replay || mode == PlaybackMode.Timeshift)
                {
                    if (!ChannelPlaybackActions.TryResolveArchiveResumeUrl(raw, out url))
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Warn(
                            $"{retryTag} 重试播放被阻止 {subject} mode={mode} attempt={attempt} reason=archive_credential_resolve_failed");
                        return;
                    }
                }

                engine.SetPlaybackBufferMode(PlaybackCacheProfiles.ForPlaybackModeName(mode.ToString()));
                engine.EnsureReadyForLoad();
                engine.Play(url);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn(
                    $"{retryTag} 重试播放失败 {subject} mode={mode} attempt={attempt} reason=exception error={ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                _issuingRetryReload = false;
            }
        }

        Channel? ResolvePlaybackChannel()
        {
            if (CurrentChannel != null) return CurrentChannel;
            var id = _playbackState.CurrentChannelId;
            if (string.IsNullOrWhiteSpace(id) || Channels == null) return null;
            try
            {
                return Channels.Find(c =>
                    string.Equals(c.TvgId, id, StringComparison.Ordinal) ||
                    string.Equals(c.Id, id, StringComparison.Ordinal) ||
                    string.Equals(c.Name, id, StringComparison.Ordinal));
            }
            catch { return null; }
        }

        string ResolveLiveProgramTitle(Channel? channel)
        {
            if (!string.IsNullOrWhiteSpace(CurrentPlayingProgram?.Title)) return CurrentPlayingProgram!.Title;
            if (channel == null || EpgService == null) return "";
            try
            {
                var t = GetPlaybackLocalTime() ?? PlaybackFocusTime ?? DateTime.Now;
                return EpgService.GetProgramAt(channel.TvgId, t, channel.Name)?.Title ?? "";
            }
            catch { return ""; }
        }

    }
}
