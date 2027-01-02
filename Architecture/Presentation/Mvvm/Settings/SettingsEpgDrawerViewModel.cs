using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed class SettingsEpgDrawerViewModel : ViewModelBase
{
    public EpgConfig BuildTempConfig(EpgConfig? source)
    {
        var config = new EpgConfig();
        config.CopyFrom(source);   // copies the additional Urls list too (issue #38)
        Logger.Debug($"[Settings] EPG 临时配置已创建: section=epg enabled={config.Enabled} url={config.Url} extra_urls={config.Urls?.Count ?? 0} refreshed_from_source={source != null}");
        return config;
    }

    public void LoadDrawer(EpgDrawer? drawer, EpgConfig config)
    {
        drawer?.Load(config);
        Logger.Debug($"[Settings] EPG 设置分区已加载: section=epg drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} url={config.Url} extra_urls={config.Urls?.Count ?? 0}");
    }

    public void SaveDrawer(EpgDrawer? drawer, EpgConfig config)
    {
        drawer?.Save(config);
        Logger.Info($"[Settings] EPG 设置已从界面回收: section=epg drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} url={config.Url} extra_urls={config.Urls?.Count ?? 0} refresh_hours={config.RefreshIntervalHours} smart_match={config.EnableSmartMatch} strict_match={config.StrictMatchByPlaybackTime} outcome=ok");
    }
}
