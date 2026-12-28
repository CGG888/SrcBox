using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Vod;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod
{
    /// <summary>One "site" chip in the detail window.</summary>
    public sealed class VodDetailSource
    {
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
                var fallback = await FindPosterFromOtherSourcesAsync(url).ConfigureAwait(true);
                if (!string.IsNullOrWhiteSpace(fallback) && !string.Equals(fallback, url, StringComparison.Ordinal))
                    bitmap = await LoadPosterBitmapAsync(fallback, generation).ConfigureAwait(true);
            }
            if (bitmap == null || generation != _posterGeneration) return;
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
                catch
                {
                    // A source that cannot be reached simply does not offer a poster.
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

        public bool HasLines => Lines.Count > 1;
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
                    _ = ReloadCurrentSourceAsync();
                }
                else
                {
                    StatusText = ResxLocalizer.Get("Vod_Detail_NoEpisodes", "该来源暂无可用剧集");
                }
                return;
            }

            RebuildLines();
            ApplyResume();
        }

        void RebuildLines()
        {
            Lines.Clear();
            for (var i = 0; i < _groups.Count; i++)
                Lines.Add(string.Format(ResxLocalizer.Get("Vod_Detail_Line", "线路 {0}"), i + 1));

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
            try
            {
                IsBusy = true;
                StatusText = ResxLocalizer.Get("Vod_Detail_Loading", "正在加载来源…");

                VodItem? detail;
                if (string.Equals(source.Ref.SiteId, Item.SiteId, StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(Item.PlayUrl))
                {
                    detail = Item;
                }
                else
                {
                    var settings = _settingsProvider();
                    detail = await _aggregator.LoadDetailAsync(settings, source.Ref, cts.Token).ConfigureAwait(true);
                }

                if (cts.IsCancellationRequested) return;

                if (detail == null || string.IsNullOrWhiteSpace(detail.PlayUrl))
                {
                    _groups.Clear();
                    RebuildLines();
                    StatusText = ResxLocalizer.Get("Vod_Detail_NoEpisodes", "该来源暂无可用剧集");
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
                OnPropertyChanged(nameof(Description));
                OnPropertyChanged(nameof(PosterUrl));
                OnPropertyChanged(nameof(InfoLine));
            }
            catch (OperationCanceledException)
            {
                // A newer source was picked; its own request owns the dialog now.
            }
            catch (Exception ex)
            {
                StatusText = string.Format(ResxLocalizer.Get("Vod_Detail_LoadFailed", "来源加载失败：{0}"), ex.Message);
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
            var temp = new VodDetailSource(source.Ref, true);
            return SwitchSourceAsync(temp);
        }

        void Play(bool openInBrowser)
        {
            var source = SelectedSource;
            var episode = SelectedEpisode;
            if (_detail == null || source == null || episode == null) return;
            if (_selectedLineIndex < 0 || _selectedLineIndex >= _groups.Count) return;

            // The detail item only describes one site. Carry the merged source list forward so the
            // now-playing strip can reopen this dialog with every source as a switchable chip
            // instead of collapsing to the site that happened to be played.
            var detail = Item.Sources.Count > 1
                ? _detail.WithMerge(Item.SourceCount, Item.GroupIndex, Item.MatchScore, Item.Sources)
                : _detail;

            PlayRequested?.Invoke(new VodPlaybackRequest(
                detail,
                source.Ref,
                _selectedLineIndex,
                episode.Index,
                openInBrowser));
        }
    }
}
