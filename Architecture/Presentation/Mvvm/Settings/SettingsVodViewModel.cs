using System.Collections.ObjectModel;
using System.ComponentModel;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

/// <summary>Editable row for one collection site in the settings table.</summary>
public sealed class VodSiteRow : ObservableObject
{
    private string _id = "";
    private string _name = "";
    private string _api = "";
    private int _formatIndex;
    private bool _enabled = true;
    private bool _primary;
    private bool _isAdult;

    public string Id { get => _id; set => SetProperty(ref _id, value); }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Api { get => _api; set => SetProperty(ref _api, value); }
    public int FormatIndex { get => _formatIndex; set => SetProperty(ref _formatIndex, value); }
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    public bool Primary { get => _primary; set => SetProperty(ref _primary, value); }
    public bool IsAdult { get => _isAdult; set => SetProperty(ref _isAdult, value); }

    public VodSiteFormat Format => (VodSiteFormat)Math.Clamp(FormatIndex, 0, (int)VodSiteFormat.Rss);

    public static VodSiteRow FromSite(VodSite site) => new()
    {
        Id = site.Id,
        Name = site.Name,
        Api = site.Api,
        FormatIndex = (int)site.Format,
        Enabled = site.Enabled,
        Primary = site.Primary,
        IsAdult = site.IsAdult
    };

    public VodSite ToSite(int order) => new()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("N") : Id,
        Name = (Name ?? "").Trim(),
        Api = (Api ?? "").Trim(),
        Format = Format,
        Enabled = Enabled,
        Primary = Primary,
        IsAdult = IsAdult,
        Order = order
    };
}

/// <summary>
/// View model behind the 点播 (VOD) settings tab. It owns an editable copy of the site list and
/// converts it back to a <see cref="VodSettings"/> only on save, so 取消/恢复默认 behave like the
/// other tabs (the window works on a detached snapshot).
/// </summary>
public sealed class SettingsVodViewModel : ViewModelBase
{
    /// <summary>Options rendered by the "每页结果条数" combo box.</summary>
    public static readonly int[] PageSizeOptions = { 10, 20, 40, 60 };
    public static readonly int[] TimeoutOptions = { 5, 8, 12, 20, 30 };

    private bool _enabled;
    private int _dockPositionIndex;
    private int _pageSizeIndex = 1;
    private bool _autoExpand;
    private bool _onlyPrimary;
    private bool _showPrimaryWhenEmpty;
    private int _sortIndex;
    private int _playModeIndex = (int)VodPlayMode.PlayerPage;
    private bool _fallbackEnabled = true;
    private bool _autoNextEpisode;
    private int _timeoutIndex = 1;
    private int _doubanDataProxyIndex;
    private string _doubanDataProxyUrl = "";
    private int _doubanImageProxyIndex;
    private string _doubanImageProxyUrl = "";
    private bool _playbackProxyEnabled;
    private string _playbackProxyUrl = "";
    private bool _adultFilterEnabled;
    private string _adultPasswordSalt = "";
    private string _adultPasswordHash = "";
    private int _adultPasswordIterations;
    private bool _legalConsentAccepted;
    private string _statusText = "";
    private bool _isTesting;

    public SettingsVodViewModel()
    {
        Sites.CollectionChanged += (_, e) =>
        {
            if (e.OldItems != null)
                foreach (VodSiteRow row in e.OldItems) row.PropertyChanged -= OnRowPropertyChanged;
            if (e.NewItems != null)
                foreach (VodSiteRow row in e.NewItems) row.PropertyChanged += OnRowPropertyChanged;
            OnPropertyChanged(nameof(HasSites));
        };
    }

    public ObservableCollection<VodSiteRow> Sites { get; } = new();
    public bool HasSites => Sites.Count > 0;

    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    public int DockPositionIndex { get => _dockPositionIndex; set => SetProperty(ref _dockPositionIndex, value); }
    public int PageSizeIndex { get => _pageSizeIndex; set => SetProperty(ref _pageSizeIndex, value); }
    public bool AutoExpand { get => _autoExpand; set => SetProperty(ref _autoExpand, value); }
    public bool OnlyPrimary { get => _onlyPrimary; set => SetProperty(ref _onlyPrimary, value); }
    public bool ShowPrimaryWhenEmpty { get => _showPrimaryWhenEmpty; set => SetProperty(ref _showPrimaryWhenEmpty, value); }
    public int SortIndex { get => _sortIndex; set => SetProperty(ref _sortIndex, value); }
    public int PlayModeIndex { get => _playModeIndex; set => SetProperty(ref _playModeIndex, value); }
    public bool FallbackEnabled { get => _fallbackEnabled; set => SetProperty(ref _fallbackEnabled, value); }
    public bool AutoNextEpisode { get => _autoNextEpisode; set => SetProperty(ref _autoNextEpisode, value); }
    public int TimeoutIndex { get => _timeoutIndex; set => SetProperty(ref _timeoutIndex, value); }
    public int DoubanDataProxyIndex { get => _doubanDataProxyIndex; set => SetProperty(ref _doubanDataProxyIndex, value); }
    public string DoubanDataProxyUrl { get => _doubanDataProxyUrl; set => SetProperty(ref _doubanDataProxyUrl, value ?? ""); }
    public int DoubanImageProxyIndex { get => _doubanImageProxyIndex; set => SetProperty(ref _doubanImageProxyIndex, value); }
    public string DoubanImageProxyUrl { get => _doubanImageProxyUrl; set => SetProperty(ref _doubanImageProxyUrl, value ?? ""); }
    public bool PlaybackProxyEnabled { get => _playbackProxyEnabled; set => SetProperty(ref _playbackProxyEnabled, value); }
    public string PlaybackProxyUrl { get => _playbackProxyUrl; set => SetProperty(ref _playbackProxyUrl, value ?? ""); }
    public bool AdultFilterEnabled => _adultFilterEnabled;
    public bool AdultFilterConfigured => _adultFilterEnabled && VodAdultProtection.IsCredentialValid(BuildAdultCredential());
    public bool LegalConsentAccepted { get => _legalConsentAccepted; set => SetProperty(ref _legalConsentAccepted, value); }
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    public bool IsTesting { get => _isTesting; set => SetProperty(ref _isTesting, value); }

    public void LoadFrom(VodSettings? settings)
    {
        var source = (settings ?? new VodSettings()).Clone();
        source.Normalize();

        Sites.Clear();
        foreach (var site in source.GetEnabledSites().Concat(source.Sites.Where(s => !s.Enabled)).OrderBy(s => s.Order))
            Sites.Add(VodSiteRow.FromSite(site));

        Enabled = source.Enabled;
        DockPositionIndex = (int)source.DockPosition;
        PageSizeIndex = Math.Max(0, Array.IndexOf(PageSizeOptions, source.PageSize));
        AutoExpand = source.AutoExpand;
        OnlyPrimary = source.OnlyPrimary;
        ShowPrimaryWhenEmpty = source.ShowPrimaryWhenEmpty;
        SortIndex = (int)source.Sort;
        PlayModeIndex = (int)source.DefaultPlayMode;
        FallbackEnabled = source.FallbackEnabled;
        AutoNextEpisode = source.AutoNextEpisode;
        TimeoutIndex = Math.Max(0, Array.IndexOf(TimeoutOptions, source.TimeoutSeconds));
        // Only Direct (0) and Custom (1) are offered in the UI.
        DoubanDataProxyIndex = source.DoubanDataProxy == DoubanDataProxy.Custom ? 1 : 0;
        DoubanDataProxyUrl = source.DoubanDataProxyUrl;
        DoubanImageProxyIndex = source.DoubanImageProxy == DoubanImageProxy.Custom ? 1 : 0;
        DoubanImageProxyUrl = source.DoubanImageProxyUrl;
        PlaybackProxyEnabled = source.PlaybackProxyEnabled;
        PlaybackProxyUrl = source.PlaybackProxyUrl;
        _adultFilterEnabled = source.AdultFilterEnabled;
        _adultPasswordSalt = source.AdultPasswordSalt ?? "";
        _adultPasswordHash = source.AdultPasswordHash ?? "";
        _adultPasswordIterations = source.AdultPasswordIterations;
        OnPropertyChanged(nameof(AdultFilterEnabled));
        OnPropertyChanged(nameof(AdultFilterConfigured));
        LegalConsentAccepted = source.HasLegalConsent;
        StatusText = "";
        Logger.Debug($"[Settings] 点播表单已加载: section=vod enabled={Enabled} sites={Sites.Count} enabled_sites={Sites.Count(s => s.Enabled)} primary={source.PrimarySiteId} page_size={source.PageSize} timeout_sec={source.TimeoutSeconds} adult_filter={_adultFilterEnabled} legal_consent={LegalConsentAccepted} playback_proxy={PlaybackProxyEnabled}");
    }

    public VodSettings BuildSaveConfig()
    {
        var settings = new VodSettings
        {
            Enabled = Enabled,
            DockPosition = (VodDockPosition)Math.Clamp(DockPositionIndex, 0, 1),
            OnlyPrimary = OnlyPrimary,
            ShowPrimaryWhenEmpty = ShowPrimaryWhenEmpty,
            PageSize = PageSizeOptions[Math.Clamp(PageSizeIndex, 0, PageSizeOptions.Length - 1)],
            AutoExpand = AutoExpand,
            Sort = (VodSortMode)Math.Clamp(SortIndex, 0, 1),
            DefaultPlayMode = (VodPlayMode)Math.Clamp(PlayModeIndex, 0, 1),
            FallbackEnabled = FallbackEnabled,
            AutoNextEpisode = AutoNextEpisode,
            LegalConsentVersion = LegalConsentAccepted ? VodSettings.CurrentLegalConsentVersion : 0,
            TimeoutSeconds = TimeoutOptions[Math.Clamp(TimeoutIndex, 0, TimeoutOptions.Length - 1)],
            DoubanDataProxy = Math.Clamp(DoubanDataProxyIndex, 0, 1) == 1 ? DoubanDataProxy.Custom : DoubanDataProxy.Direct,
            DoubanDataProxyUrl = (DoubanDataProxyUrl ?? "").Trim(),
            DoubanImageProxy = Math.Clamp(DoubanImageProxyIndex, 0, 1) == 1 ? DoubanImageProxy.Custom : DoubanImageProxy.Direct,
            DoubanImageProxyUrl = (DoubanImageProxyUrl ?? "").Trim(),
            PlaybackProxyEnabled = PlaybackProxyEnabled,
            PlaybackProxyUrl = VodPlaybackProxy.TryNormalize(PlaybackProxyUrl, out var normalizedProxy)
                ? normalizedProxy
                : (PlaybackProxyUrl ?? "").Trim(),
            AdultFilterEnabled = _adultFilterEnabled,
            AdultPasswordSalt = _adultPasswordSalt,
            AdultPasswordHash = _adultPasswordHash,
            AdultPasswordIterations = _adultPasswordIterations
        };

        for (int i = 0; i < Sites.Count; i++) settings.Sites.Add(Sites[i].ToSite(i));
        settings.PrimarySiteId = settings.Sites.FirstOrDefault(s => s.Primary)?.Id ?? "";
        settings.Normalize();
        Logger.Info($"[Settings] 点播设置已写入: section=vod enabled={settings.Enabled} sites={settings.Sites.Count} enabled_sites={settings.Sites.Count(s => s.Enabled)} primary={settings.PrimarySiteId} page_size={settings.PageSize} timeout_sec={settings.TimeoutSeconds} legal_consent={settings.HasLegalConsent} adult_filter={settings.AdultFilterEnabled} douban_data_proxy={settings.DoubanDataProxy} douban_image_proxy={settings.DoubanImageProxy} playback_proxy={settings.PlaybackProxyEnabled} outcome=ok");
        return settings;
    }

    VodSettings BuildAdultCredential() => new()
    {
        AdultFilterEnabled = _adultFilterEnabled,
        AdultPasswordSalt = _adultPasswordSalt,
        AdultPasswordHash = _adultPasswordHash,
        AdultPasswordIterations = _adultPasswordIterations
    };

    void SetAdultCredential(VodSettings source)
    {
        _adultFilterEnabled = source.AdultFilterEnabled;
        _adultPasswordSalt = source.AdultPasswordSalt;
        _adultPasswordHash = source.AdultPasswordHash;
        _adultPasswordIterations = source.AdultPasswordIterations;
        OnPropertyChanged(nameof(AdultFilterEnabled));
        OnPropertyChanged(nameof(AdultFilterConfigured));
    }

    /// <summary>Enables filtering only after a policy-compliant password was entered twice.</summary>
    public bool TryEnableAdultFilter(string password, string confirmation, out string? error)
    {
        error = null;
        if (_adultFilterEnabled)
        {
            Logger.Debug("[Settings] 启用成人内容过滤被跳过: adult_filter=already_enabled outcome=noop");
            return true;
        }
        if (VodAdultProtection.ValidateNewPassword(password) is { } rule)
        {
            error = Localizer.S("Vod_Settings_ErrAdultPasswordRule", "密码需为 8–128 个字符，且两次输入必须一致");
            Logger.Warn($"[Settings] 成人内容过滤密码不符合规则: reason=password_rule outcome=failed");
            return false;
        }
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            error = Localizer.S("Vod_Settings_ErrAdultPasswordMismatch", "两次输入的密码不一致");
            Logger.Warn("[Settings] 成人内容过滤密码两次输入不一致: reason=password_mismatch outcome=failed");
            return false;
        }
        var next = new VodSettings();
        VodAdultProtection.SetPassword(next, password);
        SetAdultCredential(next);
        Logger.Info("[Settings] 成人内容过滤已启用: adult_filter=enabled outcome=ok");
        return true;
    }

    public bool TryDisableAdultFilter(string currentPassword, out string? error)
    {
        error = null;
        if (!_adultFilterEnabled)
        {
            Logger.Debug("[Settings] 关闭成人内容过滤被跳过: adult_filter=already_disabled outcome=noop");
            return true;
        }
        var credential = BuildAdultCredential();
        if (!VodAdultProtection.VerifyPassword(credential, currentPassword))
        {
            error = Localizer.S("Vod_Settings_ErrAdultPasswordWrong", "当前密码不正确");
            Logger.Warn("[Settings] 关闭成人内容过滤失败: reason=wrong_current_password outcome=failed");
            return false;
        }
        VodAdultProtection.Disable(credential);
        SetAdultCredential(credential);
        Logger.Info("[Settings] 成人内容过滤已关闭: adult_filter=disabled outcome=ok");
        return true;
    }

    public bool TryChangeAdultPassword(string currentPassword, string newPassword, string confirmation, out string? error)
    {
        error = null;
        if (!_adultFilterEnabled)
        {
            Logger.Warn("[Settings] 修改成人内容过滤密码失败: reason=filter_not_enabled outcome=failed");
            return false;
        }
        var credential = BuildAdultCredential();
        if (!VodAdultProtection.VerifyPassword(credential, currentPassword))
        {
            error = Localizer.S("Vod_Settings_ErrAdultPasswordWrong", "当前密码不正确");
            Logger.Warn("[Settings] 修改成人内容过滤密码失败: reason=wrong_current_password outcome=failed");
            return false;
        }
        if (VodAdultProtection.ValidateNewPassword(newPassword) is not null
            || !string.Equals(newPassword, confirmation, StringComparison.Ordinal))
        {
            error = Localizer.S("Vod_Settings_ErrAdultNewPasswordRule", "新密码需为 8–128 个字符，且两次输入必须一致");
            Logger.Warn("[Settings] 修改成人内容过滤密码失败: reason=new_password_rule outcome=failed");
            return false;
        }
        VodAdultProtection.SetPassword(credential, newPassword);
        SetAdultCredential(credential);
        Logger.Info("[Settings] 成人内容过滤密码已修改: adult_filter=enabled outcome=ok");
        return true;
    }

    public void AddSite()
    {
        var row = new VodSiteRow
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = Localizer.S("Vod_Settings_NewSiteName", "新采集站"),
            Api = "",
            Enabled = true,
            Primary = Sites.Count == 0
        };
        Sites.Add(row);
        StatusText = "";
        Logger.Info($"[Settings] 已添加点播采集站: section=vod site_id={row.Id} name={row.Name} primary={row.Primary} sites={Sites.Count} outcome=ok");
    }

    public void RemoveSite(VodSiteRow? row)
    {
        if (row == null)
        {
            Logger.Debug("[Settings] 移除点播采集站被跳过: section=vod reason=no_row outcome=noop");
            return;
        }
        var wasPrimary = row.Primary;
        Sites.Remove(row);
        if (wasPrimary) SetPrimary(Sites.FirstOrDefault());
        StatusText = "";
        Logger.Info($"[Settings] 已移除点播采集站: section=vod site_id={row.Id} name={row.Name} was_primary={wasPrimary} sites={Sites.Count} outcome=ok");
    }

    public void MoveSite(VodSiteRow? row, int delta)
    {
        if (row == null)
        {
            Logger.Debug($"[Settings] 点播采集站排序被跳过: section=vod delta={delta} reason=no_row outcome=noop");
            return;
        }
        int index = Sites.IndexOf(row);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= Sites.Count)
        {
            Logger.Debug($"[Settings] 点播采集站排序越界: section=vod site_id={row.Id} from={index} delta={delta} target={target} outcome=noop");
            return;
        }
        Sites.Move(index, target);
        Logger.Debug($"[Settings] 点播采集站已移动: section=vod site_id={row.Id} name={row.Name} from={index} to={target}");
    }

    public void SetPrimary(VodSiteRow? row)
    {
        foreach (var site in Sites) site.Primary = ReferenceEquals(site, row);
    }

    /// <summary>Returns a user-facing problem description, or null when the draft can be saved.</summary>
    public string? Validate()
    {
        if (_adultFilterEnabled && !VodAdultProtection.IsCredentialValid(BuildAdultCredential()))
        {
            var error = Localizer.S("Vod_Settings_ErrAdultCredential", "成人内容过滤已启用但密码配置无效，请重新启用并设置密码");
            Logger.Warn($"[Settings] 点播设置校验失败: section=vod field=adult_credential reason={error} outcome=invalid");
            return error;
        }
        if (Enabled && !LegalConsentAccepted)
        {
            var error = Localizer.S("Vod_Settings_ErrConsent", "启用点播前请先阅读并同意风险须知");
            Logger.Warn($"[Settings] 点播设置校验失败: section=vod field=legal_consent reason={error} outcome=invalid");
            return error;
        }
        foreach (var row in Sites.Where(r => r.Enabled))
        {
            if (string.IsNullOrWhiteSpace(row.Name))
            {
                var error = Localizer.S("Vod_Settings_ErrName", "请填写采集站名称");
                Logger.Warn($"[Settings] 点播设置校验失败: section=vod field=site_name site_id={row.Id} reason={error} outcome=invalid");
                return error;
            }
            if (!Uri.TryCreate((row.Api ?? "").Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                var error = Localizer.S("Vod_Settings_ErrApi", "接口地址必须是 http/https 链接");
                Logger.Warn($"[Settings] 点播设置校验失败: section=vod field=site_api site_id={row.Id} name={row.Name} api={row.Api} reason={error} outcome=invalid");
                return error;
            }
        }
        if (Math.Clamp(DoubanDataProxyIndex, 0, 1) == 1
            && !DoubanProxyResolver.IsValidCustomProxyUrl(DoubanDataProxyUrl))
        {
            var error = Localizer.S("Vod_Settings_ErrDoubanDataProxy", "自定义豆瓣资料代理地址必须是 http/https 链接");
            Logger.Warn($"[Settings] 点播设置校验失败: section=vod field=douban_data_proxy url={DoubanDataProxyUrl} reason={error} outcome=invalid");
            return error;
        }
        if (Math.Clamp(DoubanImageProxyIndex, 0, 1) == 1
            && !DoubanProxyResolver.IsValidCustomProxyUrl(DoubanImageProxyUrl))
        {
            var error = Localizer.S("Vod_Settings_ErrDoubanImageProxy", "自定义豆瓣图片代理地址必须是 http/https 链接");
            Logger.Warn($"[Settings] 点播设置校验失败: section=vod field=douban_image_proxy url={DoubanImageProxyUrl} reason={error} outcome=invalid");
            return error;
        }
        if (PlaybackProxyEnabled && !VodPlaybackProxy.TryNormalize(PlaybackProxyUrl, out _))
        {
            var error = Localizer.S("Vod_Settings_ErrPlaybackProxy", "请填写有效的 HTTP 代理地址，例如 http://127.0.0.1:7890");
            Logger.Warn($"[Settings] 点播设置校验失败: section=vod field=playback_proxy url={PlaybackProxyUrl} reason={error} outcome=invalid");
            return error;
        }
        Logger.Debug($"[Settings] 点播设置校验通过: section=vod enabled={Enabled} sites={Sites.Count} outcome=valid");
        return null;
    }

    public async Task TestSiteAsync(VodSiteRow? row)
    {
        if (row == null || IsTesting)
        {
            Logger.Debug($"[Settings] 点播采集站测试被跳过: section=vod reason={(row == null ? "no_row" : "already_testing")} outcome=noop");
            return;
        }
        IsTesting = true;
        StatusText = Localizer.S("Vod_Settings_Testing", "正在测试…");
        var timeoutSec = TimeoutOptions[Math.Clamp(TimeoutIndex, 0, TimeoutOptions.Length - 1)];
        Logger.Info($"[Settings] 点播采集站测试开始: section=vod site_id={row.Id} name={row.Name} api={row.Api} timeout_sec={timeoutSec}");
        try
        {
            var result = await VodSiteProbe.TestAsync(row.ToSite(0), timeoutSec);
            StatusText = result.Ok
                ? string.Format(Localizer.S("Vod_Settings_TestOk", "已连接，返回 {0} 条数据"), result.ItemCount)
                : string.Format(Localizer.S("Vod_Settings_TestFail", "连接失败：{0}"), result.Message);
            if (result.Ok)
                Logger.Info($"[Settings] 点播采集站测试成功: section=vod site_id={row.Id} name={row.Name} api={row.Api} items={result.ItemCount} outcome=ok");
            else
                Logger.Warn($"[Settings] 点播采集站测试失败: section=vod site_id={row.Id} name={row.Name} api={row.Api} reason={result.Message} outcome=failed");
        }
        finally
        {
            IsTesting = false;
        }
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(VodSiteRow.Primary)) return;
        if (sender is VodSiteRow row && row.Primary) SetPrimary(row);
    }
}
