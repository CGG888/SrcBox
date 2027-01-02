using System;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

namespace LibmpvIptvClient.Architecture.Presentation.View;

/// <summary>
/// Single place that turns a check result into persisted "known newer release" state and the title-bar
/// badge state. Used by the silent startup check and by checks started from the update window.
/// </summary>
internal static class UpdateCheckState
{
    public static void ApplyResult(UpdateCheckResult? result, UpdateChannel channel, MainWindowUpdateBadgeActionsViewModel? badge)
    {
        if (result == null) return;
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
            }
        }
        catch
        {
        }
    }

    public static void ClearKnown(MainWindowUpdateBadgeActionsViewModel? badge)
    {
        try
        {
            AppSettings.Current.KnownNewerRelease = null;
            AppSettings.Current.KnownNewerVersion = "";
            badge?.Clear();
        }
        catch
        {
        }
    }
}
