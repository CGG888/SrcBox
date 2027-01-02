using System;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.View;

/// <summary>
/// Single place that turns a check result into persisted "known newer release" state and the title-bar
/// badge state. Used by the silent startup check and by checks started from the update window.
/// </summary>
internal static class UpdateCheckState
{
    public static void ApplyResult(UpdateCheckResult? result, UpdateChannel channel, MainWindowUpdateBadgeActionsViewModel? badge)
    {
        if (result == null)
        {
            Logger.Debug($"[Update] 更新检查状态更新被忽略: channel={UpdateChannelOptions.ToTag(channel)} reason=no_result outcome=noop");
            return;
        }
        try
        {
            var settings = AppSettings.Current;
            if (result.ReleaseInfo != null && result.IsNewer)
            {
                var release = UpdatePackageStore.CopyRelease(result.ReleaseInfo, channel);
                settings.KnownNewerRelease = release;
                settings.KnownNewerVersion = release.Version ?? "";
                settings.LastUpdateCheckUtc = DateTime.UtcNow;
                settings.LastUpdateCheckVersion = result.CurrentVersion;
                settings.Save();
                badge?.Apply(result);
                Logger.Info($"[Update] 更新检查状态已记录为新版本: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} current={result.CurrentVersion} outcome=new_version");
                return;
            }

            // A successful answer without a newer release: up to date, or the preview track has no
            // pre-release at all. A failed lookup keeps the remembered record so the dot survives offline.
            if (result.ReleaseInfo != null || string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                ClearKnown(badge);
                settings.LastUpdateCheckUtc = DateTime.UtcNow;
                settings.LastUpdateCheckVersion = result.CurrentVersion;
                settings.Save();
                Logger.Info($"[Update] 更新检查状态已更新为无新版本: channel={UpdateChannelOptions.ToTag(channel)} current={result.CurrentVersion} outcome={(result.ReleaseInfo != null ? "up_to_date" : "no_release")}");
            }
            else
            {
                Logger.Debug($"[Update] 更新检查失败，保留已记录的新版本信息: channel={UpdateChannelOptions.ToTag(channel)} current={result.CurrentVersion} reason={result.ErrorMessage} outcome=kept");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"[Update] 记录更新检查状态失败: channel={UpdateChannelOptions.ToTag(channel)} reason={ex.Message} outcome=failed");
        }
    }

    public static void ClearKnown(MainWindowUpdateBadgeActionsViewModel? badge)
    {
        try
        {
            AppSettings.Current.KnownNewerRelease = null;
            AppSettings.Current.KnownNewerVersion = "";
            badge?.Clear();
            Logger.Debug("[Update] 已清除已知的新版本记录和红点状态: outcome=cleared");
        }
        catch (Exception ex)
        {
            Logger.Warn($"[Update] 清除已知新版本记录失败: reason={ex.Message} outcome=failed");
        }
    }
}
