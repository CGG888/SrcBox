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
///
/// The coordinator also owns the update session (view model + downloader) so an explicit "download in
/// background" choice can outlive the window: the transfer keeps running, and the same window is shown
/// again with the completed (or failed) result. Closing the window normally or pausing still stops the
/// transfer, exactly like before.
/// </summary>
public sealed class UpdateFlowCoordinator
{
    private readonly MainWindow _window;
    private readonly MainWindowUpdateBadgeActionsViewModel _badge;
    private readonly MainWindowStartupManager? _startup;
    private readonly IUpdateService _service;
    private readonly UpdatePackageStore _store;
    private readonly Func<bool> _isFullscreen;

    private UpdateDialog? _openWindow;
    private UpdateWindowViewModel? _sessionVm;
    private ResumableUpdateDownloader? _sessionDownloader;
    private bool _backgroundWaiting;
    private Window? _backgroundOwner;
    private bool _reopenScheduled;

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

    private bool HasActiveSession => _openWindow != null || _sessionVm != null;

    /// <summary>Title-bar / top-overlay red dot click: open the update window directly.</summary>
    public void OpenFromBadge()
    {
        var channel = UpdateChannelOptions.Parse(AppSettings.Current.UpdateChannel);
        Logger.Info($"[Update] 标题栏红点打开更新窗口: channel={UpdateChannelOptions.ToTag(channel)} current={_service.GetCurrentVersion()} outcome=start");
        if (HasActiveSession)
        {
            var sessionChannel = _sessionVm?.Channel ?? channel;
            Logger.Info($"[Update] 红点点击时存在进行中的更新会话，复用窗口: channel={UpdateChannelOptions.ToTag(sessionChannel)} background={_backgroundWaiting} outcome=reuse");
            ShowWindow(_window, null, SafeFullscreen(), sessionChannel);
            return;
        }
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
        var topmost = SafeTopmost(settingsOwner);
        if (HasActiveSession)
        {
            var sessionChannel = _sessionVm?.Channel ?? UpdateChannelOptions.Parse(tag);
            Logger.Info($"[Update] 设置页点击时存在进行中的更新会话，复用窗口: channel={UpdateChannelOptions.ToTag(sessionChannel)} background={_backgroundWaiting} outcome=reuse");
            ShowWindow(settingsOwner, null, topmost, sessionChannel);
            return;
        }
        if (!string.Equals(tag, UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel), StringComparison.Ordinal))
            ApplyChannelChange(tag, startBackgroundRecheck: false);

        var channel = UpdateChannelOptions.Parse(tag);
        ShowWindow(settingsOwner, null, topmost, channel);
    }

    /// <summary>
    /// Called after the settings dialog saved a new channel. Clears the cached release state of the old
    /// channel, extinguishes the dot and re-checks in the background for the new channel. A detached
    /// background download of the old channel is stopped (its partial file is kept for a later resume).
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
        if (_openWindow == null && _sessionVm != null) CancelBackgroundSession("channel_changed");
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

        var reusingSession = _sessionVm != null;
        Logger.Info($"[Update] 打开升级窗口: channel={UpdateChannelOptions.ToTag(channel)} initial_release={initialRelease?.Version ?? "none"} topmost={topmost} background_session={reusingSession} outcome=start");
        try
        {
            UpdateWindowViewModel vm;
            if (_sessionVm != null)
            {
                // A detached background download (or its pending completion popup) owns this session.
                vm = _sessionVm;
            }
            else
            {
                _sessionDownloader = new ResumableUpdateDownloader(_store);
                vm = new UpdateWindowViewModel(
                    _service,
                    _store,
                    _sessionDownloader,
                    channel,
                    initialRelease,
                    onCheckResult: (result, resultChannel) => UpdateCheckState.ApplyResult(result, resultChannel, _badge));
                _sessionVm = vm;
                vm.StateChanged += OnSessionStateChanged;
            }

            var dialog = new UpdateDialog(vm)
            {
                Owner = owner,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Topmost = topmost,
            };
            _openWindow = dialog;
            _backgroundWaiting = false;
            _reopenScheduled = false;
            try { dialog.ShowDialog(); }
            finally { _openWindow = null; }
            Logger.Info($"[Update] 升级窗口已关闭: channel={UpdateChannelOptions.ToTag(vm.Channel)} state={vm.State} version={vm.Release?.Version ?? "none"} background_requested={dialog.BackgroundRequested} install_requested={dialog.InstallRequested} manage_routes={dialog.ManageRoutesRequested} outcome=closed");

            if (dialog.InstallRequested)
            {
                EndSession();
                return;
            }

            if (dialog.BackgroundRequested)
            {
                if (vm.State is UpdateWindowState.Downloaded or UpdateWindowState.DownloadFailed)
                {
                    // The transfer already settled while the window was closing: pop the result right away.
                    ScheduleBackgroundReopen(owner);
                }
                else
                {
                    _backgroundWaiting = true;
                    _backgroundOwner = owner;
                    Logger.Info($"[Update] 下载转入后台继续: channel={UpdateChannelOptions.ToTag(vm.Channel)} state={vm.State} version={vm.Release?.Version ?? "none"} received_bytes={vm.ReceivedBytes} total_bytes={vm.TotalBytes} outcome=background");
                }
                return;
            }

            // Normal close (X / "later"): the window's Closing handler already stopped the transfer and
            // kept the partial file, so this session is released now.
            EndSession();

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
            EndSession();
            try { Logger.Error($"[Update] 打开升级窗口失败: channel={UpdateChannelOptions.ToTag(channel)} reason={ex.Message} outcome=failed exception={ex}"); } catch { }
        }
    }

    /// <summary>
    /// Watches a detached background download. When it completes (or fails) the update window is shown
    /// again with the same session, so the user gets the "install update" / retry result immediately.
    /// </summary>
    private void OnSessionStateChanged()
    {
        var vm = _sessionVm;
        if (vm == null || _openWindow != null || !_backgroundWaiting || _reopenScheduled) return;
        if (vm.State is UpdateWindowState.Downloaded or UpdateWindowState.DownloadFailed)
        {
            Logger.Info($"[Update] 后台下载结束: channel={UpdateChannelOptions.ToTag(vm.Channel)} state={vm.State} version={vm.Release?.Version ?? "none"} received_bytes={vm.ReceivedBytes} total_bytes={vm.TotalBytes} outcome=reopen");
            ScheduleBackgroundReopen(_backgroundOwner);
        }
    }

    private void ScheduleBackgroundReopen(Window? owner)
    {
        if (_sessionVm == null || _reopenScheduled) return;
        _reopenScheduled = true;
        _backgroundWaiting = false;
        var reopenOwner = owner;
        try
        {
            _window.Dispatcher.BeginInvoke(new Action(() => ReopenBackgroundResult(reopenOwner)));
        }
        catch (Exception ex)
        {
            _reopenScheduled = false;
            try { Logger.Warn($"[Update] 后台下载完成弹窗调度失败: reason={ex.Message} outcome=failed"); } catch { }
        }
    }

    private void ReopenBackgroundResult(Window? owner)
    {
        _reopenScheduled = false;
        var vm = _sessionVm;
        if (vm == null) return;
        if (vm.State is not (UpdateWindowState.Downloaded or UpdateWindowState.DownloadFailed)) return;
        if (_openWindow != null)
        {
            try { if (_openWindow.IsLoaded) _openWindow.Activate(); } catch { }
            return;
        }
        try
        {
            var app = System.Windows.Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished) return;
        }
        catch { }
        try
        {
            if (_window == null || !_window.IsLoaded)
            {
                EndSession();
                return;
            }
        }
        catch
        {
            EndSession();
            return;
        }

        var target = owner != null && owner.IsVisible ? owner : _window;
        var topmost = ReferenceEquals(target, _window) ? SafeFullscreen() : SafeTopmost(target);
        Logger.Info($"[Update] 后台下载结束，自动弹出升级窗口: channel={UpdateChannelOptions.ToTag(vm.Channel)} state={vm.State} version={vm.Release?.Version ?? "none"} owner={target.GetType().Name} outcome=reopen");
        ShowWindow(target, null, topmost, vm.Channel);
    }

    private void CancelBackgroundSession(string reason)
    {
        var vm = _sessionVm;
        if (vm == null) return;
        try { vm.OnWindowClosing(); } catch { }
        Logger.Info($"[Update] 取消后台下载会话: channel={UpdateChannelOptions.ToTag(vm.Channel)} state={vm.State} version={vm.Release?.Version ?? "none"} reason={reason} outcome=canceled");
        EndSession();
    }

    /// <summary>Releases the session: unsubscribes from the view model and disposes its downloader.</summary>
    private void EndSession()
    {
        _backgroundWaiting = false;
        _backgroundOwner = null;
        _reopenScheduled = false;
        var vm = _sessionVm;
        if (vm != null)
        {
            try { vm.StateChanged -= OnSessionStateChanged; } catch { }
        }
        _sessionVm = null;
        try { _sessionDownloader?.Dispose(); } catch { }
        _sessionDownloader = null;
    }
}
