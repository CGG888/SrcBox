using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed class SettingsTimeshiftDrawerViewModel : ViewModelBase
{
    public TimeshiftConfig BuildTempConfig(TimeshiftConfig? source)
    {
        if (source == null)
        {
            Logger.Debug("[Settings] 时移临时配置已创建: section=timeshift source=null (defaults)");
            return new TimeshiftConfig();
        }

        var config = new TimeshiftConfig
        {
            Enabled = source.Enabled,
            UrlFormat = source.UrlFormat,
            DurationHours = source.DurationHours,
            // The drawer edits this flag (Controls/PlaybackDrawer), so it has to survive the round trip.
            AppendEpgTime = source.AppendEpgTime
        };
        Logger.Debug($"[Settings] 时移临时配置已创建: section=timeshift enabled={config.Enabled} url_format={config.UrlFormat} duration_hours={config.DurationHours} append_epg_time={config.AppendEpgTime}");
        return config;
    }

    public void LoadDrawer(TimeshiftDrawer? drawer, TimeshiftConfig config)
    {
        drawer?.Load(config);
        Logger.Debug($"[Settings] 时移设置分区已加载: section=timeshift drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} url_format={config.UrlFormat} duration_hours={config.DurationHours}");
    }

    public void SaveDrawer(TimeshiftDrawer? drawer, TimeshiftConfig config)
    {
        drawer?.Save(config);
        Logger.Info($"[Settings] 时移设置已从界面回收: section=timeshift drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} url_format={config.UrlFormat} duration_hours={config.DurationHours} append_epg_time={config.AppendEpgTime} outcome=ok");
    }
}
