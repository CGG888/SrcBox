using System.Collections.ObjectModel;
using System.ComponentModel;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Vod;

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
    private string _parseInterfaceUrl = "";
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
    public string ParseInterfaceUrl { get => _parseInterfaceUrl; set => SetProperty(ref _parseInterfaceUrl, value ?? ""); }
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
        ParseInterfaceUrl = source.ParseInterfaceUrl;
        _adultFilterEnabled = source.AdultFilterEnabled;
        _adultPasswordSalt = source.AdultPasswordSalt ?? "";
        _adultPasswordHash = source.AdultPasswordHash ?? "";
        _adultPasswordIterations = source.AdultPasswordIterations;
        OnPropertyChanged(nameof(AdultFilterEnabled));
        OnPropertyChanged(nameof(AdultFilterConfigured));
        LegalConsentAccepted = source.HasLegalConsent;
        StatusText = "";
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
            ParseInterfaceUrl = VodParseInterface.TryNormalize(ParseInterfaceUrl, out var normalizedParse)
                ? normalizedParse
                : (ParseInterfaceUrl ?? "").Trim(),
            AdultFilterEnabled = _adultFilterEnabled,
            AdultPasswordSalt = _adultPasswordSalt,
            AdultPasswordHash = _adultPasswordHash,
            AdultPasswordIterations = _adultPasswordIterations
        };

        for (int i = 0; i < Sites.Count; i++) settings.Sites.Add(Sites[i].ToSite(i));
        settings.PrimarySiteId = settings.Sites.FirstOrDefault(s => s.Primary)?.Id ?? "";
        settings.Normalize();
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
        if (_adultFilterEnabled) return true;
        if (VodAdultProtection.ValidateNewPassword(password) is { } rule)
        {
            error = Localizer.S("Vod_Settings_ErrAdultPasswordRule", "密码需为 8–128 个字符，且两次输入必须一致");
            return false;
        }
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            error = Localizer.S("Vod_Settings_ErrAdultPasswordMismatch", "两次输入的密码不一致");
            return false;
        }
        var next = new VodSettings();
        VodAdultProtection.SetPassword(next, password);
        SetAdultCredential(next);
        return true;
    }

    public bool TryDisableAdultFilter(string currentPassword, out string? error)
    {
        error = null;
        if (!_adultFilterEnabled) return true;
        var credential = BuildAdultCredential();
        if (!VodAdultProtection.VerifyPassword(credential, currentPassword))
        {
            error = Localizer.S("Vod_Settings_ErrAdultPasswordWrong", "当前密码不正确");
            return false;
        }
        VodAdultProtection.Disable(credential);
        SetAdultCredential(credential);
        return true;
    }

    public bool TryChangeAdultPassword(string currentPassword, string newPassword, string confirmation, out string? error)
    {
        error = null;
        if (!_adultFilterEnabled) return false;
        var credential = BuildAdultCredential();
        if (!VodAdultProtection.VerifyPassword(credential, currentPassword))
        {
            error = Localizer.S("Vod_Settings_ErrAdultPasswordWrong", "当前密码不正确");
            return false;
        }
        if (VodAdultProtection.ValidateNewPassword(newPassword) is not null
            || !string.Equals(newPassword, confirmation, StringComparison.Ordinal))
        {
            error = Localizer.S("Vod_Settings_ErrAdultNewPasswordRule", "新密码需为 8–128 个字符，且两次输入必须一致");
            return false;
        }
        VodAdultProtection.SetPassword(credential, newPassword);
        SetAdultCredential(credential);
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
    }

    public void RemoveSite(VodSiteRow? row)
    {
        if (row == null) return;
        var wasPrimary = row.Primary;
        Sites.Remove(row);
        if (wasPrimary) SetPrimary(Sites.FirstOrDefault());
        StatusText = "";
    }

    public void MoveSite(VodSiteRow? row, int delta)
    {
        if (row == null) return;
        int index = Sites.IndexOf(row);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= Sites.Count) return;
        Sites.Move(index, target);
    }

    public void SetPrimary(VodSiteRow? row)
    {
        foreach (var site in Sites) site.Primary = ReferenceEquals(site, row);
    }

    /// <summary>Returns a user-facing problem description, or null when the draft can be saved.</summary>
    public string? Validate()
    {
        if (_adultFilterEnabled && !VodAdultProtection.IsCredentialValid(BuildAdultCredential()))
            return Localizer.S("Vod_Settings_ErrAdultCredential", "成人内容过滤已启用但密码配置无效，请重新启用并设置密码");
        if (Enabled && !LegalConsentAccepted)
            return Localizer.S("Vod_Settings_ErrConsent", "启用点播前请先阅读并同意风险须知");
        foreach (var row in Sites.Where(r => r.Enabled))
        {
            if (string.IsNullOrWhiteSpace(row.Name)) return Localizer.S("Vod_Settings_ErrName", "请填写采集站名称");
            if (!Uri.TryCreate((row.Api ?? "").Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return Localizer.S("Vod_Settings_ErrApi", "接口地址必须是 http/https 链接");
        }
        if (Math.Clamp(DoubanDataProxyIndex, 0, 1) == 1
            && !DoubanProxyResolver.IsValidCustomProxyUrl(DoubanDataProxyUrl))
            return Localizer.S("Vod_Settings_ErrDoubanDataProxy", "自定义豆瓣资料代理地址必须是 http/https 链接");
        if (Math.Clamp(DoubanImageProxyIndex, 0, 1) == 1
            && !DoubanProxyResolver.IsValidCustomProxyUrl(DoubanImageProxyUrl))
            return Localizer.S("Vod_Settings_ErrDoubanImageProxy", "自定义豆瓣图片代理地址必须是 http/https 链接");
        if (PlaybackProxyEnabled && !VodPlaybackProxy.TryNormalize(PlaybackProxyUrl, out _))
            return Localizer.S("Vod_Settings_ErrPlaybackProxy", "请填写有效的 HTTP 代理地址，例如 http://127.0.0.1:7890");
        if (!string.IsNullOrWhiteSpace(ParseInterfaceUrl) && !VodParseInterface.TryNormalize(ParseInterfaceUrl, out _))
            return Localizer.S("Vod_Settings_ErrParseInterface", "请填写有效的解析接口地址，例如 https://example.com/?url=");
        return null;
    }

    public async Task TestSiteAsync(VodSiteRow? row)
    {
        if (row == null || IsTesting) return;
        IsTesting = true;
        StatusText = Localizer.S("Vod_Settings_Testing", "正在测试…");
        try
        {
            var result = await VodSiteProbe.TestAsync(row.ToSite(0), TimeoutOptions[Math.Clamp(TimeoutIndex, 0, TimeoutOptions.Length - 1)]);
            StatusText = result.Ok
                ? string.Format(Localizer.S("Vod_Settings_TestOk", "已连接，返回 {0} 条数据"), result.ItemCount)
                : string.Format(Localizer.S("Vod_Settings_TestFail", "连接失败：{0}"), result.Message);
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
