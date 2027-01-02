using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed class SettingsLogoDrawerViewModel : ViewModelBase
{
    public LogoConfig BuildTempConfig(LogoConfig? source)
    {
        if (source == null)
        {
            Logger.Debug("[Settings] 台标临时配置已创建: section=logo source=null (defaults)");
            return new LogoConfig();
        }

        var config = new LogoConfig
        {
            Enabled = source.Enabled,
            Url = source.Url,
            EnableCache = source.EnableCache,
            CacheDir = source.CacheDir,
            CacheTtlHours = source.CacheTtlHours,
            CacheMaxMiB = source.CacheMaxMiB
        };
        Logger.Debug($"[Settings] 台标临时配置已创建: section=logo enabled={config.Enabled} url={config.Url} cache={config.EnableCache} cache_dir={config.CacheDir} ttl_hours={config.CacheTtlHours} max_mib={config.CacheMaxMiB}");
        return config;
    }

    public void LoadDrawer(LogoDrawer? drawer, LogoConfig config)
    {
        drawer?.Load(config);
        Logger.Debug($"[Settings] 台标设置分区已加载: section=logo drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} url={config.Url} cache={config.EnableCache}");
    }

    public void SaveDrawer(LogoDrawer? drawer, LogoConfig config)
    {
        drawer?.Save(config);
        Logger.Info($"[Settings] 台标设置已从界面回收: section=logo drawer={(drawer != null ? "ready" : "missing")} enabled={config.Enabled} url={config.Url} cache={config.EnableCache} ttl_hours={config.CacheTtlHours} max_mib={config.CacheMaxMiB} outcome=ok");
    }
}
