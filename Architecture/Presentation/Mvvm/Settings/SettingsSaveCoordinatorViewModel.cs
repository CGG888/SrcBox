using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed class SettingsSaveCoordinatorViewModel : ViewModelBase
{
    private readonly SettingsPlaybackViewModel _playbackViewModel;
    private readonly SettingsTimeOverrideViewModel _timeOverrideViewModel;
    private readonly SettingsWebDavViewModel _webDavViewModel;
    private readonly SettingsCdnViewModel _cdnViewModel;
    private readonly SettingsAppearanceViewModel _appearanceViewModel;

    public SettingsSaveCoordinatorViewModel(
        SettingsPlaybackViewModel playbackViewModel,
        SettingsTimeOverrideViewModel timeOverrideViewModel,
        SettingsWebDavViewModel webDavViewModel,
        SettingsCdnViewModel cdnViewModel,
        SettingsAppearanceViewModel appearanceViewModel)
    {
        _playbackViewModel = playbackViewModel;
        _timeOverrideViewModel = timeOverrideViewModel;
        _webDavViewModel = webDavViewModel;
        _cdnViewModel = cdnViewModel;
        _appearanceViewModel = appearanceViewModel;
    }

    public PlaybackSettings BuildSettings(
        SettingsPlaybackFormState playbackForm,
        SettingsTimeOverrideFormState timeOverrideForm,
        SettingsWebDavFormState webDavForm,
        int languageIndex,
        int themeIndex,
        ReplayConfig replay,
        TimeshiftConfig timeshift,
        EpgConfig epg,
        LogoConfig logo,
        RecordingConfig recording,
        VodSettings vod)
    {
        var settings = new PlaybackSettings();
        try { _playbackViewModel.UpdateSettings(settings, playbackForm); } catch (Exception ex) { Logger.Warn($"[Settings] 汇总播放设置失败，已跳过该分区: section=playback reason={ex.Message} outcome=skipped"); }
        try { settings.Replay = replay; } catch (Exception ex) { Logger.Warn($"[Settings] 汇总回看设置失败，已跳过该分区: section=replay reason={ex.Message} outcome=skipped"); }
        try { settings.Timeshift = timeshift; } catch (Exception ex) { Logger.Warn($"[Settings] 汇总时移设置失败，已跳过该分区: section=timeshift reason={ex.Message} outcome=skipped"); }
        try { settings.Epg = epg; } catch (Exception ex) { Logger.Warn($"[Settings] 汇总 EPG 设置失败，已跳过该分区: section=epg reason={ex.Message} outcome=skipped"); }
        try { settings.Logo = logo; } catch (Exception ex) { Logger.Warn($"[Settings] 汇总台标设置失败，已跳过该分区: section=logo reason={ex.Message} outcome=skipped"); }
        try { settings.Recording = recording; } catch (Exception ex) { Logger.Warn($"[Settings] 汇总录制设置失败，已跳过该分区: section=recording reason={ex.Message} outcome=skipped"); }
        try { settings.Vod = vod; } catch (Exception ex) { Logger.Warn($"[Settings] 汇总点播设置失败，已跳过该分区: section=vod reason={ex.Message} outcome=skipped"); }
        try { settings.Vod = vod; } catch (Exception ex) { Logger.Warn($"[Settings] 汇总点播设置失败，已跳过该分区: section=vod reason={ex.Message} outcome=skipped"); }
        try { settings.RecordingLocalDir = settings.Recording?.DirTemplate ?? settings.RecordingLocalDir; } catch (Exception ex) { Logger.Warn($"[Settings] 同步录制目录失败: section=recording reason={ex.Message} outcome=skipped"); }
        try { settings.UpdateCdnMirrors = _cdnViewModel.GetCleanList(); } catch (Exception ex) { Logger.Warn($"[Settings] 汇总 CDN 列表失败: section=cdn reason={ex.Message} outcome=skipped"); }
        try { settings.Language = _appearanceViewModel.ResolveLanguageTagByIndex(languageIndex); } catch (Exception ex) { Logger.Warn($"[Settings] 解析界面语言失败: section=appearance field=language reason={ex.Message} outcome=skipped"); }
        try { settings.ThemeMode = _appearanceViewModel.ResolveThemeModeByIndex(themeIndex); } catch (Exception ex) { Logger.Warn($"[Settings] 解析主题模式失败: section=appearance field=theme reason={ex.Message} outcome=skipped"); }
        try { settings.TimeOverride = _timeOverrideViewModel.BuildSaveConfig(timeOverrideForm); } catch (Exception ex) { Logger.Warn($"[Settings] 汇总时间覆盖设置失败: section=time_override reason={ex.Message} outcome=skipped"); }
        try { settings.WebDav = _webDavViewModel.BuildSaveConfig(webDavForm); } catch (Exception ex) { Logger.Warn($"[Settings] 汇总 WebDAV 设置失败: section=webdav reason={ex.Message} outcome=skipped"); }
        Logger.Info($"[Settings] 设置对象已汇总: language={settings.Language} theme={settings.ThemeMode} decoder={settings.Decoder} replay_enabled={settings.Replay?.Enabled} timeshift_enabled={settings.Timeshift?.Enabled} epg_enabled={settings.Epg?.Enabled} epg_urls={settings.Epg?.GetEffectiveUrls().Count ?? 0} logo_enabled={settings.Logo?.Enabled} recording_enabled={settings.Recording?.Enabled} vod_enabled={settings.Vod?.Enabled} vod_sites={settings.Vod?.Sites.Count ?? 0} cdn_count={settings.UpdateCdnMirrors?.Count ?? 0} time_override_enabled={settings.TimeOverride?.Enabled} webdav_enabled={settings.WebDav?.Enabled} outcome=ok");
        return settings;
    }
}
