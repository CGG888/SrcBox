using System;
using LibmpvIptvClient.Architecture.Application.Settings;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;

/// <summary>
/// Holds the "a newer release exists" state shown as a dot next to the SrcBox title button.
/// The check itself runs silently in the background on every launch (see
/// <c>MainWindowStartupManager.StartBackgroundUpdateCheck</c>). The full release metadata is kept so
/// clicking the dot can open the update window directly, without another check when possible.
/// </summary>
public sealed class MainWindowUpdateBadgeActionsViewModel : ViewModelBase
{
    private bool _hasNewVersion;

    public bool HasNewVersion
    {
        get => _hasNewVersion;
        private set => SetProperty(ref _hasNewVersion, value);
    }

    public string LatestVersion { get; private set; } = "";
    public string DownloadUrl { get; private set; } = "";
    /// <summary>Complete release record behind the dot; null for legacy version-only restores.</summary>
    public ReleaseInfo? LatestRelease { get; private set; }
    /// <summary>Channel the release record belongs to ("stable" / "preview").</summary>
    public string Channel { get; private set; } = UpdateChannelOptions.StableTag;

    /// <summary>Raised when the user clicks the badge.</summary>
    public event Action? RequestOpenUpdateFlow;

    /// <summary>Raised after the badge state changed, so the overlays can resync.</summary>
    public event Action? Changed;

    public void OpenUpdateFlow()
    {
        LibmpvIptvClient.Diagnostics.Logger.Info($"[Update] 点击更新徽标 action=open hasNewVersion={HasNewVersion} version={LatestVersion} channel={Channel}");
        RequestOpenUpdateFlow?.Invoke();
    }

    /// <summary>
    /// Applies one check result. Only a newer release with metadata lights the badge.
    /// </summary>
    /// <returns>True when the badge was lit by this result.</returns>
    public bool Apply(UpdateCheckResult result)
    {
        if (result == null || !result.IsNewer || result.ReleaseInfo == null)
        {
            LibmpvIptvClient.Diagnostics.Logger.Debug($"[Update] 更新检查无可显示版本 result={(result == null ? "null" : (result.IsNewer ? "missing_release" : "not_newer"))}");
            return false;
        }

        var release = result.ReleaseInfo;
        LatestVersion = release.Version ?? "";
        DownloadUrl = release.DownloadUrl ?? "";
        LatestRelease = release;
        Channel = UpdateChannelOptions.Normalize(release.Channel);
        HasNewVersion = true;
        LibmpvIptvClient.Diagnostics.Logger.Info($"[Update] 发现新版本并点亮更新徽标 version={LatestVersion} channel={Channel} url={DownloadUrl}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Lights the badge from a version an earlier session found, so the dot survives a restart
    /// instead of waiting for the next network check.
    /// </summary>
    /// <returns>True when the badge was lit by this call.</returns>
    public bool ApplyKnownVersion(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return false;
        }

        LatestVersion = version;
        DownloadUrl = "";
        LatestRelease = null;
        Channel = UpdateChannelOptions.StableTag;
        HasNewVersion = true;
        LibmpvIptvClient.Diagnostics.Logger.Info($"[Update] 恢复已知版本更新徽标 version={LatestVersion}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>Lights the badge from a persisted or locally installed release record.</summary>
    public bool ApplyKnownRelease(ReleaseInfo? release)
    {
        if (release == null || string.IsNullOrWhiteSpace(release.Version))
        {
            return false;
        }

        LatestVersion = release.Version;
        DownloadUrl = release.DownloadUrl ?? "";
        LatestRelease = release;
        Channel = UpdateChannelOptions.Normalize(release.Channel);
        HasNewVersion = true;
        LibmpvIptvClient.Diagnostics.Logger.Info($"[Update] 恢复已知发布记录更新徽标 version={LatestVersion} channel={Channel} url={DownloadUrl}");
        Changed?.Invoke();
        return true;
    }

    /// <summary>Extinguishes the badge after the channel changed or the latest check found nothing newer.</summary>
    public void Clear()
    {
        if (!_hasNewVersion && LatestRelease == null && LatestVersion.Length == 0)
        {
            return;
        }

        LibmpvIptvClient.Diagnostics.Logger.Info($"[Update] 清除更新徽标 previousVersion={LatestVersion}");
        HasNewVersion = false;
        LatestVersion = "";
        DownloadUrl = "";
        LatestRelease = null;
        Channel = UpdateChannelOptions.StableTag;
        Changed?.Invoke();
    }
}
