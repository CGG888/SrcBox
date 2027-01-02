using System.Collections.Generic;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

public sealed record PlaybackSpeedOption(double Speed, string Label);

public sealed class MainWindowPlaybackActionsViewModel : ViewModelBase
{
    private static readonly double[] SpeedValues = { 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0, 3.0, 5.0 };

    public IReadOnlyList<PlaybackSpeedOption> GetSpeedOptions()
    {
        var options = new List<PlaybackSpeedOption>();
        foreach (var sp in SpeedValues)
        {
            options.Add(new PlaybackSpeedOption(sp, $"{sp:0.##}x"));
        }
        return options;
    }

    public bool TryTogglePlayPause(IPlayerEngine? engine, bool currentPaused, out bool nextPaused)
    {
        nextPaused = currentPaused;
        if (engine == null)
        {
            LibmpvIptvClient.Diagnostics.Logger.Warn("[Playback] 播放/暂停操作被忽略 reason=no_player");
            return false;
        }
        nextPaused = !currentPaused;
        engine.Pause(nextPaused);
        return true;
    }

    public bool TryStop(IPlayerEngine? engine)
    {
        if (engine == null)
        {
            LibmpvIptvClient.Diagnostics.Logger.Warn("[Playback] 停止播放操作被忽略 reason=no_player");
            return false;
        }
        engine.Stop();
        return true;
    }

    public bool TrySeekRelative(IPlayerEngine? engine, int seconds)
    {
        if (engine == null)
        {
            LibmpvIptvClient.Diagnostics.Logger.Warn($"[Playback] 相对定位被忽略 reason=no_player seconds={seconds}");
            return false;
        }
        engine.SeekRelative(seconds);
        return true;
    }

    public bool TrySetSpeed(IPlayerEngine? engine, double speed)
    {
        if (engine == null)
        {
            LibmpvIptvClient.Diagnostics.Logger.Warn($"[Playback] 设置播放速度被忽略 reason=no_player speed={speed:0.##}");
            return false;
        }
        engine.SetSpeed(speed);
        return true;
    }

    public bool TryToggleMute(IPlayerEngine? engine, bool currentMuted, out bool nextMuted)
    {
        nextMuted = currentMuted;
        if (engine == null)
        {
            LibmpvIptvClient.Diagnostics.Logger.Warn("[Playback] 切换静音被忽略 reason=no_player");
            return false;
        }
        nextMuted = !currentMuted;
        engine.SetMute(nextMuted);
        return true;
    }
}
