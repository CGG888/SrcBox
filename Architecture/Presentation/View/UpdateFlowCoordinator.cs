using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Architecture.Core;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Update;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Presentation.View;

/// <summary>
/// Single entry point for every update interaction. The settings "check updates" button and the
/// title-bar red dot both end in the same update window; the dot opens straight into the downloaded /
/// ready state when valid local data exists, and never routes through the settings dialog. No update
/// confirmation dialogs exist anywhere.
/// </summary>
public sealed class UpdateFlowCoordinator
{
    private static UpdateDialog? _openWindow;

    private readonly MainWindow _window;
    private readonly MainWindowUpdateBadgeActionsViewModel _badge;
    private readonly MainWindowStartupManager? _startup;
    private readonly IUpdateService _service;
    private readonly UpdatePackageStore _store;
    private readonly Func<bool> _isFullscreen;

    public UpdateFlowCoordinator(MainWindow window, MainWindowUpdateBadgeActionsViewModel badge,
        MainWindowStartupManager? startup, Func<bool>? isFullscreen = null)
    {
        _window = window;
        _badge = badge;
        _startup = startup;
        try { _service = SrcBoxArchitectureHost.Kernel.Resolve<IUpdateService>(); }
        catch { _service = new GithubUpdateService(HttpClientService.Instance.Client); }
        _store = UpdatePackageStore.Default;
        _isFullscreen = isFullscreen ?? (() => false);
    }

    /// <summary>Title-bar / top-overlay red dot click: open the update window directly.</summary>
    public void OpenFromBadge()
    {
        var channel = UpdateChannelOptions.Parse(AppSettings.Current.UpdateChannel);
        Logger.Info($"[Update] 标题栏红点打开更新窗口: channel={UpdateChannelOptions.ToTag(channel)} current={_service.GetCurrentVersion()} outcome=start");
        var cached = FindCachedRelease(channel);
        ShowWindow(_window, cached, SafeFullscreen(), channel);
    }

    /// <summary>
    /// Settings page "check updates" click. A channel selection that differs from the saved value is
    /// committed first so the check always follows what the user sees in the dropdown.
    /// </summary>
    public void OpenFromSettings(Window settingsOwner, string? selectedChannelTag = null)
    {
        var tag = UpdateChannelOptions.Normalize(selectedChannelTag ?? AppSettings.Current.UpdateChannel);
        Logger.Info($"[Update] 设置页打开更新流程: selected_channel={tag} saved_channel={UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel)} topmost={SafeTopmost(settingsOwner)} outcome=start");
        if (!string.Equals(tag, UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel), StringComparison.Ordinal))
            ApplyChannelChange(tag, startBackgroundRecheck: false);

        var channel = UpdateChannelOptions.Parse(tag);
        var topmost = false;
        try { topmost = settingsOwner.Topmost; } catch { }
        ShowWindow(settingsOwner, null, topmost, channel);
    }

    /// <summary>
    /// Called after the settings dialog saved a new channel. Clears the cached release state of the old
    /// channel, extinguishes the dot and re-checks in the background for the new channel.
    /// </summary>
    public void OnSavedChannelChanged()
    {
        try
        {
            AppSettings.Current.UpdateChannel = UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel);
            UpdateCheckState.ClearKnown(_badge);
            AppSettings.Current.Save();
            Logger.Info($"[Update] 设置保存后检测到更新通道变更，已清理旧通道缓存: channel={AppSettings.Current.UpdateChannel} outcome=ok");
        }
        catch (Exception ex)
        {
            try { Logger.Debug($"[Update] 保存通道后清理缓存失败: channel={AppSettings.Current.UpdateChannel} reason={ex.Message} outcome=failed"); } catch { }
        }
        try { _startup?.RecheckForChannelChange(); } catch { }
    }

    private void ApplyChannelChange(string tag, bool startBackgroundRecheck)
    {
        var normalized = UpdateChannelOptions.Normalize(tag);
        if (string.Equals(normalized, UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel), StringComparison.Ordinal)) return;

        Logger.Info($"[Update] 更新通道已切换: old={UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel)} new={normalized} background_recheck={startBackgroundRecheck} outcome=ok");
        AppSettings.Current.UpdateChannel = normalized;
        try
        {
            UpdateCheckState.ClearKnown(_badge);
            AppSettings.Current.Save();
        }
        catch (Exception ex)
        {
            Logger.Warn($"[Update] 更新通道切换后保存/清理缓存失败: channel={normalized} reason={ex.Message} outcome=failed");
        }

        if (startBackgroundRecheck)
        {
            try { _startup?.RecheckForChannelChange(); } catch { }
        }
    }

    /// <summary>
    /// Finds the best release the dot may open directly: the in-memory badge record, the persisted
    /// record, or a verified installer kept in the local package store, always restricted to the saved
    /// channel and to versions newer than the running build. A legacy version-only record is not enough
    /// to open directly; in that case the window checks again.
    /// </summary>
    private ReleaseInfo? FindCachedRelease(UpdateChannel channel)
    {
        var channelTag = UpdateChannelOptions.ToTag(channel);
        var current = _service.GetCurrentVersion();
        var candidates = new List<ReleaseInfo>();

        void Consider(ReleaseInfo? release)
        {
            if (release == null || string.IsNullOrWhiteSpace(release.Version) || string.IsNullOrWhiteSpace(release.DownloadUrl)) return;
            if (!string.Equals(UpdateChannelOptions.Normalize(release.Channel), channelTag, StringComparison.Ordinal)) return;
            if (!SemanticVersion.IsNewer(release.Version, current)) return;
            candidates.Add(release);
        }

        try { Consider(_badge.LatestRelease); } catch { }
        try { Consider(AppSettings.Current.KnownNewerRelease); } catch { }
        try { Consider(_store.FindLatestCompleted(channel, current)?.Release); } catch { }

        var best = candidates
            .OrderByDescending(r => r.Version, Comparer<string>.Create(SemanticVersion.Compare))
            .FirstOrDefault();
        if (best != null)
            Logger.Info($"[Update] 找到可用的缓存发布: channel={channelTag} version={best.Version} current={current} candidates={candidates.Count} outcome=ok");
        else
            Logger.Debug($"[Update] 没有可直接使用的缓存发布，将重新检查: channel={channelTag} current={current} outcome=recheck");
        return best;
    }

    private static bool SafeTopmost(Window? owner)
    {
        try { return owner?.Topmost == true; } catch { return false; }
    }

    private bool SafeFullscreen()
    {
        try { return _isFullscreen(); } catch { return false; }
    }

    private void ShowWindow(Window owner, ReleaseInfo? initialRelease, bool topmost, UpdateChannel channel)
    {
        if (_openWindow != null)
        {
            Logger.Info($"[Update] 更新窗口已存在，激活现有窗口: channel={UpdateChannelOptions.ToTag(channel)} outcome=reuse");
            try { if (_openWindow.IsLoaded) _openWindow.Activate(); } catch { }
            return;
        }

        Logger.Info($"[Update] 打开升级窗口: channel={UpdateChannelOptions.ToTag(channel)} initial_release={initialRelease?.Version ?? "none"} topmost={topmost} outcome=start");
        ResumableUpdateDownloader? downloader = null;
        try
        {
            downloader = new ResumableUpdateDownloader(_store);
            var vm = new UpdateWindowViewModel(
                _service,
                _store,
                downloader,
                channel,
                initialRelease,
                onCheckResult: (result, resultChannel) => UpdateCheckState.ApplyResult(result, resultChannel, _badge));

            var dialog = new UpdateDialog(vm)
            {
                Owner = owner,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Topmost = topmost,
            };
            _openWindow = dialog;
            try { dialog.ShowDialog(); }
            finally { _openWindow = null; }
            Logger.Info($"[Update] 升级窗口已关闭: channel={UpdateChannelOptions.ToTag(channel)} manage_routes={dialog.ManageRoutesRequested} outcome=closed");

            if (dialog.ManageRoutesRequested)
            {
                Logger.Info($"[Update] 用户请求管理下载线路，转到网络设置页: channel={UpdateChannelOptions.ToTag(channel)} outcome=open_settings");
                try
                {
                    if (owner is SettingsWindow settings)
                    {
                        settings.SelectTab(SettingsWindow.NetworkTabIndex);
                        settings.Activate();
                    }
                    else
                    {
                        _window.OpenSettings(SettingsWindow.NetworkTabIndex);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Update] 打开网络设置页失败: channel={UpdateChannelOptions.ToTag(channel)} reason={ex.Message} outcome=failed");
                }
            }
        }
        catch (Exception ex)
        {
            try { Logger.Error($"[Update] 打开升级窗口失败: channel={UpdateChannelOptions.ToTag(channel)} reason={ex.Message} outcome=failed exception={ex}"); } catch { }
        }
        finally
        {
            try { downloader?.Dispose(); } catch { }
        }
    }
}
