using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Vod;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod
{
    /// <summary>One playback source in the detail window, including its live latency/speed probe state.</summary>
    public sealed class VodDetailSource : ObservableObject
    {
        string _testState = "idle";
        int _latencyMs;
        double _bytesPerSecond;
        string _testError = string.Empty;

        public VodDetailSource(VodSourceRef reference, bool selected)
        {
            Ref = reference;
            Name = string.IsNullOrWhiteSpace(reference.SiteName) ? "?" : reference.SiteName;
            IsPrimary = reference.IsPrimarySite;
            IsSelected = selected;
        }

        public VodSourceRef Ref { get; }
        public string Name { get; }
        public bool IsPrimary { get; }
        public bool IsSelected { get; set; }

        public bool IsTesting => _testState == "testing";
        public bool CanTest => _testState != "testing";
        public bool HasTestResult => _testState == "done";
        public bool TestFailed => _testState == "failed";
        public bool IsIdle => _testState == "idle";
        public string TestButtonText => _testState == "testing"
            ? ResxLocalizer.Get("Vod_Detail_Testing", "测试中…")
            : _testState == "idle"
                ? ResxLocalizer.Get("Vod_Detail_Test", "测试")
                : ResxLocalizer.Get("Vod_Detail_Retest", "重测");
        public string LatencyText => _testState == "done" ? VodSourceTester.FormatLatency(_latencyMs) : "—";
        public string SpeedText => _testState == "done" ? VodSourceTester.FormatSpeed(_bytesPerSecond) : "—";
        public string LatencyQuality => VodSourceTester.LatencyQuality(_latencyMs);
        public string SpeedQuality => VodSourceTester.SpeedQuality(_bytesPerSecond);
        public string IdleText => ResxLocalizer.Get("Vod_Detail_TestIdle", "未测试");
        public string TestingText => ResxLocalizer.Get("Vod_Detail_Testing", "测试中…");
        public string ErrorText => string.Format(
            ResxLocalizer.Get("Vod_Detail_TestFailed", "测试失败：{0}"),
            DescribeError(_testError));

        public void MarkTesting()
        {
            _testState = "testing";
            NotifyTestChanged();
        }

        public void ApplyResult(VodSourceTestResult result)
        {
            _latencyMs = result.LatencyMs;
            _bytesPerSecond = result.BytesPerSecond;
            _testError = result.Error ?? string.Empty;
            _testState = result.Ok ? "done" : "failed";
            NotifyTestChanged();
        }

        void NotifyTestChanged()
        {
            OnPropertyChanged(nameof(IsTesting));
            OnPropertyChanged(nameof(CanTest));
            OnPropertyChanged(nameof(HasTestResult));
            OnPropertyChanged(nameof(TestFailed));
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(TestButtonText));
            OnPropertyChanged(nameof(LatencyText));
            OnPropertyChanged(nameof(SpeedText));
            OnPropertyChanged(nameof(LatencyQuality));
            OnPropertyChanged(nameof(SpeedQuality));
            OnPropertyChanged(nameof(ErrorText));
        }

        static string DescribeError(string error)
        {
            if (string.IsNullOrWhiteSpace(error)) return string.Empty;
            if (string.Equals(error, "timeout", StringComparison.OrdinalIgnoreCase))
                return ResxLocalizer.Get("Vod_Detail_TestTimeout", "超时");
            if (string.Equals(error, "unavailable", StringComparison.OrdinalIgnoreCase))
                return ResxLocalizer.Get("Vod_Detail_TestUnavailable", "来源不可用");
            if (error.StartsWith("http ", StringComparison.OrdinalIgnoreCase)) return "HTTP " + error.Substring(5);
            return error;
        }
    }

    /// <summary>One episode button; index is 0-based inside the selected line.</summary>
    public sealed class VodDetailEpisode
    {
        public VodDetailEpisode(int index, string name)
        {
            Index = index;
            Name = string.IsNullOrWhiteSpace(name) ? (index + 1).ToString() : name;
        }

        public int Index { get; }
        public string Name { get; }
    }

    /// <summary>What the dialog asks the host to play once the user pressed the primary button.</summary>
    public sealed record VodPlaybackRequest(VodItem Detail, VodSourceRef Source, int LineIndex, int EpisodeIndex, bool OpenInBrowser);

    /// <summary>
    /// Presentation logic of the detail dialog: sources, lines, episodes, resume hint and the
    /// async switch between sites. No WPF type is referenced so the flow is unit testable.
    /// </summary>
    public sealed class VodDetailViewModel : ObservableObject
    {
        readonly VodAggregator _aggregator;
        readonly VodResumeStore _resume;
        readonly Func<VodSettings?> _settingsProvider;
        readonly string? _preferredSiteId;

        readonly List<VodEpisodeGroup> _groups = new();
        CancellationTokenSource? _load;

        VodItem _detail;
        VodDetailSource? _selectedSource;
        int _selectedLineIndex;
        VodDetailEpisode? _selectedEpisode;
        bool _isBusy;
        bool _isTestingAll;
        string _statusText = string.Empty;
        string _resumeHint = string.Empty;

        public VodDetailViewModel(
            VodItem item,
            VodAggregator aggregator,
            VodResumeStore resume,
            Func<VodSettings?>? settingsProvider = null,
            string? preferredSiteId = null)
        {
            Item = item ?? throw new ArgumentNullException(nameof(item));
            _aggregator = aggregator ?? throw new ArgumentNullException(nameof(aggregator));
            _resume = resume ?? throw new ArgumentNullException(nameof(resume));
            _settingsProvider = settingsProvider ?? (() => AppSettings.Current.Vod);
            _preferredSiteId = preferredSiteId;
            _detail = item;

            PlayCommand = new RelayCommand(() => Play(openInBrowser: false), () => CanPlay);
            OpenInBrowserCommand = new RelayCommand(() => Play(openInBrowser: true), () => CanPlay);
            RefreshCommand = new RelayCommand(() => _ = ReloadCurrentSourceAsync());
            TestSourceCommand = new RelayCommand<VodDetailSource>(source => { if (source != null) _ = TestSourceAsync(source); });
            TestAllCommand = new RelayCommand(() => _ = TestAllSourcesAsync(), () => !IsTestingAll && Sources.Count > 0);
        }

        /// <summary>Raised when the user asked to play; the host owns the actual playback.</summary>
        public event Action<VodPlaybackRequest>? PlayRequested;

        public VodItem Item { get; }

        public ObservableCollection<VodDetailSource> Sources { get; } = new();

        public ObservableCollection<string> Lines { get; } = new();

        public ObservableCollection<VodDetailEpisode> Episodes { get; } = new();

        public ICommand PlayCommand { get; }
        public ICommand OpenInBrowserCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand TestSourceCommand { get; }
        public ICommand TestAllCommand { get; }

        public bool IsTestingAll
        {
            get => _isTestingAll;
            private set
            {
                if (!SetProperty(ref _isTestingAll, value)) return;
                OnPropertyChanged(nameof(TestAllText));
                (TestAllCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        public string TestAllText => IsTestingAll
            ? ResxLocalizer.Get("Vod_Detail_Testing", "测试中…")
            : ResxLocalizer.Get("Vod_Detail_TestAll", "全部测试");
        public string SourceHintText => ResxLocalizer.Get("Vod_Detail_SourceHint", "切换片源，可先测速再决定");
        public string LineHintText => ResxLocalizer.Get("Vod_Detail_LineHint", "选择播放线路");

        string? CurrentEpisodeUrl()
        {
            if (_groups.Count == 0) return null;
            var line = Math.Clamp(_selectedLineIndex, 0, _groups.Count - 1);
            var episodes = _groups[line].Episodes;
            var index = SelectedEpisode?.Index ?? 0;
            if (index < 0 || index >= episodes.Count) return null;
            return episodes[index].Url;
        }

        async Task TestSourceAsync(VodDetailSource source)
        {
            if (source == null || source.IsTesting)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 来源测速跳过 title={Item.Title} site={source?.Ref.SiteName} reason={(source == null ? "null-source" : "already-testing")}");
                return;
            }
            source.MarkTesting();
            var settings = _settingsProvider();
            var currentSiteId = SelectedSource?.Ref.SiteId ?? Item.SiteId;
            var episodeUrl = CurrentEpisodeUrl();
            // The selected source can be probed through its real playback path (m3u8 + first
            // segment); other sources only expose their metadata API until their detail is loaded.
            var viaMedia = string.Equals(source.Ref.SiteId, currentSiteId, StringComparison.Ordinal)
                           && !string.IsNullOrWhiteSpace(episodeUrl);
            var result = viaMedia
                ? await VodSourceTester.TestMediaAsync(settings, source.Ref, episodeUrl, CancellationToken.None).ConfigureAwait(true)
                : await VodSourceTester.TestAsync(settings, source.Ref, CancellationToken.None).ConfigureAwait(true);
            source.ApplyResult(result);
            if (result.Ok)
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 来源测速完成 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} kind={(viaMedia ? "media" : "api")} ok=true latencyMs={result.LatencyMs} bytes={result.Bytes} speedBps={result.BytesPerSecond:0}");
            else
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 来源测速完成 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} kind={(viaMedia ? "media" : "api")} ok=false reason={result.Error}");
        }

        async Task TestAllSourcesAsync()
        {
            if (IsTestingAll || Sources.Count == 0) return;
            IsTestingAll = true;
            var watch = Stopwatch.StartNew();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 开始全部来源测速 title={Item.Title} count={Sources.Count}");
            try
            {
                // Probe up to three sources at once: fast enough to feel instant without saturating
                // the connection that playback itself will use.
                using var gate = new SemaphoreSlim(3, 3);
                var tasks = Sources.Select(async source =>
                {
                    await gate.WaitAsync().ConfigureAwait(true);
                    try { await TestSourceAsync(source).ConfigureAwait(true); }
                    finally { gate.Release(); }
                }).ToList();
                await Task.WhenAll(tasks).ConfigureAwait(true);
            }
            finally
            {
                IsTestingAll = false;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 全部来源测速完成 title={Item.Title} count={Sources.Count} elapsed={watch.ElapsedMilliseconds}ms");
            }
        }

        public string Title => Item.Title;
        public string MetaLine => Item.MetaLine;

        /// <summary>Type/year/area line; remarks already appear as a chip, so they are left out.</summary>
        public string InfoLine
        {
            get
            {
                var parts = new List<string>(3);
                if (!string.IsNullOrWhiteSpace(_detail.TypeName)) parts.Add(_detail.TypeName.Trim());
                if (!string.IsNullOrWhiteSpace(_detail.Year)) parts.Add(_detail.Year.Trim());
                if (!string.IsNullOrWhiteSpace(_detail.Area)) parts.Add(_detail.Area.Trim());
                if (parts.Count == 0 && !string.IsNullOrWhiteSpace(_detail.Remarks)) parts.Add(_detail.Remarks.Trim());
                return string.Join(" · ", parts);
            }
        }
        public string Description => string.IsNullOrWhiteSpace(_detail.Description) ? Item.Description : _detail.Description;
        public string PosterUrl => string.IsNullOrWhiteSpace(_detail.Pic) ? Item.Pic : _detail.Pic;
        public string PosterInitial => string.IsNullOrEmpty(Title) ? "?" : Title.Substring(0, 1);
        public string Remarks => string.IsNullOrWhiteSpace(Item.Remarks) ? string.Empty : Item.Remarks;

        /// <summary>Decoded poster; null until it loads (or when the site has no usable poster).</summary>
        public ImageSource? PosterImage
        {
            get => _posterImage;
            private set
            {
                _posterImage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasPoster));
            }
        }

        public bool HasPoster => _posterImage != null;

        ImageSource? _posterImage;
        bool _posterRequested;
        int _posterGeneration;

        /// <summary>Starts the poster download (UI thread); falls back to the letter placeholder.</summary>
        public async Task LoadPosterAsync()
        {
            if (_posterRequested) return;
            _posterRequested = true;
            var generation = ++_posterGeneration;

            var url = PosterUrl;
            var bitmap = await LoadPosterBitmapAsync(url, generation).ConfigureAwait(true);
            if (bitmap == null)
            {
                // Some sites leave vod_pic empty in both list and detail payloads, and others point at
                // a dead CDN while another site of the same title still has the poster. Pay for a
                // couple of parallel detail calls instead of leaving the dialog on the letter tile.
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 详情海报加载失败，尝试其他来源 title={Item.Title} url={url}");
                var fallback = await FindPosterFromOtherSourcesAsync(url).ConfigureAwait(true);
                if (!string.IsNullOrWhiteSpace(fallback) && !string.Equals(fallback, url, StringComparison.Ordinal))
                    bitmap = await LoadPosterBitmapAsync(fallback, generation).ConfigureAwait(true);
            }
            if (bitmap == null || generation != _posterGeneration)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 详情海报最终不可用 title={Item.Title} url={url} reason={(bitmap == null ? "no-poster" : "stale-generation")}");
                return;
            }
            PosterImage = bitmap;
        }

        async Task<ImageSource?> LoadPosterBitmapAsync(string? url, int generation)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            var bitmap = await VodPosterLoader.GetAsync(url, 400).ConfigureAwait(true);
            return generation == _posterGeneration ? bitmap : null;
        }

        async Task<string?> FindPosterFromOtherSourcesAsync(string? excludeUrl)
        {
            if (Item.Sources.Count < 2) return null;
            var settings = _settingsProvider();
            if (settings == null) return null;

            var currentSiteId = SelectedSource?.Ref.SiteId ?? Item.SiteId;
            var others = Sources
                .Where(source => !string.Equals(source.Ref.SiteId, currentSiteId, StringComparison.Ordinal))
                .ToList();
            if (others.Count == 0) return null;

            // Query every other source at once and take the first poster that arrives, so a dead site
            // costs its own timeout only instead of delaying the poster by the whole chain.
            var pending = others.Select(async source =>
            {
                try
                {
                    var detail = await _aggregator
                        .LoadDetailAsync(settings, source.Ref, CancellationToken.None)
                        .ConfigureAwait(false);
                    var pic = detail?.Pic;
                    if (string.IsNullOrWhiteSpace(pic)) return null;
                    if (!string.IsNullOrWhiteSpace(excludeUrl) && string.Equals(pic, excludeUrl, StringComparison.Ordinal)) return null;
                    return pic;
                }
                catch (Exception ex)
                {
                    // A source that cannot be reached simply does not offer a poster.
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 其他来源详情加载失败 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} error={ex.Message}");
                    return null;
                }
            }).ToList();

            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done);
                var pic = await done.ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(pic)) return pic;
            }
            return null;
        }

        /// <summary>Director, preferring the value from the freshly loaded detail over the card's copy.</summary>
        public string Director => Trimmed(FirstNonEmpty(_detail.Director, Item.Director));

        public string Actor => Trimmed(FirstNonEmpty(_detail.Actor, Item.Actor));

        public string DirectorText => string.IsNullOrEmpty(Director) ? "—" : Director;

        public string ActorText => string.IsNullOrEmpty(Actor) ? "—" : Actor;

        static string FirstNonEmpty(string? primary, string? fallback)
            => !string.IsNullOrWhiteSpace(primary) ? primary! : fallback ?? string.Empty;

        static string Trimmed(string value) => (value ?? string.Empty).Trim();

        /// <summary>"共 N 集" shown on the right of the episode section.</summary>
        public string EpisodeCountText => string.Format(
            ResxLocalizer.Get("Vod_Detail_EpisodeCount", "共 {0} 集"), Episodes.Count);

        public bool HasLines => Lines.Count > 0;
        public bool HasEpisodes => Episodes.Count > 0;
        public bool CanPlay => SelectedEpisode != null && !IsBusy;

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (!SetProperty(ref _isBusy, value)) return;
                OnPropertyChanged(nameof(CanPlay));
                (PlayCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (OpenInBrowserCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        public string StatusText
        {
            get => _statusText;
            private set => SetProperty(ref _statusText, value);
        }

        public VodDetailSource? SelectedSource
        {
            get => _selectedSource;
            set
            {
                if (ReferenceEquals(_selectedSource, value)) return;
                if (_selectedSource != null) _selectedSource.IsSelected = false;
                _selectedSource = value;
                if (_selectedSource != null) _selectedSource.IsSelected = true;
                OnPropertyChanged();
                _ = SwitchSourceAsync(value);
            }
        }

        public int SelectedLineIndex
        {
            get => _selectedLineIndex;
            set
            {
                if (!SetProperty(ref _selectedLineIndex, value)) return;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 切换播放线路 title={Item.Title} line={value + 1} lineIndex={value} lines={_groups.Count}");
                RebuildEpisodes();
            }
        }

        public VodDetailEpisode? SelectedEpisode
        {
            get => _selectedEpisode;
            set
            {
                if (!SetProperty(ref _selectedEpisode, value)) return;
                OnPropertyChanged(nameof(CanPlay));
                OnPropertyChanged(nameof(PlayLabel));
                (PlayCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (OpenInBrowserCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        public string PlayLabel => string.Format(
            ResxLocalizer.Get("Vod_Detail_Play", "播放第 {0} 集"),
            SelectedEpisode != null ? SelectedEpisode.Index + 1 : 1);

        public string ResumeHint => _resumeHint;

        public bool HasResumeHint => !string.IsNullOrEmpty(_resumeHint);

        /// <summary>Builds chips and episodes from the item that was already fetched by the search.</summary>
        public void Initialize()
        {
            // The item already carries the play url of its own site, so it doubles as the first detail.
            _detail = Item;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 打开点播详情 title={Item.Title} site={Item.SiteName} siteId={Item.SiteId} sources={Math.Max(1, Item.Sources.Count)} preferredSiteId={_preferredSiteId}");
            var sources = Item.Sources.Count > 0
                ? Item.Sources
                : new List<VodSourceRef>
                {
                    new()
                    {
                        SiteId = Item.SiteId,
                        SiteName = Item.SiteName,
                        VodId = Item.VodId,
                        DetailApiUrl = Item.DetailApiUrl,
                        SiteOrder = Item.SiteOrder,
                        IsPrimarySite = Item.IsPrimarySite
                    }
                };

            Sources.Clear();
            var preferredIndex = 0;
            if (!string.IsNullOrWhiteSpace(_preferredSiteId))
            {
                for (var i = 0; i < sources.Count; i++)
                {
                    if (!string.Equals(sources[i].SiteId, _preferredSiteId, StringComparison.Ordinal)) continue;
                    preferredIndex = i;
                    break;
                }
            }
            for (var i = 0; i < sources.Count; i++)
                Sources.Add(new VodDetailSource(sources[i], i == preferredIndex));
            (TestAllCommand as RelayCommand)?.RaiseCanExecuteChanged();
            // Started only after Sources is populated: the poster fallback walks those chips.
            _ = LoadPosterAsync();

            _groups.Clear();
            _groups.AddRange(VodPlayUrlParser.Parse(Item.PlayUrl));
            _selectedSource = Sources.ElementAtOrDefault(preferredIndex) ?? Sources.FirstOrDefault();
            if (_selectedSource != null) _selectedSource.IsSelected = true;
            OnPropertyChanged(nameof(SelectedSource));

            if (preferredIndex > 0 && _selectedSource != null)
            {
                // The dialog was opened while this title plays from another site: start on that site
                // instead of the primary one, so the user sees the source they are actually watching.
                StatusText = ResxLocalizer.Get("Vod_Detail_Loading", "正在加载来源…");
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情按当前播放来源加载 title={Item.Title} site={_selectedSource.Ref.SiteName} siteId={_selectedSource.Ref.SiteId}");
                _ = SwitchSourceAsync(_selectedSource);
                return;
            }

            if (_groups.Count == 0)
            {
                RebuildLines();
                if (!string.IsNullOrWhiteSpace(Item.DetailApiUrl))
                {
                    // History entries only remember which site was played, not its play url: fetch the
                    // detail from that site so the dialog still opens with sources and episodes.
                    StatusText = ResxLocalizer.Get("Vod_Detail_Loading", "正在加载来源…");
                    LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情初始无剧集，重新加载来源 title={Item.Title} site={Item.SiteName} siteId={Item.SiteId} detailApiUrl={Item.DetailApiUrl}");
                    _ = ReloadCurrentSourceAsync();
                }
                else
                {
                    StatusText = ResxLocalizer.Get("Vod_Detail_NoEpisodes", "该来源暂无可用剧集");
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 详情无可用剧集 title={Item.Title} site={Item.SiteName} siteId={Item.SiteId} reason=empty-play-url");
                }
                return;
            }

            RebuildLines();
            ApplyResume();
        }

        void RebuildLines()
        {
            Lines.Clear();
            // The old template reused the bare "线路" label with no {0} placeholder, which made every
            // entry render as the same text. Use a dedicated numbered template instead.
            var template = ResxLocalizer.Get("Vod_Detail_LineN", "线路 {0}");
            for (var i = 0; i < _groups.Count; i++)
                Lines.Add(string.Format(template, i + 1));

            _selectedLineIndex = Math.Clamp(_selectedLineIndex, 0, Math.Max(0, _groups.Count - 1));
            OnPropertyChanged(nameof(SelectedLineIndex));
            OnPropertyChanged(nameof(Lines));
            OnPropertyChanged(nameof(HasLines));
            RebuildEpisodes();
        }

        void RebuildEpisodes()
        {
            Episodes.Clear();
            if (_groups.Count == 0 || _selectedLineIndex < 0 || _selectedLineIndex >= _groups.Count)
            {
                SelectedEpisode = null;
                OnPropertyChanged(nameof(HasEpisodes));
                OnPropertyChanged(nameof(EpisodeCountText));
                return;
            }

            var group = _groups[_selectedLineIndex];
            for (var i = 0; i < group.Episodes.Count; i++)
                Episodes.Add(new VodDetailEpisode(i, group.Episodes[i].Name));

            SelectedEpisode = Episodes.FirstOrDefault();
            OnPropertyChanged(nameof(HasEpisodes));
            OnPropertyChanged(nameof(EpisodeCountText));
        }

        void ApplyResume()
        {
            _resumeHint = string.Empty;
            OnPropertyChanged(nameof(ResumeHint));
            OnPropertyChanged(nameof(HasResumeHint));

            var entry = _resume.Find(Item.Title);
            if (entry == null) return;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 应用续播进度 title={Item.Title} line={entry.LineIndex + 1} episode={entry.EpisodeIndex + 1} seconds={entry.Seconds:0.0}");

            if (entry.LineIndex >= 0 && entry.LineIndex < _groups.Count)
            {
                _selectedLineIndex = entry.LineIndex;
                RebuildLines();
            }

            if (entry.EpisodeIndex >= 0 && entry.EpisodeIndex < Episodes.Count)
            {
                SelectedEpisode = Episodes[entry.EpisodeIndex];
                _resumeHint = entry.Seconds >= 5
                    ? string.Format(
                        ResxLocalizer.Get("Vod_Detail_ResumeAt", "上次看到第 {0} 集 · {1}"),
                        entry.EpisodeIndex + 1,
                        FormatPosition(entry.Seconds))
                    : string.Format(
                        ResxLocalizer.Get("Vod_Detail_Resume", "上次看到第 {0} 集"),
                        entry.EpisodeIndex + 1);
                OnPropertyChanged(nameof(ResumeHint));
                OnPropertyChanged(nameof(HasResumeHint));
            }
        }

        static string FormatPosition(double seconds)
        {
            var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"mm\:ss");
        }

        async Task SwitchSourceAsync(VodDetailSource? source)
        {
            if (source == null) return;

            _load?.Cancel();
            var cts = _load = new CancellationTokenSource();
            var watch = Stopwatch.StartNew();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 切换详情来源 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} vodId={source.Ref.VodId} detailApiUrl={source.Ref.DetailApiUrl}");
            try
            {
                IsBusy = true;
                StatusText = ResxLocalizer.Get("Vod_Detail_Loading", "正在加载来源…");

                VodItem? detail;
                if (string.Equals(source.Ref.SiteId, Item.SiteId, StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(Item.PlayUrl))
                {
                    detail = Item;
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 详情直接使用列表数据 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId}");
                }
                else
                {
                    var settings = _settingsProvider();
                    detail = await _aggregator.LoadDetailAsync(settings, source.Ref, cts.Token).ConfigureAwait(true);
                }

                if (cts.IsCancellationRequested)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 详情加载结果已过期，忽略 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} elapsed={watch.ElapsedMilliseconds}ms");
                    return;
                }

                if (detail == null || string.IsNullOrWhiteSpace(detail.PlayUrl))
                {
                    _groups.Clear();
                    RebuildLines();
                    StatusText = ResxLocalizer.Get("Vod_Detail_NoEpisodes", "该来源暂无可用剧集");
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 来源无可用剧集 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} reason={(detail == null ? "detail-unavailable" : "empty-play-url")} elapsed={watch.ElapsedMilliseconds}ms");
                    return;
                }

                _detail = detail;
                _posterRequested = false;
                _ = LoadPosterAsync();
                _groups.Clear();
                _groups.AddRange(VodPlayUrlParser.Parse(detail.PlayUrl));
                _selectedLineIndex = 0;
                RebuildLines();
                ApplyResume();
                StatusText = string.Empty;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情加载成功 title={detail.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} lines={_groups.Count} episodes={_groups.Sum(g => g.Episodes.Count)} elapsed={watch.ElapsedMilliseconds}ms");
                OnPropertyChanged(nameof(Description));
                OnPropertyChanged(nameof(PosterUrl));
                OnPropertyChanged(nameof(InfoLine));
            }
            catch (OperationCanceledException)
            {
                // A newer source was picked; its own request owns the dialog now.
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 详情来源加载已取消 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} elapsed={watch.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                StatusText = string.Format(ResxLocalizer.Get("Vod_Detail_LoadFailed", "来源加载失败：{0}"), ex.Message);
                LibmpvIptvClient.Diagnostics.Logger.Error($"[Vod] 详情加载失败 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} elapsed={watch.ElapsedMilliseconds}ms error={ex.Message}");
            }
            finally
            {
                if (!cts.IsCancellationRequested) IsBusy = false;
                if (ReferenceEquals(_load, cts)) _load = null;
                cts.Dispose();
            }
        }

        Task ReloadCurrentSourceAsync()
        {
            var source = SelectedSource;
            if (source == null) return Task.CompletedTask;

            // Force a network reload even when the current item already carried a play url.
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 刷新当前详情来源 title={Item.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId}");
            var temp = new VodDetailSource(source.Ref, true);
            return SwitchSourceAsync(temp);
        }

        void Play(bool openInBrowser)
        {
            var source = SelectedSource;
            var episode = SelectedEpisode;
            if (_detail == null || source == null || episode == null)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 无法发起播放 title={Item.Title} reason={(source == null ? "no-source" : episode == null ? "no-episode" : "no-detail")}");
                return;
            }
            if (_selectedLineIndex < 0 || _selectedLineIndex >= _groups.Count)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 无法发起播放 title={Item.Title} reason=invalid-line lineIndex={_selectedLineIndex} lines={_groups.Count}");
                return;
            }

            // The detail item only describes one site. Carry the merged source list forward so the
            // now-playing strip can reopen this dialog with every source as a switchable chip
            // instead of collapsing to the site that happened to be played.
            var detail = Item.Sources.Count > 1
                ? _detail.WithMerge(Item.SourceCount, Item.GroupIndex, Item.MatchScore, Item.Sources)
                : _detail;

            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 请求播放剧集 title={detail.Title} site={source.Ref.SiteName} siteId={source.Ref.SiteId} line={_selectedLineIndex + 1} episode={episode.Index + 1} openInBrowser={openInBrowser}");
            PlayRequested?.Invoke(new VodPlaybackRequest(
                detail,
                source.Ref,
                _selectedLineIndex,
                episode.Index,
                openInBrowser));
        }
    }
}
