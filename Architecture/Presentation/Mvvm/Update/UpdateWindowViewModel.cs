using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Diagnostics;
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
    Background,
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
    private bool _initialized;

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
        Logger.Debug($"[Update] 更新窗口视图模型已创建: channel={UpdateChannelOptions.ToTag(Channel)} current={_currentVersion} initial_release={_initialRelease?.Version ?? "none"} outcome=ok");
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

    /// <summary>
    /// The explicit "download in background" action: it starts or resumes the transfer and lets the
    /// window close while the download keeps running. Normal close and pause still stop the transfer.
    /// </summary>
    public bool CanBackgroundDownload =>
        (State is UpdateWindowState.UpdateAvailable or UpdateWindowState.Downloading
            or UpdateWindowState.Paused or UpdateWindowState.DownloadFailed)
        && Release?.HasDownload == true;

    public UpdateWindowAction BackgroundAction => CanBackgroundDownload ? UpdateWindowAction.Background : UpdateWindowAction.None;

    public string BackgroundButtonText => BackgroundAction == UpdateWindowAction.Background
        ? ResxLocalizer.Get("Update_BackgroundDownload", "后台下载")
        : "";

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
        // The same view model can be shown again after a background download finishes; only the first
        // showing may start the check, later showings just render the current state.
        if (_initialized) return;
        _initialized = true;
        if (_initialRelease != null
            && !string.IsNullOrWhiteSpace(_initialRelease.Version)
            && _initialRelease.HasDownload
            && SemanticVersion.IsNewer(_initialRelease.Version, _currentVersion))
        {
            Logger.Info($"[Update] 使用缓存的发布信息直接展示更新: channel={UpdateChannelOptions.ToTag(Channel)} version={_initialRelease.Version} current={_currentVersion} outcome=ok");
            EnterRelease(_initialRelease);
            return;
        }
        await CheckAsync();
    }

    /// <summary>Runs one check on the saved channel and applies the result to the window state.</summary>
    public async Task CheckAsync()
    {
        if (_checking)
        {
            Logger.Debug("[Update] 更新检查被忽略: reason=already_checking outcome=noop");
            return;
        }
        _checking = true;
        Logger.Info($"[Update] 更新窗口开始检查: channel={UpdateChannelOptions.ToTag(Channel)} current={_currentVersion} outcome=start");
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
                Logger.Warn($"[Update] 更新服务调用异常: channel={UpdateChannelOptions.ToTag(Channel)} reason={ex.Message} outcome=failed");
                result = new UpdateCheckResult(false, _currentVersion, null, ex.Message);
            }

            try { _onCheckResult?.Invoke(result, Channel); } catch (Exception ex) { Logger.Warn($"[Update] 保存更新检查结果失败: channel={UpdateChannelOptions.ToTag(Channel)} reason={ex.Message} outcome=ignored"); }

            if (result.ReleaseInfo != null && result.IsNewer)
            {
                EnterRelease(result.ReleaseInfo);
                return;
            }
            if (result.ReleaseInfo != null)
            {
                Logger.Info($"[Update] 更新检查结果: channel={UpdateChannelOptions.ToTag(Channel)} current={_currentVersion} latest={result.ReleaseInfo.Version} is_newer=false outcome=up_to_date");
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
                        Logger.Info($"[Update] 在线检查失败，使用本地已校验安装包: channel={UpdateChannelOptions.ToTag(Channel)} version={local.Metadata.Version} path={local.FilePath} size_bytes={local.SizeBytes} outcome=local_fallback");
                        EnterRelease(local.Release);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug($"[Update] 查找本地安装包失败: channel={UpdateChannelOptions.ToTag(Channel)} reason={ex.Message} outcome=ignored");
                }
                Logger.Warn($"[Update] 更新检查失败: channel={UpdateChannelOptions.ToTag(Channel)} current={_currentVersion} reason={result.ErrorMessage} outcome=failed");
                ErrorMessage = result.ErrorMessage;
                State = UpdateWindowState.CheckFailed;
                RaiseStateChanged();
                return;
            }
            Logger.Info($"[Update] 更新检查结果: channel={UpdateChannelOptions.ToTag(Channel)} current={_currentVersion} outcome={(Channel == UpdateChannel.Preview ? "no_preview" : "up_to_date")}");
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
        try { mirrors = _readMirrors() ?? Array.Empty<string>(); }
        catch (Exception ex)
        {
            Logger.Warn($"[Update] 读取 CDN 快速通道失败，仅使用官方线路: channel={UpdateChannelOptions.ToTag(Channel)} reason={ex.Message} outcome=fallback");
            mirrors = Array.Empty<string>();
        }
        Routes = UpdateRouteBuilder.Build(copy.DownloadUrl, mirrors);
        SelectedRoute = Routes.Count > 0 ? Routes[0] : null;
        Logger.Info($"[Update] 进入更新可用状态: channel={UpdateChannelOptions.ToTag(Channel)} version={copy.Version} current={_currentVersion} download_url={copy.DownloadUrl} file={copy.FileName} routes={Routes.Count} selected_route={SelectedRoute?.DisplayName ?? "none"} outcome=release_loaded");

        var completed = _store.TryGetCompleted(Channel, copy);
        if (completed != null)
        {
            Logger.Info($"[Update] 本地安装包已校验就绪: channel={UpdateChannelOptions.ToTag(Channel)} version={copy.Version} path={completed.FilePath} size_bytes={completed.SizeBytes} outcome=downloaded");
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
            Logger.Info($"[Update] 发现可续传的下载断点: channel={UpdateChannelOptions.ToTag(Channel)} version={copy.Version} downloaded_bytes={partial.BytesDownloaded} total_bytes={partial.TotalBytes} outcome=resume_available");
        }

        State = UpdateWindowState.UpdateAvailable;
        if (!copy.HasDownload)
        {
            Logger.Warn($"[Update] 发布信息缺少安装包下载地址: channel={UpdateChannelOptions.ToTag(Channel)} version={copy.Version} outcome=no_download_url");
            ErrorMessage = ResxLocalizer.Get("Update_NoDownloadUrl", "未找到可用的安装包下载地址。");
        }
        RaiseStateChanged();
    }

    /// <summary>Starts a download, or continues a partial one, from the selected route.</summary>
    public async Task StartOrResumeDownloadAsync()
    {
        if (_downloading || Release == null)
        {
            Logger.Debug($"[Update] 下载请求被忽略: reason={(_downloading ? "already_downloading" : "no_release")} outcome=noop");
            return;
        }
        if (State is not (UpdateWindowState.UpdateAvailable or UpdateWindowState.Paused or UpdateWindowState.DownloadFailed))
        {
            Logger.Debug($"[Update] 下载请求被忽略: state={State} reason=invalid_state outcome=noop");
            return;
        }

        if (!Release.HasDownload)
        {
            Logger.Warn($"[Update] 无法开始下载: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} reason=no_download_url outcome=failed");
            ErrorMessage = ResxLocalizer.Get("Update_NoDownloadUrl", "未找到可用的安装包下载地址。");
            RaiseStateChanged();
            return;
        }

        var completed = _store.TryGetCompleted(Channel, Release);
        if (completed != null)
        {
            Logger.Info($"[Update] 本地已存在校验通过的安装包，直接进入可安装状态: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} path={completed.FilePath} size_bytes={completed.SizeBytes} outcome=ok");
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
            Logger.Warn($"[Update] 无法开始下载: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} route={SelectedRoute?.DisplayName ?? "none"} reason=no_sources outcome=failed");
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
        Logger.Info($"[Update] 下载开始: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} resume={_hasPartial} received_bytes={ReceivedBytes} total_bytes={TotalBytes} route={SelectedRoute?.DisplayName ?? "auto"} sources={sources.Count} outcome=downloading");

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
            Logger.Debug($"[Update] 下载器抛出取消: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} outcome=cancelled");
            result = new UpdateDownloadResult { Canceled = true };
        }
        catch (Exception ex)
        {
            Logger.Error($"[Update] 下载器异常: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} reason={ex.Message} outcome=failed");
            result = new UpdateDownloadResult { Success = false, ErrorMessage = ex.Message };
        }
        finally
        {
            _downloading = false;
        }

        if (_windowClosing) return;

        if (result.Success && result.Package != null)
        {
            Logger.Info($"[Update] 下载完成，进入可安装状态: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} path={result.Package.FilePath} size_bytes={result.Package.SizeBytes} outcome=downloaded");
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
            Logger.Info($"[Update] 下载已暂停，保留断点: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} received_bytes={ReceivedBytes} total_bytes={TotalBytes} outcome=paused");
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
        Logger.Error($"[Update] 下载失败: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} reason={ErrorMessage} received_bytes={ReceivedBytes} total_bytes={TotalBytes} outcome=failed");
        RaiseStateChanged();
    }

    /// <summary>Stops the current transfer but keeps the partial file so it can be resumed.</summary>
    public void PauseDownload()
    {
        if (State != UpdateWindowState.Downloading)
        {
            Logger.Debug($"[Update] 暂停请求被忽略: state={State} reason=not_downloading outcome=noop");
            return;
        }
        _pauseRequested = true;
        Logger.Info($"[Update] 用户暂停下载: channel={UpdateChannelOptions.ToTag(Channel)} version={Release?.Version} received_bytes={ReceivedBytes} total_bytes={TotalBytes} outcome=pausing");
        try { _downloadCts?.Cancel(); } catch (Exception ex) { Logger.Warn($"[Update] 取消下载令牌失败: reason={ex.Message} outcome=ignored"); }
    }

    /// <summary>
    /// Starts or resumes the download for the background session. When the download is already running
    /// this only hands it over. The window closes without calling <see cref="OnWindowClosing"/>, so the
    /// transfer survives; the coordinator opens the window again when it finishes or fails.
    /// </summary>
    public bool RequestBackgroundDownload()
    {
        if (!CanBackgroundDownload) return false;
        if (State != UpdateWindowState.Downloading)
        {
            Logger.Info($"[Update] 后台下载开始: channel={UpdateChannelOptions.ToTag(Channel)} version={Release?.Version ?? "none"} state={State} outcome=start");
            var task = StartOrResumeDownloadAsync();
            // Fire-and-forget: observe faults so an unexpected failure cannot become an unobserved task.
            _ = task.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
        }
        else
        {
            Logger.Info($"[Update] 下载转入后台: channel={UpdateChannelOptions.ToTag(Channel)} version={Release?.Version ?? "none"} outcome=detach");
        }
        return true;
    }

    /// <summary>Called by the window while closing; a running transfer is paused and its partial kept.</summary>
    public void OnWindowClosing()
    {
        _windowClosing = true;
        Logger.Info($"[Update] 更新窗口关闭: channel={UpdateChannelOptions.ToTag(Channel)} state={State} cancel_download={(_downloadCts != null)} outcome=closing");
        try { _downloadCts?.Cancel(); } catch (Exception ex) { Logger.Warn($"[Update] 关闭窗口时取消下载令牌失败: reason={ex.Message} outcome=ignored"); }
    }

    /// <summary>Retries a failed check or a failed download (resuming from the partial file).</summary>
    public async Task RetryAsync()
    {
        if (State == UpdateWindowState.CheckFailed)
        {
            Logger.Info($"[Update] 重试更新检查: channel={UpdateChannelOptions.ToTag(Channel)} current={_currentVersion} outcome=retry");
            await CheckAsync();
            return;
        }
        if (State == UpdateWindowState.DownloadFailed && Release != null)
        {
            Logger.Info($"[Update] 重试下载: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} resume={_hasPartial} received_bytes={ReceivedBytes} total_bytes={TotalBytes} outcome=retry");
            await StartOrResumeDownloadAsync();
        }
    }

    public void SelectRoute(UpdateRoute? route)
    {
        if (!CanChangeRoute || route == null)
        {
            Logger.Debug($"[Update] 下载线路选择被忽略: state={State} reason={(route == null ? "no_route" : "routes_not_changeable")} outcome=noop");
            return;
        }
        if (ReferenceEquals(route, SelectedRoute))
        {
            Logger.Debug($"[Update] 下载线路未变化: route={route.DisplayName} outcome=noop");
            return;
        }
        if (!Routes.Contains(route))
        {
            Logger.Debug($"[Update] 下载线路选择被忽略: route={route.DisplayName} reason=not_in_route_list outcome=noop");
            return;
        }
        var oldRoute = SelectedRoute;
        SelectedRoute = route;
        Logger.Info($"[Update] 下载线路已选择: channel={UpdateChannelOptions.ToTag(Channel)} version={Release?.Version} old={oldRoute?.DisplayName ?? "none"} new={route.DisplayName} kind={route.Kind} prefix={route.Prefix} outcome=ok");
        RaiseStateChanged();
    }

    public void RequestManageRoutes()
    {
        if (CanManageRoutes)
        {
            Logger.Info($"[Update] 用户请求管理下载线路: channel={UpdateChannelOptions.ToTag(Channel)} state={State} outcome=ok");
            ManageRoutesRequested?.Invoke();
        }
        else
        {
            Logger.Debug($"[Update] 管理下载线路请求被忽略: state={State} reason=not_allowed outcome=noop");
        }
    }

    /// <summary>Launches the verified installer and asks the host to shut down. No confirmation dialog.</summary>
    public Task InstallAsync()
    {
        if (State != UpdateWindowState.Downloaded || Release == null)
        {
            Logger.Debug($"[Update] 安装请求被忽略: state={State} reason=not_downloaded outcome=noop");
            return Task.CompletedTask;
        }

        var completed = _store.TryGetCompleted(Channel, Release);
        if (completed == null)
        {
            Logger.Error($"[Update] 安装失败，安装包已不存在: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} outcome=failed");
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
            Logger.Error($"[Update] 启动安装程序失败: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} path={completed.FilePath} reason={error} outcome=failed");
            ErrorMessage = string.Format(ResxLocalizer.Get("Update_InstallFailed", "无法启动安装包：{0}"), error);
            RaiseStateChanged();
            return Task.CompletedTask;
        }

        ErrorMessage = "";
        State = UpdateWindowState.Launching;
        RaiseStateChanged();
        Logger.Info($"[Update] 安装程序已启动: channel={UpdateChannelOptions.ToTag(Channel)} version={Release.Version} path={completed.FilePath} size_bytes={completed.SizeBytes} outcome=ok");
        try { InstallRequested?.Invoke(); } catch (Exception ex) { Logger.Warn($"[Update] 通知宿主关闭并安装失败: version={Release.Version} reason={ex.Message} outcome=ignored"); }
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
                Logger.Info($"[Update] 安装包校验中: channel={UpdateChannelOptions.ToTag(Channel)} version={Release?.Version} received_bytes={p.ReceivedBytes} total_bytes={p.TotalBytes} outcome=verifying");
                break;
            case UpdateDownloadStage.Retrying:
                StatusMessage = ResxLocalizer.Get("Update_Retrying", "网络波动，正在重试…");
                Logger.Debug($"[Update] 下载重试中: channel={UpdateChannelOptions.ToTag(Channel)} version={Release?.Version} source={p.SourceLabel} received_bytes={p.ReceivedBytes} total_bytes={p.TotalBytes} reason={p.Message} outcome=retrying");
                break;
            case UpdateDownloadStage.SwitchingSource:
                ReceivedBytes = p.ReceivedBytes;
                if (p.TotalBytes > 0) TotalBytes = p.TotalBytes;
                BytesPerSecond = 0;
                var label = string.IsNullOrWhiteSpace(p.SourceLabel)
                    ? ResxLocalizer.Get("Update_RouteAuto", "自动选择（推荐）")
                    : p.SourceLabel;
                StatusMessage = string.Format(ResxLocalizer.Get("Update_SwitchingSource", "已切换到 {0}"), label);
                Logger.Info($"[Update] 下载线路已切换（界面）: channel={UpdateChannelOptions.ToTag(Channel)} version={Release?.Version} label={label} source_index={p.SourceIndex} received_bytes={p.ReceivedBytes} total_bytes={p.TotalBytes} outcome=switched");
                break;
            case UpdateDownloadStage.Completed:
                Logger.Debug($"[Update] 下载完成阶段已到达: channel={UpdateChannelOptions.ToTag(Channel)} version={Release?.Version} received_bytes={p.ReceivedBytes} outcome=completed");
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
            Logger.Info($"[Update] 已通过 Shell 启动安装程序: path={path} outcome=ok");
            return null;
        }
        catch (Exception ex)
        {
            Logger.Error($"[Update] 通过 Shell 启动安装程序失败: path={path} reason={ex.Message} outcome=failed");
            return ex.Message;
        }
    }
}
