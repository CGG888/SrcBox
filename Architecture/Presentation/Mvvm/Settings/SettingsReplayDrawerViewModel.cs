using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed class SettingsReplayDrawerViewModel : ViewModelBase
{
    public ReplayConfig BuildTempConfig(ReplayConfig? source)
    {
        if (source == null)
        {
            Logger.Debug("[Settings] 回看临时配置已创建: section=replay source=null (defaults)");
            return new ReplayConfig();
        }

        var config = new ReplayConfig
        {
            Enabled = source.Enabled,
            UrlFormat = source.UrlFormat,
            DurationHours = source.DurationHours,
            // The drawer edits this flag (Controls/PlaybackDrawer), so it has to survive the round trip.
            AppendEpgTime = source.AppendEpgTime
        };
        Logger.Debug($"[Settings] 回看临时配置已创建: section=replay enabled={config.Enabled} url_format={config.UrlFormat} duration_hours={config.DurationHours} append_epg_time={config.AppendEpgTime}");
        return config;
    }

    public void LoadDrawer(PlaybackDrawer? drawer, ReplayConfig config)
    {
        drawer?.Load(config);
        Logger.Debug($"[Settings] 回看设置分区已加载: section=replay drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} url_format={config.UrlFormat} duration_hours={config.DurationHours}");
    }

    public void SaveDrawer(PlaybackDrawer? drawer, ReplayConfig config)
    {
        drawer?.Save(config);
        Logger.Info($"[Settings] 回看设置已从界面回收: section=replay drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} url_format={config.UrlFormat} duration_hours={config.DurationHours} append_epg_time={config.AppendEpgTime} outcome=ok");
    }
}
