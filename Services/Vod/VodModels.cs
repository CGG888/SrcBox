using System.Text.Json.Serialization;

namespace LibmpvIptvClient.Services.Vod;

/// <summary>Wire format of an AppleCMS collection site. Persisted by numeric value: never renumber.</summary>
public enum VodSiteFormat
{
    Json = 0,
    Xml = 1,
    Rss = 2
}

/// <summary>Where the VOD resource dock lives. Persisted by numeric value: never renumber.</summary>
public enum VodDockPosition
{
    Bottom = 0,
    Drawer = 1
}

/// <summary>Result ordering in the dock. Persisted by numeric value: never renumber.</summary>
public enum VodSortMode
{
    Latest = 0,
    Relevance = 1
}

/// <summary>How a VOD title is opened. Persisted by numeric value: never renumber.</summary>
public enum VodPlayMode
{
    /// <summary>Play the smart M3U8 direct link in the built-in mpv.</summary>
    SmartM3u8 = 0,

    /// <summary>Open the site's own player page in the system browser.</summary>
    PlayerPage = 1
}

/// <summary>
/// Douban metadata proxy selection. Persisted by numeric value: never renumber.
/// Legacy public proxy presets stay defined so old files still deserialize, but Normalize()
/// routes them back to Direct.
/// </summary>
public enum DoubanDataProxy
{
    Direct = 0,
    CorsProxyZwei = 1,
    CmliusssTencent = 2,
    CmliusssAli = 3,
    Custom = 4
}

/// <summary>Douban image proxy selection. Persisted by numeric value: never renumber.</summary>
public enum DoubanImageProxy
{
    Direct = 0,
    Img3 = 1,
    CmliusssTencent = 2,
    CmliusssAli = 3,
    Custom = 4
}

/// <summary>A third-party AppleCMS collection site added by the user.</summary>
public sealed class VodSite
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Api { get; set; } = "";
    public VodSiteFormat Format { get; set; } = VodSiteFormat.Json;
    public bool Enabled { get; set; } = true;
    public bool Primary { get; set; }
    /// <summary>Explicitly marked as an adult source; excluded while adult protection is active.</summary>
    public bool IsAdult { get; set; }
    public int Order { get; set; }

    public VodSite Clone() => new()
    {
        Id = Id,
        Name = Name,
        Api = Api,
        Format = Format,
        Enabled = Enabled,
        Primary = Primary,
        IsAdult = IsAdult,
        Order = Order
    };
}

/// <summary>
/// Point-on-demand collection settings. Added after the first release, so every value carries a
/// default and the whole object may be absent from an older user_settings.json (null is tolerated).
/// </summary>
public sealed class VodSettings
{
    public const int MinTimeoutSeconds = 3;
    public const int MaxTimeoutSeconds = 30;
    public const int MinPageSize = 10;
    public const int MaxPageSize = 60;
    public const int MinSkipSeconds = 0;
    public const int MaxSkipSeconds = 600;
    public const int CurrentLegalConsentVersion = 1;

    /// <summary>Master switch. Off by default: upgrading users see no UI change at all.</summary>
    public bool Enabled { get; set; }
    public VodDockPosition DockPosition { get; set; } = VodDockPosition.Bottom;
    public string PrimarySiteId { get; set; } = "";
    public bool OnlyPrimary { get; set; }
    public int PageSize { get; set; } = 20;
    public bool AutoExpand { get; set; }
    public VodSortMode Sort { get; set; } = VodSortMode.Latest;
    /// <summary>Open the site's own player page in the system browser by default; built-in playback is opt-in.</summary>
    public VodPlayMode DefaultPlayMode { get; set; } = VodPlayMode.PlayerPage;
    public bool FallbackEnabled { get; set; } = true;
    public int TimeoutSeconds { get; set; } = 8;

    /// <summary>
    /// When the search box is empty (or cleared), show the primary site's latest releases instead of
    /// leaving the result area empty. Off by default; users opt in explicitly.
    /// </summary>
    public bool ShowPrimaryWhenEmpty { get; set; }

    /// <summary>Keep the queue going: when one episode ends, load the next one automatically. Off by default.</summary>
    public bool AutoNextEpisode { get; set; }

    /// <summary>Version of the legal/risk notice the user accepted. 0 means not accepted.</summary>
    public int LegalConsentVersion { get; set; }

    /// <summary>Seconds skipped at the start of every episode; 0 disables the skip.</summary>
    public int SkipIntroSeconds { get; set; }

    /// <summary>Seconds before the end that count as the credits; 0 disables the skip.</summary>
    public int SkipOutroSeconds { get; set; }

    /// <summary>How Douban metadata requests are routed (direct, public proxy, or custom).</summary>
    public DoubanDataProxy DoubanDataProxy { get; set; } = DoubanDataProxy.Direct;

    /// <summary>Prefix/template for <see cref="DoubanDataProxy.Custom"/>; <c>{url}</c> is substituted when present.</summary>
    public string DoubanDataProxyUrl { get; set; } = "";

    /// <summary>How Douban poster URLs are routed.</summary>
    public DoubanImageProxy DoubanImageProxy { get; set; } = DoubanImageProxy.Direct;

    /// <summary>Prefix/template for <see cref="DoubanImageProxy.Custom"/>.</summary>
    public string DoubanImageProxyUrl { get; set; } = "";

    /// <summary>Route only VOD media playback through an HTTP proxy. Off by default.</summary>
    public bool PlaybackProxyEnabled { get; set; }

    /// <summary>HTTP proxy address (http://[user:password@]host:port) for VOD playback only.</summary>
    public string PlaybackProxyUrl { get; set; } = "";

    /// <summary>When enabled, suspected adult titles and active playback sessions are filtered. The password gates changes only.</summary>
    public bool AdultFilterEnabled { get; set; }
    public string AdultPasswordSalt { get; set; } = "";
    public string AdultPasswordHash { get; set; } = "";
    public int AdultPasswordIterations { get; set; }

    public List<VodSite> Sites { get; set; } = new();

    [JsonIgnore]
    public bool HasEnabledSites => Sites.Any(s => s.Enabled);

    /// <summary>
    /// Effective per-page result count shared by the desktop dock and the web remote: the
    /// "每页结果条数" setting clamped to its supported range. Every list surface must read this
    /// instead of hardcoding a page size so a settings change applies everywhere consistently.
    /// </summary>
    [JsonIgnore]
    public int EffectivePageSize => Math.Clamp(PageSize, MinPageSize, MaxPageSize);

    [JsonIgnore]
    public bool HasLegalConsent => LegalConsentVersion >= CurrentLegalConsentVersion;

    public IReadOnlyList<VodSite> GetEnabledSites() =>
        Sites.Where(s => s.Enabled).OrderBy(s => s.Order).ToList();

    /// <summary>Enabled sources that may be queried under the current adult protection policy.</summary>
    public IReadOnlyList<VodSite> GetAvailableSites() =>
        GetEnabledSites().Where(s => !s.IsAdult || !VodAdultProtection.IsActive(this)).ToList();

    public VodSettings Clone() => new()
    {
        Enabled = Enabled,
        DockPosition = DockPosition,
        PrimarySiteId = PrimarySiteId,
        OnlyPrimary = OnlyPrimary,
        PageSize = PageSize,
        AutoExpand = AutoExpand,
        Sort = Sort,
        DefaultPlayMode = DefaultPlayMode,
        FallbackEnabled = FallbackEnabled,
        TimeoutSeconds = TimeoutSeconds,
        ShowPrimaryWhenEmpty = ShowPrimaryWhenEmpty,
        AutoNextEpisode = AutoNextEpisode,
        LegalConsentVersion = LegalConsentVersion,
        SkipIntroSeconds = SkipIntroSeconds,
        SkipOutroSeconds = SkipOutroSeconds,
        DoubanDataProxy = DoubanDataProxy,
        DoubanDataProxyUrl = DoubanDataProxyUrl,
        DoubanImageProxy = DoubanImageProxy,
        DoubanImageProxyUrl = DoubanImageProxyUrl,
        PlaybackProxyEnabled = PlaybackProxyEnabled,
        PlaybackProxyUrl = PlaybackProxyUrl,
        AdultFilterEnabled = AdultFilterEnabled,
        AdultPasswordSalt = AdultPasswordSalt,
        AdultPasswordHash = AdultPasswordHash,
        AdultPasswordIterations = AdultPasswordIterations,
        Sites = Sites.Select(s => s.Clone()).ToList()
    };

    /// <summary>Clamps values and repairs ids/ordering after loading user input. Never throws.</summary>
    public void Normalize()
    {
        PageSize = Math.Clamp(PageSize, MinPageSize, MaxPageSize);
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds);
        SkipIntroSeconds = Math.Clamp(SkipIntroSeconds, MinSkipSeconds, MaxSkipSeconds);
        SkipOutroSeconds = Math.Clamp(SkipOutroSeconds, MinSkipSeconds, MaxSkipSeconds);
        LegalConsentVersion = Math.Clamp(LegalConsentVersion, 0, CurrentLegalConsentVersion);
        if (!Enum.IsDefined(typeof(DoubanDataProxy), DoubanDataProxy)) DoubanDataProxy = DoubanDataProxy.Direct;
        if (!Enum.IsDefined(typeof(DoubanImageProxy), DoubanImageProxy)) DoubanImageProxy = DoubanImageProxy.Direct;
        // Built-in public proxy presets were removed for privacy/compliance: always route them Direct.
        if (DoubanDataProxy != DoubanDataProxy.Direct && DoubanDataProxy != DoubanDataProxy.Custom)
            DoubanDataProxy = DoubanDataProxy.Direct;
        if (DoubanImageProxy != DoubanImageProxy.Direct && DoubanImageProxy != DoubanImageProxy.Custom)
            DoubanImageProxy = DoubanImageProxy.Direct;
        DoubanDataProxyUrl = (DoubanDataProxyUrl ?? "").Trim();
        DoubanImageProxyUrl = (DoubanImageProxyUrl ?? "").Trim();
        PlaybackProxyUrl = (PlaybackProxyUrl ?? "").Trim();
        Sites ??= new List<VodSite>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = 0;
        foreach (var site in Sites)
        {
            site.Id = string.IsNullOrWhiteSpace(site.Id) ? Guid.NewGuid().ToString("N") : site.Id.Trim();
            if (!seen.Add(site.Id)) site.Id = Guid.NewGuid().ToString("N");
            site.Name = (site.Name ?? "").Trim();
            site.Api = (site.Api ?? "").Trim();
            site.Order = order++;
        }

        var primary = Sites.FirstOrDefault(s => s.Primary) ?? Sites.FirstOrDefault(s => s.Id == PrimarySiteId);
        foreach (var site in Sites) site.Primary = ReferenceEquals(site, primary);
        PrimarySiteId = primary?.Id ?? "";
    }
}
