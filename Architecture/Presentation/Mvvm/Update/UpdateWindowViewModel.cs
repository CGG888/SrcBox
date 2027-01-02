using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Update;

public enum UpdateWindowState
{
    Checking,
    UpToDate,
    NoPreviewAvailable,
    CheckFailed,
    UpdateAvailable,
    Downloading,
    Paused,
    DownloadFailed,
    Downloaded,
    Launching,
}

public enum UpdateWindowAction
{
    None,
    Close,
    Retry,
    Download,
    Resume,
    Pause,
    Install,
}

/// <summary>
/// State machine of the single update window. All update interactions (checking, downloading with
/// resume, installing, and reusing an already downloaded installer) live here; the window is only a view
/// and never shows a confirmation dialog. Nothing here touches WPF types, so the transitions are unit
/// tested with fake services and downloaders.
/// </summary>
public sealed class UpdateWindowViewModel : ViewModelBase
{
    private readonly IUpdateService _service;
    private readonly UpdatePackageStore _store;
    private readonly IUpdateDownloader _downloader;
    private readonly Action<UpdateCheckResult, UpdateChannel>? _onCheckResult;
    private readonly Func<string, string?> _launchInstaller;
    private readonly Func<IReadOnlyList<string>> _readMirrors;
    private readonly Func<Action<UpdateDownloadProgress>, IProgress<UpdateDownloadProgress>> _progressFactory;
    private readonly ReleaseInfo? _initialRelease;
    private readonly string _currentVersion;

    private CancellationTokenSource? _downloadCts;
    private bool _pauseRequested;
    private bool _windowClosing;
    private bool _checking;
    private bool _downloading;
    private bool _hasPartial;

    public UpdateWindowViewModel(
        IUpdateService service,
        UpdatePackageStore store,
        IUpdateDownloader downloader,
        UpdateChannel channel,
        ReleaseInfo? initialRelease = null,
        Action<UpdateCheckResult, UpdateChannel>? onCheckResult = null,
        string? currentVersion = null,
        Func<IReadOnlyList<string>>? readMirrors = null,
        Func<string, string?>? launchInstaller = null,
        Func<Action<UpdateDownloadProgress>, IProgress<UpdateDownloadProgress>>? progressFactory = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        Channel = channel;
        _initialRelease = initialRelease;
        _onCheckResult = onCheckResult;
        _currentVersion = string.IsNullOrWhiteSpace(currentVersion) ? service.GetCurrentVersion() : currentVersion!;
        _readMirrors = readMirrors ?? UpdateMirrorCatalog.ReadCurrent;
        _launchInstaller = launchInstaller ?? DefaultLaunchInstaller;
        _progressFactory = progressFactory ?? (handler => new Progress<UpdateDownloadProgress>(handler));
        State = UpdateWindowState.Checking;
    }

    public UpdateChannel Channel { get; }
    public UpdateWindowState State { get; private set; }
    public ReleaseInfo? Release { get; private set; }
    public IReadOnlyList<ReleaseHighlight> Highlights { get; private set; } = Array.Empty<ReleaseHighlight>();
    public string Summary { get; private set; } = "";
    public string ReleasePageUrl { get; private set; } = "";
    public string ReleaseDateText { get; private set; } = "";
    public string ErrorMessage { get; private set; } = "";
    public string StatusMessage { get; private set; } = "";
    public long ReceivedBytes { get; private set; }
    public long TotalBytes { get; private set; }
    public double BytesPerSecond { get; private set; }
    public IReadOnlyList<UpdateRoute> Routes { get; private set; } = Array.Empty<UpdateRoute>();
    public UpdateRoute? SelectedRoute { get; private set; }

    public event Action? StateChanged;
    public event Action? InstallRequested;
    public event Action? ManageRoutesRequested;

    // ---- Computed display state ---------------------------------------------------------------

    public string CurrentVersionText => "v" + _currentVersion;
    public string NewVersionText => string.IsNullOrWhiteSpace(Release?.Version) ? "" : "v" + Release!.Version;
    public bool IsPreview => Channel == UpdateChannel.Preview;
    public string ChannelName => ResxLocalizer.Get(IsPreview ? "Update_ChannelPreview" : "Update_ChannelStable", IsPreview ? "预览版" : "稳定版");
    public bool HasRelease => Release != null;
    public bool IsReleaseState => State is UpdateWindowState.UpdateAvailable or UpdateWindowState.Downloading
        or UpdateWindowState.Paused or UpdateWindowState.DownloadFailed or UpdateWindowState.Downloaded
        or UpdateWindowState.Launching;
    public bool IsStatusState => !IsReleaseState;
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
    public bool HasHighlights => Highlights.Count > 0;
    public bool HasReleasePageLink => !string.IsNullOrWhiteSpace(ReleasePageUrl);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool ShowDownloadCard => IsReleaseState;
    public bool IsIndeterminate => State == UpdateWindowState.Checking;
    public string RouteToolTip => ResxLocalizer.Get("Update_RouteTooltip", "下载线路");

    public string StatusTitle => State switch
    {
        UpdateWindowState.Checking => ResxLocalizer.Get("Update_Checking", "正在检查更新…"),
        UpdateWindowState.UpToDate => ResxLocalizer.Get("Update_UpToDate", "当前已是最新版本"),
        UpdateWindowState.NoPreviewAvailable => ResxLocalizer.Get("Update_NoPreviewAvailable", "当前没有可用的预览版本"),
        UpdateWindowState.CheckFailed => ResxLocalizer.Get("Update_CheckFailed", "检查更新失败"),
        _ => "",
    };

    public string StatusDetail => State switch
    {
        UpdateWindowState.Checking => string.Format(ResxLocalizer.Get("Update_CurrentVersionLine", "当前版本 v{0} · {1}"), _currentVersion, ChannelName),
        UpdateWindowState.UpToDate or UpdateWindowState.NoPreviewAvailable => string.Format(ResxLocalizer.Get("Update_CurrentVersionLine", "当前版本 v{0} · {1}"), _currentVersion, ChannelName),
        UpdateWindowState.CheckFailed => string.IsNullOrWhiteSpace(ErrorMessage)
            ? ResxLocalizer.Get("Update_CheckFailedDetail", "请检查网络连接后重试。")
            : ErrorMessage,
        _ => "",
    };

    public UpdateWindowAction PrimaryAction => State switch
    {
        UpdateWindowState.UpToDate or UpdateWindowState.NoPreviewAvailable => UpdateWindowAction.Close,
        UpdateWindowState.CheckFailed => UpdateWindowAction.Retry,
        UpdateWindowState.UpdateAvailable => Release?.HasDownload == true ? UpdateWindowAction.Download : UpdateWindowAction.None,
        UpdateWindowState.Paused => UpdateWindowAction.Resume,
        UpdateWindowState.DownloadFailed => UpdateWindowAction.Retry,
        UpdateWindowState.Downloaded => UpdateWindowAction.Install,
        _ => UpdateWindowAction.None,
    };

    public UpdateWindowAction SecondaryAction => State switch
    {
        UpdateWindowState.Downloading => UpdateWindowAction.Pause,
        UpdateWindowState.Checking or UpdateWindowState.CheckFailed or UpdateWindowState.UpdateAvailable
            or UpdateWindowState.Paused or UpdateWindowState.DownloadFailed or UpdateWindowState.Downloaded => UpdateWindowAction.Close,
        _ => UpdateWindowAction.None,
    };

    public string PrimaryButtonText => PrimaryAction switch
    {
        UpdateWindowAction.Download => _hasPartial
            ? ResxLocalizer.Get("Update_ContinueDownload", "继续下载")
            : ResxLocalizer.Get("Update_DownloadUpdate", "下载更新"),
        UpdateWindowAction.Resume => ResxLocalizer.Get("Update_ContinueDownload", "继续下载"),
        UpdateWindowAction.Retry => ResxLocalizer.Get("Update_Retry", "重试"),
        UpdateWindowAction.Install => ResxLocalizer.Get("Update_Install", "安装更新"),
        UpdateWindowAction.Close => ResxLocalizer.Get("Update_Close", "关闭"),
        _ => "",
    };

    public string SecondaryButtonText => SecondaryAction switch
    {
        UpdateWindowAction.Pause => ResxLocalizer.Get("UI_Pause", "暂停"),
        UpdateWindowAction.Retry => ResxLocalizer.Get("Update_Retry", "重试"),
        UpdateWindowAction.Close => IsReleaseState
            ? ResxLocalizer.Get("Update_Later", "稍后")
            : ResxLocalizer.Get("Update_Close", "关闭"),
        _ => "",
    };

    public bool CanChangeRoute => State is UpdateWindowState.UpdateAvailable or UpdateWindowState.Paused or UpdateWindowState.DownloadFailed
        && Routes.Count > 0 && Release?.HasDownload == true;
    public bool CanManageRoutes => IsReleaseState && State is not (UpdateWindowState.Downloading or UpdateWindowState.Launching);

    public double ProgressPercent
    {
        get
        {
            if (State is UpdateWindowState.Downloaded or UpdateWindowState.Launching) return 100;
            if (TotalBytes <= 0) return 0;
            return Math.Clamp(ReceivedBytes * 100.0 / TotalBytes, 0, 100);
        }
    }

    public string PercentText
    {
        get
        {
            if (State is UpdateWindowState.Downloaded or UpdateWindowState.Launching) return "100%";
            if (TotalBytes > 0) return string.Format(CultureInfo.InvariantCulture, "{0:0}%", ProgressPercent);
            return ReceivedBytes > 0 ? "…" : "0%";
        }
    }

    public string SizeText
    {
        get
        {
            switch (State)
            {
                case UpdateWindowState.Downloaded:
                case UpdateWindowState.Launching:
                    return TotalBytes > 0
                        ? string.Format(ResxLocalizer.Get("Update_VerifiedSize", "已校验 · {0} MB"), Mb(TotalBytes))
                        : ResxLocalizer.Get("Update_Verified", "已校验");
                case UpdateWindowState.Downloading:
                case UpdateWindowState.Paused:
                case UpdateWindowState.DownloadFailed:
                    if (TotalBytes > 0)
                        return string.Format(ResxLocalizer.Get("Update_BytesOfTotal", "{0} / {1} MB"), Mb(ReceivedBytes), Mb(TotalBytes));
                    if (ReceivedBytes > 0)
                        return string.Format(ResxLocalizer.Get("Update_DownloadedMb", "已下载 {0} MB"), Mb(ReceivedBytes));
                    return ResxLocalizer.Get("Update_NotDownloaded", "尚未下载");
                case UpdateWindowState.UpdateAvailable:
                    if (ReceivedBytes > 0 && TotalBytes > 0)
                        return string.Format(ResxLocalizer.Get("Update_BytesOfTotal", "{0} / {1} MB"), Mb(ReceivedBytes), Mb(TotalBytes));
                    if (ReceivedBytes > 0)
                        return string.Format(ResxLocalizer.Get("Update_DownloadedMb", "已下载 {0} MB"), Mb(ReceivedBytes));
                    return ResxLocalizer.Get("Update_NotDownloaded", "尚未下载");
                default:
                    return "";
            }
        }
    }

    public string RateText
    {
        get
        {
            switch (State)
            {
                case UpdateWindowState.Downloading:
                    var parts = new List<string>();
                    if (BytesPerSecond > 0)
                    {
                        parts.Add(string.Format(ResxLocalizer.Get("Update_SpeedFormat", "{0:0.0} MB/s"), BytesPerSecond / (1024.0 * 1024.0)));
                        if (TotalBytes > ReceivedBytes && BytesPerSecond > 0)
                        {
                            var eta = TimeSpan.FromSeconds((TotalBytes - ReceivedBytes) / BytesPerSecond);
                            parts.Add(string.Format(ResxLocalizer.Get("Update_EtaFormat", "剩余约 {0}"), FormatDuration(eta)));
                        }
                    }
                    return string.Join(" · ", parts);
                case UpdateWindowState.Paused:
                    return ResxLocalizer.Get("Update_Paused", "已暂停");
                case UpdateWindowState.DownloadFailed:
                    return ResxLocalizer.Get("Update_Interrupted", "下载已中断");
                case UpdateWindowState.Downloaded:
                    return ResxLocalizer.Get("Update_InstallReady", "下载完成，可以安装");
                case UpdateWindowState.Launching:
                    return ResxLocalizer.Get("Update_Launching", "正在启动安装程序…");
                case UpdateWindowState.UpdateAvailable:
                    if (ReceivedBytes > 0 && TotalBytes > 0)
                        return string.Format(ResxLocalizer.Get("Update_ResumeHint", "已下载 {0}%，可继续下载"), ProgressPercent);
                    return "";
                default:
                    return "";
            }
        }
    }

    // ---- Transitions --------------------------------------------------------------------------

    /// <summary>Called once by the window after it is shown.</summary>
    public async Task InitializeAsync()
    {
        if (_initialRelease != null
            && !string.IsNullOrWhiteSpace(_initialRelease.Version)
            && _initialRelease.HasDownload
            && SemanticVersion.IsNewer(_initialRelease.Version, _currentVersion))
        {
            EnterRelease(_initialRelease);
            return;
        }
        await CheckAsync();
    }

    /// <summary>Runs one check on the saved channel and applies the result to the window state.</summary>
    public async Task CheckAsync()
    {
        if (_checking) return;
        _checking = true;
        try
        {
            Release = null;
            ErrorMessage = "";
            StatusMessage = "";
            Summary = "";
            Highlights = Array.Empty<ReleaseHighlight>();
            ReleasePageUrl = "";
            ReleaseDateText = "";
            Routes = Array.Empty<UpdateRoute>();
            SelectedRoute = null;
            ReceivedBytes = 0;
            TotalBytes = 0;
            BytesPerSecond = 0;
            _hasPartial = false;
            State = UpdateWindowState.Checking;
            RaiseStateChanged();

            UpdateCheckResult result;
            try
            {
                result = await _service.CheckForUpdatesAsync(Channel);
            }
            catch (Exception ex)
            {
                result = new UpdateCheckResult(false, _currentVersion, null, ex.Message);
            }

            try { _onCheckResult?.Invoke(result, Channel); } catch { }

            if (result.ReleaseInfo != null && result.IsNewer)
            {
                EnterRelease(result.ReleaseInfo);
                return;
            }
            if (result.ReleaseInfo != null)
            {
                State = UpdateWindowState.UpToDate;
                RaiseStateChanged();
                return;
            }
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                // Offline fallback: a verified installer kept from an earlier download is still usable
                // (and self-describing), so the window offers it instead of a dead-end error page.
                try
                {
                    var local = _store.FindLatestCompleted(Channel, _currentVersion);
                    if (local != null)
                    {
                        EnterRelease(local.Release);
                        return;
                    }
                }
                catch { }
                ErrorMessage = result.ErrorMessage;
                State = UpdateWindowState.CheckFailed;
                RaiseStateChanged();
                return;
            }
            State = Channel == UpdateChannel.Preview ? UpdateWindowState.NoPreviewAvailable : UpdateWindowState.UpToDate;
            RaiseStateChanged();
        }
        finally
        {
            _checking = false;
        }
    }

    private void EnterRelease(ReleaseInfo release)
    {
        var copy = UpdatePackageStore.CopyRelease(release, Channel);
        Release = copy;
        ErrorMessage = "";
        StatusMessage = "";
        BytesPerSecond = 0;
        ReceivedBytes = 0;
        TotalBytes = 0;
        _hasPartial = false;

        var notes = ReleaseNotesFormatter.Format(copy.Notes, copy.HtmlUrl);
        Summary = notes.Summary;
        Highlights = notes.Highlights;
        ReleasePageUrl = string.IsNullOrWhiteSpace(notes.ReleasePageUrl) ? (copy.HtmlUrl ?? "") : notes.ReleasePageUrl;
        ReleaseDateText = copy.PublishedAt.HasValue
            ? copy.PublishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "";

        IReadOnlyList<string> mirrors;
        try { mirrors = _readMirrors() ?? Array.Empty<string>(); } catch { mirrors = Array.Empty<string>(); }
        Routes = UpdateRouteBuilder.Build(copy.DownloadUrl, mirrors);
        SelectedRoute = Routes.Count > 0 ? Routes[0] : null;

        var completed = _store.TryGetCompleted(Channel, copy);
        if (completed != null)
        {
            State = UpdateWindowState.Downloaded;
            ReceivedBytes = TotalBytes = completed.SizeBytes;
            RaiseStateChanged();
            return;
        }

        var partial = _store.TryGetPartial(Channel, copy);
        if (partial != null)
        {
            ReceivedBytes = partial.BytesDownloaded;
            TotalBytes = partial.TotalBytes;
            _hasPartial = partial.BytesDownloaded > 0;
        }

        State = UpdateWindowState.UpdateAvailable;
        if (!copy.HasDownload)
            ErrorMessage = ResxLocalizer.Get("Update_NoDownloadUrl", "未找到可用的安装包下载地址。");
        RaiseStateChanged();
    }

    /// <summary>Starts a download, or continues a partial one, from the selected route.</summary>
    public async Task StartOrResumeDownloadAsync()
    {
        if (_downloading || Release == null) return;
        if (State is not (UpdateWindowState.UpdateAvailable or UpdateWindowState.Paused or UpdateWindowState.DownloadFailed)) return;

        if (!Release.HasDownload)
        {
            ErrorMessage = ResxLocalizer.Get("Update_NoDownloadUrl", "未找到可用的安装包下载地址。");
            RaiseStateChanged();
            return;
        }

        var completed = _store.TryGetCompleted(Channel, Release);
        if (completed != null)
        {
            State = UpdateWindowState.Downloaded;
            ReceivedBytes = TotalBytes = completed.SizeBytes;
            ErrorMessage = "";
            StatusMessage = "";
            RaiseStateChanged();
            return;
        }

        var sources = UpdateRouteBuilder.BuildSources(SelectedRoute, Release.DownloadUrl, Routes);
        if (sources.Count == 0)
        {
            ErrorMessage = ResxLocalizer.Get("Update_NoDownloadUrl", "未找到可用的安装包下载地址。");
            State = UpdateWindowState.DownloadFailed;
            RaiseStateChanged();
            return;
        }

        _downloading = true;
        _pauseRequested = false;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        ErrorMessage = "";
        StatusMessage = "";
        BytesPerSecond = 0;
        State = UpdateWindowState.Downloading;
        RaiseStateChanged();

        UpdateDownloadResult result;
        try
        {
            var progress = _progressFactory(OnDownloadProgress);
            result = await _downloader.DownloadAsync(new UpdateDownloadRequest
            {
                Channel = Channel,
                Release = Release,
                Sources = sources,
            }, progress, _downloadCts.Token);
        }
        catch (OperationCanceledException)
        {
            result = new UpdateDownloadResult { Canceled = true };
        }
        catch (Exception ex)
        {
            result = new UpdateDownloadResult { Success = false, ErrorMessage = ex.Message };
        }
        finally
        {
            _downloading = false;
        }

        if (_windowClosing) return;

        if (result.Success && result.Package != null)
        {
            State = UpdateWindowState.Downloaded;
            ReceivedBytes = TotalBytes = result.Package.SizeBytes;
            BytesPerSecond = 0;
            ErrorMessage = "";
            StatusMessage = "";
            _hasPartial = false;
            RaiseStateChanged();
            return;
        }

        var partial = _store.TryGetPartial(Channel, Release);
        if (partial != null)
        {
            ReceivedBytes = partial.BytesDownloaded;
            TotalBytes = partial.TotalBytes;
            _hasPartial = partial.BytesDownloaded > 0;
        }

        if (result.Canceled || _pauseRequested)
        {
            State = UpdateWindowState.Paused;
            BytesPerSecond = 0;
            StatusMessage = "";
            RaiseStateChanged();
            return;
        }

        State = UpdateWindowState.DownloadFailed;
        BytesPerSecond = 0;
        StatusMessage = "";
        ErrorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? ResxLocalizer.Get("Update_DownloadFailedShort", "下载失败")
            : result.ErrorMessage;
        RaiseStateChanged();
    }

    /// <summary>Stops the current transfer but keeps the partial file so it can be resumed.</summary>
    public void PauseDownload()
    {
        if (State != UpdateWindowState.Downloading) return;
        _pauseRequested = true;
        try { _downloadCts?.Cancel(); } catch { }
    }

    /// <summary>Called by the window while closing; a running transfer is paused and its partial kept.</summary>
    public void OnWindowClosing()
    {
        _windowClosing = true;
        try { _downloadCts?.Cancel(); } catch { }
    }

    /// <summary>Retries a failed check or a failed download (resuming from the partial file).</summary>
    public async Task RetryAsync()
    {
        if (State == UpdateWindowState.CheckFailed)
        {
            await CheckAsync();
            return;
        }
        if (State == UpdateWindowState.DownloadFailed && Release != null)
        {
            await StartOrResumeDownloadAsync();
        }
    }

    public void SelectRoute(UpdateRoute? route)
    {
        if (!CanChangeRoute || route == null) return;
        if (ReferenceEquals(route, SelectedRoute)) return;
        if (!Routes.Contains(route)) return;
        SelectedRoute = route;
        RaiseStateChanged();
    }

    public void RequestManageRoutes()
    {
        if (CanManageRoutes) ManageRoutesRequested?.Invoke();
    }

    /// <summary>Launches the verified installer and asks the host to shut down. No confirmation dialog.</summary>
    public Task InstallAsync()
    {
        if (State != UpdateWindowState.Downloaded || Release == null) return Task.CompletedTask;

        var completed = _store.TryGetCompleted(Channel, Release);
        if (completed == null)
        {
            State = UpdateWindowState.UpdateAvailable;
            ReceivedBytes = 0;
            TotalBytes = 0;
            _hasPartial = false;
            BytesPerSecond = 0;
            ErrorMessage = ResxLocalizer.Get("Update_PackageMissing", "安装包已不存在，请重新下载。");
            RaiseStateChanged();
            return Task.CompletedTask;
        }

        var error = _launchInstaller(completed.FilePath);
        if (!string.IsNullOrWhiteSpace(error))
        {
            ErrorMessage = string.Format(ResxLocalizer.Get("Update_InstallFailed", "无法启动安装包：{0}"), error);
            RaiseStateChanged();
            return Task.CompletedTask;
        }

        ErrorMessage = "";
        State = UpdateWindowState.Launching;
        RaiseStateChanged();
        try { InstallRequested?.Invoke(); } catch { }
        return Task.CompletedTask;
    }

    private void OnDownloadProgress(UpdateDownloadProgress p)
    {
        if (State != UpdateWindowState.Downloading) return;

        switch (p.Stage)
        {
            case UpdateDownloadStage.Downloading:
                if (p.TotalBytes > 0) TotalBytes = p.TotalBytes;
                ReceivedBytes = p.ReceivedBytes;
                BytesPerSecond = p.BytesPerSecond;
                StatusMessage = "";
                break;
            case UpdateDownloadStage.Verifying:
                ReceivedBytes = p.ReceivedBytes;
                if (p.TotalBytes > 0) TotalBytes = p.TotalBytes;
                StatusMessage = ResxLocalizer.Get("Update_Verifying", "正在校验安装包…");
                break;
            case UpdateDownloadStage.Retrying:
                StatusMessage = ResxLocalizer.Get("Update_Retrying", "网络波动，正在重试…");
                break;
            case UpdateDownloadStage.SwitchingSource:
                ReceivedBytes = p.ReceivedBytes;
                if (p.TotalBytes > 0) TotalBytes = p.TotalBytes;
                BytesPerSecond = 0;
                var label = string.IsNullOrWhiteSpace(p.SourceLabel)
                    ? ResxLocalizer.Get("Update_RouteAuto", "自动选择（推荐）")
                    : p.SourceLabel;
                StatusMessage = string.Format(ResxLocalizer.Get("Update_SwitchingSource", "已切换到 {0}"), label);
                break;
            case UpdateDownloadStage.Completed:
                break;
        }

        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        try { StateChanged?.Invoke(); } catch { }
    }

    private static string Mb(long bytes)
        => (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture);

    private static string FormatDuration(TimeSpan value)
    {
        if (value.TotalSeconds < 1) return "0:01";
        if (value.TotalHours >= 1) return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", (int)value.TotalHours, value.Minutes, value.Seconds);
        return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", value.Minutes, value.Seconds);
    }

    private static string? DefaultLaunchInstaller(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
