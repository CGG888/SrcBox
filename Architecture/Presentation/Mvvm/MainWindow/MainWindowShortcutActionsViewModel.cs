using System.Windows.Input;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

    public enum MainWindowShortcutAction
{
    None,
    TogglePlayPause,
    Stop,
    SeekBackward,
    SeekForward,
    NextChannel,
    PreviousChannel,
    NextSource,
    PreviousSource,
    ToggleMute,
    ToggleFullscreen,
    ToggleDrawer,
    ToggleEpg,
    ToggleRealtimeSubtitle,
    ToggleMediaInfo,
    OpenDebug,
    PreviousProgram,
    NextProgram,
    OpenFile,
    OpenUrl,
    AddM3uFile,
    AddM3uUrl,
    ManageM3u,
    RefreshChannels,
    VolumeUp,
    VolumeDown,
    ToggleMinimalMode,
    OpenSettings,
    ShowShortcuts,
    StartRecording,
    OpenMultiScreen4,
    OpenMultiScreen6,
    OpenMultiScreen9,
    SearchVod
}

public sealed class MainWindowShortcutActionsViewModel : ViewModelBase
{
    private readonly MainShellViewModel _shell;

    public event System.Action? RequestDebugWindow;
    public event System.Action? RequestToggleDrawer;
    public event System.Action? RequestToggleEpg;
    public event System.Action? RequestToggleRealtimeSubtitle;
    public event System.Action? RequestOpenFile;
    public event System.Action? RequestOpenUrl;
    public event System.Action? RequestAddM3uFile;
    public event System.Action? RequestAddM3uUrl;
    public event System.Action? RequestManageM3u;
    public event System.Action? RequestRefreshChannels;
    public event System.Action? RequestVolumeUp;
    public event System.Action? RequestVolumeDown;
    public event System.Action<bool>? RequestToggleMinimalMode;
    public event System.Action? RequestOpenSettings;
    public event System.Action? RequestShowShortcuts;
    public event System.Action? RequestStartRecording;
    public event System.Action<int>? RequestOpenMultiScreen;
    public event System.Action? RequestSearchVod;

    public MainWindowShortcutActionsViewModel(MainShellViewModel shell)
    {
        _shell = shell;
    }

    public MainWindowShortcutAction ResolveAction(Key key, ModifierKeys modifiers)
    {
        bool usesArrowKeysForSeeking = UsesArrowKeysForSeeking(_shell);
        bool isCtrlPressed = (modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        bool isShiftPressed = (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

        if (usesArrowKeysForSeeking && isCtrlPressed)
        {
            return key switch
            {
                Key.Up => MainWindowShortcutAction.PreviousProgram,
                Key.Down => MainWindowShortcutAction.NextProgram,
                _ => MainWindowShortcutAction.None
            };
        }

        return key switch
        {
            Key.Space => MainWindowShortcutAction.TogglePlayPause,
            Key.S => MainWindowShortcutAction.Stop,
            Key.Left => usesArrowKeysForSeeking ? MainWindowShortcutAction.SeekBackward : MainWindowShortcutAction.PreviousSource,
            Key.Right => usesArrowKeysForSeeking ? MainWindowShortcutAction.SeekForward : MainWindowShortcutAction.NextSource,
            Key.Up => MainWindowShortcutAction.PreviousChannel,
            Key.Down => MainWindowShortcutAction.NextChannel,
            Key.M => isCtrlPressed ? MainWindowShortcutAction.ManageM3u : MainWindowShortcutAction.ToggleMute,
            Key.Enter => MainWindowShortcutAction.ToggleFullscreen,
            Key.E => MainWindowShortcutAction.ToggleEpg,
            Key.F1 => MainWindowShortcutAction.OpenDebug,
            Key.F5 => MainWindowShortcutAction.RefreshChannels,
            Key.O => isCtrlPressed ? MainWindowShortcutAction.OpenFile : MainWindowShortcutAction.None,
            Key.U => isCtrlPressed ? MainWindowShortcutAction.OpenUrl : MainWindowShortcutAction.None,
            Key.N => isCtrlPressed ? MainWindowShortcutAction.AddM3uFile : MainWindowShortcutAction.None,
            Key.B => isCtrlPressed ? MainWindowShortcutAction.AddM3uUrl : MainWindowShortcutAction.None,
            Key.OemPlus => MainWindowShortcutAction.VolumeUp,
            Key.Add => MainWindowShortcutAction.VolumeUp,
            Key.OemMinus => MainWindowShortcutAction.VolumeDown,
            Key.Subtract => MainWindowShortcutAction.VolumeDown,
            Key.L => isCtrlPressed && isShiftPressed ? MainWindowShortcutAction.ToggleMinimalMode : (!isCtrlPressed ? MainWindowShortcutAction.ToggleDrawer : MainWindowShortcutAction.None),
            Key.OemQuestion => isCtrlPressed ? MainWindowShortcutAction.ShowShortcuts : MainWindowShortcutAction.None,
            Key.OemComma => isCtrlPressed ? MainWindowShortcutAction.OpenSettings : MainWindowShortcutAction.None,
            Key.R => !isCtrlPressed ? MainWindowShortcutAction.StartRecording : MainWindowShortcutAction.None,
            Key.D4 => isCtrlPressed ? MainWindowShortcutAction.OpenMultiScreen4 : MainWindowShortcutAction.None,
            Key.D6 => isCtrlPressed ? MainWindowShortcutAction.OpenMultiScreen6 : MainWindowShortcutAction.None,
            Key.D9 => isCtrlPressed ? MainWindowShortcutAction.OpenMultiScreen9 : MainWindowShortcutAction.None,
            Key.F => isCtrlPressed ? MainWindowShortcutAction.SearchVod : MainWindowShortcutAction.None,
            Key.T => isCtrlPressed && isShiftPressed ? MainWindowShortcutAction.ToggleRealtimeSubtitle : MainWindowShortcutAction.None,
            // Plain Tab only: Shift+Tab focus traversal and Ctrl/Alt+Tab keep their system meaning.
            Key.Tab => modifiers == ModifierKeys.None ? MainWindowShortcutAction.ToggleMediaInfo : MainWindowShortcutAction.None,
            _ => MainWindowShortcutAction.None
        };
    }

    public void ExecuteAction(MainWindowShortcutAction action)
    {
        switch (action)
        {
            case MainWindowShortcutAction.TogglePlayPause:
                if (_shell.PlaybackActions.TryTogglePlayPause(_shell.PlayerEngine, _shell.IsPaused, out var next))
                {
                    _shell.IsPaused = next;
                }
                else
                {
                    Diagnostics.Logger.Warn($"[Playback] 快捷键播放/暂停被忽略 reason=no_player mode={_shell.PlaybackMode}");
                }
                break;
            case MainWindowShortcutAction.Stop:
                if (_shell.PlaybackActions.TryStop(_shell.PlayerEngine))
                {
                    Diagnostics.Logger.Info($"[Playback] 快捷键停止播放 mode={_shell.PlaybackMode} channel={_shell.CurrentChannel?.Name ?? ""}");
                    _shell.IsPaused = false;
                    // VOD keeps its dock/history state until the playback mode leaves VOD; stopping
                    // the engine directly must still end the session and flush its resume position.
                    if (_shell.PlaybackMode == PlaybackMode.Vod)
                        _shell.DispatchPlaybackEvent(new StopPlayback(false));
                }
                else
                {
                    Diagnostics.Logger.Warn($"[Playback] 快捷键停止播放被忽略 reason=no_player mode={_shell.PlaybackMode}");
                }
                break;
            case MainWindowShortcutAction.SeekBackward:
                SeekBySeconds(-SeekStepSeconds);
                break;
            case MainWindowShortcutAction.SeekForward:
                SeekBySeconds(SeekStepSeconds);
                break;
            case MainWindowShortcutAction.NextChannel:
            case MainWindowShortcutAction.PreviousChannel:
                TrySwitchChannel(action == MainWindowShortcutAction.NextChannel);
                break;
            case MainWindowShortcutAction.NextSource:
                _shell.MenuActions.SwitchSourceCycle(true);
                break;
            case MainWindowShortcutAction.PreviousProgram:
                TrySwitchProgram(false);
                break;
            case MainWindowShortcutAction.NextProgram:
                TrySwitchProgram(true);
                break;
            case MainWindowShortcutAction.PreviousSource:
                _shell.MenuActions.SwitchSourceCycle(false);
                break;
            case MainWindowShortcutAction.ToggleMute:
                _shell.PlaybackActions.TryToggleMute(_shell.PlayerEngine, _shell.IsMuted, out var nextMuted);
                _shell.IsMuted = nextMuted;
                break;
            case MainWindowShortcutAction.ToggleFullscreen:
                RequestToggleFullscreen?.Invoke(!_shell.WindowStateActions.IsFullscreen);
                break;
            case MainWindowShortcutAction.ToggleDrawer:
                RequestToggleDrawer?.Invoke();
                break;
            case MainWindowShortcutAction.ToggleEpg:
                RequestToggleEpg?.Invoke();
                break;
            case MainWindowShortcutAction.ToggleRealtimeSubtitle:
                RequestToggleRealtimeSubtitle?.Invoke();
                break;
            case MainWindowShortcutAction.ToggleMediaInfo:
                _shell.ToggleMediaInfoPanel();
                Diagnostics.Logger.Info($"[Playback] 快捷键切换媒体信息面板 visible={_shell.MediaInfoPanelVisible} mode={_shell.PlaybackMode} channel={_shell.CurrentChannel?.Name ?? ""}");
                break;
            case MainWindowShortcutAction.OpenDebug:
                RequestDebugWindow?.Invoke();
                break;
            case MainWindowShortcutAction.OpenFile:
                RequestOpenFile?.Invoke();
                break;
            case MainWindowShortcutAction.OpenUrl:
                RequestOpenUrl?.Invoke();
                break;
            case MainWindowShortcutAction.AddM3uFile:
                RequestAddM3uFile?.Invoke();
                break;
            case MainWindowShortcutAction.AddM3uUrl:
                RequestAddM3uUrl?.Invoke();
                break;
            case MainWindowShortcutAction.ManageM3u:
                Diagnostics.Logger.Info("[App] 快捷键打开频道管理 action=manage-m3u");
                RequestManageM3u?.Invoke();
                break;
            case MainWindowShortcutAction.RefreshChannels:
                RequestRefreshChannels?.Invoke();
                break;
            case MainWindowShortcutAction.VolumeUp:
                RequestVolumeUp?.Invoke();
                Diagnostics.Logger.Info($"[Playback] 快捷键音量+ volume={_shell.Volume:0.#} muted={_shell.IsMuted}");
                break;
            case MainWindowShortcutAction.VolumeDown:
                RequestVolumeDown?.Invoke();
                Diagnostics.Logger.Info($"[Playback] 快捷键音量- volume={_shell.Volume:0.#} muted={_shell.IsMuted}");
                break;
            case MainWindowShortcutAction.ToggleMinimalMode:
                RequestToggleMinimalMode?.Invoke(!_shell.IsMinimalMode);
                break;
            case MainWindowShortcutAction.OpenSettings:
                Diagnostics.Logger.Info("[App] 快捷键打开设置 action=open-settings");
                RequestOpenSettings?.Invoke();
                break;
            case MainWindowShortcutAction.ShowShortcuts:
                Diagnostics.Logger.Info("[App] 快捷键打开快捷键说明 action=show-shortcuts");
                RequestShowShortcuts?.Invoke();
                break;
            case MainWindowShortcutAction.StartRecording:
                RequestStartRecording?.Invoke();
                break;
            case MainWindowShortcutAction.OpenMultiScreen4:
                RequestOpenMultiScreen?.Invoke(4);
                break;
            case MainWindowShortcutAction.OpenMultiScreen6:
                RequestOpenMultiScreen?.Invoke(6);
                break;
            case MainWindowShortcutAction.OpenMultiScreen9:
                RequestOpenMultiScreen?.Invoke(9);
                break;
            case MainWindowShortcutAction.SearchVod:
                RequestSearchVod?.Invoke();
                break;
        }
    }

    public event System.Action<bool>? RequestToggleFullscreen;

    void TrySwitchChannel(bool next)
    {
        var list = _shell.FilteredChannels;
        if (list == null || list.Count == 0)
        {
            Diagnostics.Logger.Warn($"[Channel] 快捷键切换频道跳过 reason=no_channels direction={(next ? "next" : "prev")}");
            return;
        }
        var current = _shell.CurrentChannel;
        if (current == null)
        {
            _shell.ChannelPlaybackActions.PlayChannel(list[0], null);
            return;
        }
        int idx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == current)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0)
        {
            _shell.ChannelPlaybackActions.PlayChannel(list[0], null);
            return;
        }
        int targetIdx;
        if (next)
        {
            targetIdx = (idx + 1) % list.Count;
        }
        else
        {
            targetIdx = (idx - 1 + list.Count) % list.Count;
        }
        // Fast zap: uses mpv playlist prefetch when the neighbor was preloaded, and debounces
        // burst key presses so rapid ↑/↓ do not thrash the network.
        Diagnostics.Logger.Debug($"[Channel] 快捷键切换频道 direction={(next ? "next" : "prev")} current={current.Name} target={list[targetIdx].Name} index={targetIdx + 1}/{list.Count}");
        _shell.ChannelPlaybackActions.RequestZapSwitch(list[targetIdx]);
    }

    public void TrySwitchProgram(bool next)
    {
        if (_shell.CurrentChannel == null || _shell.PlayerEngine == null)
        {
            Diagnostics.Logger.Warn($"[Timeshift] 切换节目跳过 reason=no_channel_or_player direction={(next ? "next" : "prev")}");
            return;
        }

        if (!_shell.IsTimeshiftActive)
        {
            Diagnostics.Logger.Info($"[Timeshift] 切换节目跳过 reason=not_timeshift_mode direction={(next ? "next" : "prev")} mode={_shell.PlaybackMode}");
            return;
        }

        Diagnostics.Logger.Info($"[Timeshift] 切换节目跳过 reason=auto_follow_position direction={(next ? "next" : "prev")} channel={_shell.CurrentChannel.Name}");
        return;

        var currentProgram = _shell.CurrentPlayingProgram;
        if (currentProgram == null)
        {
            Diagnostics.Logger.Warn("[Timeshift] 切换节目跳过 reason=no_current_program");
            return;
        }

        var programs = _shell.EpgService?.GetPrograms(_shell.CurrentChannel.TvgId, _shell.CurrentChannel.TvgName, _shell.CurrentChannel.Name);
        if (programs == null || programs.Count == 0)
        {
            Diagnostics.Logger.Warn($"[Timeshift] 切换节目跳过 reason=no_programs channel={_shell.CurrentChannel.Name}");
            return;
        }

        EpgProgram? targetProgram = null;
        if (next)
        {
            var nextPrograms = programs.Where(p => p.Start >= currentProgram.End).OrderBy(p => p.Start);
            targetProgram = nextPrograms.FirstOrDefault();
            if (targetProgram != null)
            {
                Diagnostics.Logger.Info($"[Timeshift] 切换节目 target=next program={targetProgram.Title} start={targetProgram.Start:HH:mm:ss} end={targetProgram.End:HH:mm:ss} channel={_shell.CurrentChannel.Name}");
            }
        }
        else
        {
            var prevPrograms = programs.Where(p => p.End <= currentProgram.Start).OrderByDescending(p => p.End);
            targetProgram = prevPrograms.FirstOrDefault();
            if (targetProgram != null)
            {
                Diagnostics.Logger.Info($"[Timeshift] 切换节目 target=prev program={targetProgram.Title} start={targetProgram.Start:HH:mm:ss} end={targetProgram.End:HH:mm:ss} channel={_shell.CurrentChannel.Name}");
            }
        }

        if (targetProgram != null)
        {
            _shell.PlayerEngine.EnsureReadyForLoad();
            _shell.ChannelPlaybackActions.PlayCatchupAt(_shell.CurrentChannel, targetProgram.Start);
            _shell.TimeshiftStart = targetProgram.Start;
        }
        else
        {
            Diagnostics.Logger.Info($"[Timeshift] 切换节目跳过 reason=no_target direction={(next ? "next" : "prev")} channel={_shell.CurrentChannel.Name}");
        }
    }

    const int SeekStepSeconds = 10;

    // Seekable playback modes reuse the same 10-second arrow seek as timeshift/replay. Live TV
    // keeps source cycling; a known EPG program does not make a live stream seekable.
    static bool UsesArrowKeysForSeeking(MainShellViewModel shell) =>
        shell.PlaybackMode is PlaybackMode.Replay or PlaybackMode.Timeshift or PlaybackMode.Vod
        || shell.IsTimeshiftActive;

    /// <summary>
    /// Single entry point for every seek command (keys, buttons, menu, fullscreen, web remote).
    /// Archive streams are re-requested with a new start time because the upstream is not
    /// seekable; VOD and other seekable sources use mpv directly.
    /// </summary>
    public void SeekBySeconds(int seconds)
    {
        try
        {
            Diagnostics.Logger.Info(
                $"[Playback] 定位请求 seconds={seconds} mode={_shell.PlaybackMode} timeshift={_shell.IsTimeshiftActive} " +
                $"position={_shell.CurrentTimePos:0.#} anchor={_shell.PlaybackFocusTime:HH:mm:ss} " +
                $"program={_shell.CurrentPlayingProgram?.Start:HH:mm:ss} channel={_shell.CurrentChannel?.Name ?? "-"}");
        }
        catch { }

        if (_shell.IsTimeshiftActive)
        {
            TrySeekTimeshift(_shell, seconds);
            return;
        }

        if (_shell.PlaybackMode is PlaybackMode.Replay or PlaybackMode.Timeshift)
        {
            TrySeekReplay(_shell, seconds);
            return;
        }

        _shell.PlaybackActions.TrySeekRelative(_shell.PlayerEngine, seconds);
    }

    /// <summary>
    /// Timeshift seek by re-requesting the catchup URL with a new start time. The upstream
    /// streams are not seekable, so a relative mpv seek silently does nothing -- which is why
    /// the arrow keys appeared dead.
    /// </summary>
    void TrySeekTimeshift(MainShellViewModel shell, int seconds)
    {
        if (shell.CurrentChannel == null || shell.PlayerEngine == null) return;

        var min = shell.TimeshiftMin;
        var max = shell.TimeshiftMax;
        var totalSec = (max - min).TotalSeconds;
        if (totalSec <= 0) return;

        var newSec = Math.Max(0, Math.Min(totalSec, shell.TimeshiftCursorSec + seconds));
        var targetTime = min.AddSeconds(newSec);

        Diagnostics.Logger.Info($"[Playback] 时移定位请求 seconds={seconds} target={targetTime:HH:mm:ss} channel={shell.CurrentChannel.Name}");
        shell.PlayerEngine.EnsureReadyForLoad();
        shell.ChannelPlaybackActions.PlayCatchupAt(shell.CurrentChannel, targetTime, keepTimeshiftMode: true);
        shell.TimeshiftStart = targetTime;
    }

    /// <summary>
    /// Replay seek by re-requesting the catchup URL, mirroring the seek bar behaviour.
    /// </summary>
    void TrySeekReplay(MainShellViewModel shell, int seconds)
    {
        var ch = shell.CurrentChannel;
        if (ch == null || shell.PlayerEngine == null) return;

        // PlaybackFocusTime is the start time of the loaded catchup stream (updated on every
        // PlayCatchupAt), so mpv's time-pos is relative to it -- using the program start would
        // drift after a mid-program seek.
        var anchor = shell.PlaybackFocusTime ?? shell.CurrentPlayingProgram?.Start;
        if (anchor == null)
        {
            // Unknown archive start (e.g. a replay started from history): let the player try.
            Diagnostics.Logger.Warn($"[Playback] 回放定位回退到播放器相对定位 reason=no_anchor seconds={seconds} channel={ch.Name}");
            shell.PlaybackActions.TrySeekRelative(shell.PlayerEngine, seconds);
            return;
        }

        var target = anchor.Value.AddSeconds(Math.Max(0, shell.CurrentTimePos)).AddSeconds(seconds);
        var prog = shell.CurrentPlayingProgram;
        if (prog != null)
        {
            if (target < prog.Start) target = prog.Start;
            if (target >= prog.End) target = prog.End.AddSeconds(-1);
        }

        Diagnostics.Logger.Info($"[Playback] 回放定位请求 seconds={seconds} target={target:HH:mm:ss} channel={ch.Name}");
        shell.PlayerEngine.EnsureReadyForLoad();
        shell.ChannelPlaybackActions.PlayCatchupAt(ch, target);
    }
}
