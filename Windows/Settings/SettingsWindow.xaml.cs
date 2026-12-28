using System;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Text.Json;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Shared;
using LibmpvIptvClient.Architecture.Core;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.WebRemote;
using LibmpvIptvClient.Services.WebRemote.Voice;
namespace LibmpvIptvClient
{
    public partial class SettingsWindow : Window
    {
        public event Action<PlaybackSettings>? ApplySettingsRequested;
        public PlaybackSettings Result { get; private set; } = new PlaybackSettings();
        private readonly SettingsLegalDocumentsViewModel _legalDocumentsViewModel;
        private readonly SettingsAppearanceViewModel _appearanceViewModel = new();
        private readonly SettingsWebDavViewModel _webDavViewModel;
        private readonly SettingsPlaybackViewModel _playbackViewModel = new();
        private readonly SettingsTimeOverrideViewModel _timeOverrideViewModel = new();
        private readonly SettingsCdnViewModel _cdnViewModel = new();
        private readonly SettingsUpdateViewModel _updateViewModel;
        private readonly SettingsEpgDrawerViewModel _epgDrawerViewModel = new();
        private readonly SettingsTimeshiftDrawerViewModel _timeshiftDrawerViewModel = new();
        private readonly SettingsLogoDrawerViewModel _logoDrawerViewModel = new();
        private readonly SettingsRecordingDrawerViewModel _recordingDrawerViewModel = new();
        private readonly SettingsReplayDrawerViewModel _replayDrawerViewModel = new();
        private readonly SettingsSaveCoordinatorViewModel _saveCoordinator;
        private readonly SettingsWebDavActionsViewModel _webDavActionsViewModel;
        private readonly SettingsShellActionsViewModel _shellActionsViewModel = new();
        private readonly SettingsLegalActionsViewModel _legalActionsViewModel;
        private readonly SettingsUpdateActionsViewModel _updateActionsViewModel;
        private readonly SettingsCdnActionsViewModel _cdnActionsViewModel;
        private readonly SettingsTimePreviewActionsViewModel _timePreviewActionsViewModel;
        private readonly SettingsWindowUiActionsViewModel _windowUiActionsViewModel;
        
        private Controls.PlaybackDrawer? _playbackDrawer;
        private Controls.TimeshiftDrawer? _timeshiftDrawer;
        private Controls.EpgDrawer? _epgDrawer;
        private Controls.LogoDrawer? _logoDrawer;
        private Controls.RecordingDrawer? _recordingDrawer;
        
        private ReplayConfig _tempReplay;
        private TimeshiftConfig _tempTimeshift;
        private EpgConfig _tempEpg;
        private LogoConfig _tempLogo;
        private RecordingConfig _tempRecording;
        private HttpHeaderConfig _tempHttpHeader;
        private string _initialLayoutMode = LibmpvIptvClient.Helpers.LayoutModeCatalog.Classic;
        private bool _syncingAppearanceSelection;
        
        // private FrameworkElement? _currentDrawer;

        public SettingsWindow(PlaybackSettings current, IEnumerable<string>? browseGroups = null)
        {
            InitializeComponent();
            _initialLayoutMode = LibmpvIptvClient.Helpers.LayoutModeCatalog.Normalize(current.LayoutMode);
            ApplyAppearanceChrome(current);
            LoadBrowseScopeOptions(browseGroups, current.BrowseScopeGroup);
            try { VodSettingsControl?.LoadSettings(current?.Vod); } catch { }
            PreviewKeyDown += Settings_PreviewKeyDown;
            try
            {
                var legalService = SrcBoxArchitectureHost.Kernel.Resolve<ISettingsLegalDocumentService>();
                var localizationService = SrcBoxArchitectureHost.Kernel.Resolve<ILocalizationService>();
                var webDavService = SrcBoxArchitectureHost.Kernel.Resolve<IWebDavSettingsService>();
                var updateService = SrcBoxArchitectureHost.Kernel.Resolve<IUpdateService>();
                var themeService = SrcBoxArchitectureHost.Kernel.Resolve<IThemeTitleBarService>();
                _legalDocumentsViewModel = new SettingsLegalDocumentsViewModel(legalService, localizationService);
                _webDavViewModel = new SettingsWebDavViewModel(localizationService, webDavService);
                _webDavActionsViewModel = new SettingsWebDavActionsViewModel(_webDavViewModel, localizationService);
                _legalActionsViewModel = new SettingsLegalActionsViewModel(_legalDocumentsViewModel, localizationService);
                _updateViewModel = new SettingsUpdateViewModel(updateService);
                _updateActionsViewModel = new SettingsUpdateActionsViewModel(_updateViewModel, localizationService);
                _windowUiActionsViewModel = new SettingsWindowUiActionsViewModel(_appearanceViewModel, _timeOverrideViewModel, themeService, localizationService);
            }
            catch
            {
                var localizationService = new ResourceLocalizationService();
                var webDavService = new WebDavSettingsService(localizationService);
                var themeService = new WindowsTitleBarThemeService();
                _legalDocumentsViewModel = new SettingsLegalDocumentsViewModel(
                    new SettingsLegalDocumentService(LibmpvIptvClient.Services.HttpClientService.Instance.Client),
                    localizationService);
                _webDavViewModel = new SettingsWebDavViewModel(localizationService, webDavService);
                _webDavActionsViewModel = new SettingsWebDavActionsViewModel(_webDavViewModel, localizationService);
                _legalActionsViewModel = new SettingsLegalActionsViewModel(_legalDocumentsViewModel, localizationService);
                _updateViewModel = new SettingsUpdateViewModel(new GithubUpdateService(LibmpvIptvClient.Services.HttpClientService.Instance.Client));
                _updateActionsViewModel = new SettingsUpdateActionsViewModel(_updateViewModel, localizationService);
                _windowUiActionsViewModel = new SettingsWindowUiActionsViewModel(_appearanceViewModel, _timeOverrideViewModel, themeService, localizationService);
            }
            _cdnActionsViewModel = new SettingsCdnActionsViewModel(_cdnViewModel);
            _timePreviewActionsViewModel = new SettingsTimePreviewActionsViewModel(_timeOverrideViewModel);
            _saveCoordinator = new SettingsSaveCoordinatorViewModel(
                _playbackViewModel,
                _timeOverrideViewModel,
                _webDavViewModel,
                _cdnViewModel,
                _appearanceViewModel);
            
            // Deep copy for temp configs
            _tempReplay = _replayDrawerViewModel.BuildTempConfig(current.Replay);
            _tempTimeshift = _timeshiftDrawerViewModel.BuildTempConfig(current.Timeshift);
            _tempEpg = _epgDrawerViewModel.BuildTempConfig(current.Epg);
            _tempLogo = _logoDrawerViewModel.BuildTempConfig(current.Logo);

            SetComboByTag(CbDecoder, current.Decoder);
            TbCacheSecs.Text = current.CacheSecs.ToString(CultureInfo.InvariantCulture);
            TbMaxBytes.Text = current.DemuxerMaxBytesMiB.ToString(CultureInfo.InvariantCulture);
            TbMaxBackBytes.Text = current.DemuxerMaxBackBytesMiB.ToString(CultureInfo.InvariantCulture);
            TbFccPrefetch.Text = current.FccPrefetchCount.ToString(CultureInfo.InvariantCulture);
            TbSourceTimeout.Text = current.SourceTimeoutSec.ToString(CultureInfo.InvariantCulture);
            SetOptimizationControls(current.Optimizations ?? new PlaybackOptimizationSettings());

            // Deinterlace (反交错) - 三选一下拉框 + 算法下拉
            try
            {
                SetComboByTag(CbDeinterlaceMode, string.IsNullOrWhiteSpace(current.Deinterlace) ? "auto" : current.Deinterlace);
                SetComboByTag(CbDeinterlaceAlgo, string.IsNullOrWhiteSpace(current.DeinterlaceAlgorithm) ? "yadif" : current.DeinterlaceAlgorithm);
            }
            catch { }
            // 音频设置
            try
            {
                SliderVolumeGain.Value = VolumeMath.ClampUserGainDb(current.VolumeGain);
                SliderVolumeMax.Value = current.VolumeMax;
                SliderAudioDelay.Value = current.AudioDelay;
                TxtVolumeGain.Text = $"{SliderVolumeGain.Value:0} dB";
                TxtVolumeMax.Text = $"{current.VolumeMax:0}%";
                TxtAudioDelay.Text = $"{current.AudioDelay:0.0} s";
            }
            catch { }
            // New playback options
            try
            {
                CbAdaptive.IsChecked = current.EnableProtocolAdaptive;
                CbHlsStart.IsChecked = current.HlsStartAtLiveEdge;
                TbHlsReadahead.Text = current.HlsReadaheadSecs.ToString(CultureInfo.InvariantCulture);
                TbAlang.Text = current.Alang ?? "";
                TbSlang.Text = current.Slang ?? "";
                TbMpvTimeout.Text = current.MpvNetworkTimeoutSec.ToString(CultureInfo.InvariantCulture);
                CbRememberPlaylistSource.IsChecked = current.AutoLoadLastSource;
                CbRememberChannel.IsChecked = current.RememberChannelPerPlaylist;
                CbRememberChannelSource.IsChecked = current.RememberChannelSource;
                SetComboByTag(CbSeekBarStyle, current.SeekBar.ToString());
                SetComboByTag(CbChannelSwitchClick, current.ChannelSwitchClick.ToString());
                SetComboByTag(CbOverlayDisplay, ParseOverlayDisplay(current.OverlayDisplay.ToString()).ToString());
                if (TbOverlayHideSeconds != null)
                    TbOverlayHideSeconds.Text = Math.Clamp(current.OverlayHideSeconds, 1, 60).ToString(CultureInfo.InvariantCulture);
                UpdateOverlayHideDelayVisibility();
                int rotationVolume = Math.Clamp(current.BrowseRotationVolume, 0, 100);
                int hoverVolume = Math.Clamp(current.BrowseLiveWallHoverVolume, 0, 100);
                SliderBrowseRotationVolume.Value = rotationVolume;
                TxtBrowseRotationVolume.Text = $"{rotationVolume}%";
                SliderBrowseHoverVolume.Value = hoverVolume;
                TxtBrowseHoverVolume.Text = $"{hoverVolume}%";
                CbBrowseRotationAudio.IsChecked = current.BrowseRotationAudio;
                CbBrowseLiveWallHoverAudio.IsChecked = current.BrowseLiveWallHoverAudio;
                UpdateBrowseAudioControlStates();
                SetComboByTag(CbBrowseMode, current.BrowsePlayback == BrowsePlaybackMode.LiveWall ? "LiveWall" : "Thumbnails");
                TbBrowseDwellSeconds.Text = Math.Clamp(current.BrowseDwellSeconds, 1, 30).ToString(CultureInfo.InvariantCulture);
                SetComboByTag(CbBrowseScope, ResolveBrowseScope(current.BrowseScopeGroup));
            }
            catch { }

            // Load HTTP/RTSP Header settings
            _tempHttpHeader = new HttpHeaderConfig();
            try
            {
                var hh = current.HttpHeaders ?? new HttpHeaderConfig();
                _tempHttpHeader = new HttpHeaderConfig
                {
                    Headers = hh.Headers,
                    RtspUserAgent = hh.RtspUserAgent,
                    RtspUser = hh.RtspUser,
                    EncryptedRtspPassword = hh.EncryptedRtspPassword,
                    RtspTransport = hh.RtspTransport
                };
                TbHttpHeaders.Text = hh.Headers ?? "";
                // Set RTSP Transport combobox
                if (CbRtspTransport != null)
                {
                    var transport = string.IsNullOrWhiteSpace(hh.RtspTransport) ? "tcp" : hh.RtspTransport;
                    for (int i = 0; i < CbRtspTransport.Items.Count; i++)
                    {
                        var item = CbRtspTransport.Items[i] as ComboBoxItem;
                        if (item != null && string.Equals(item.Tag?.ToString(), transport, StringComparison.OrdinalIgnoreCase))
                        {
                            CbRtspTransport.SelectedIndex = i;
                            break;
                        }
                    }
                }
                TbRtspUserAgent.Text = hh.RtspUserAgent ?? "";
                TbRtspUser.Text = hh.RtspUser ?? "";
                // rtp2httpd timezone marker / extra playback query (issue #13)
                if (ChkRtp2httpdTz != null) ChkRtp2httpdTz.IsChecked = hh.Rtp2httpdTimezoneEnabled;
                if (TbRtp2httpdTzOffset != null)
                    TbRtp2httpdTzOffset.Text = hh.Rtp2httpdTimezoneOffsetHours.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (TbRtp2httpdUserAgent != null) TbRtp2httpdUserAgent.Text = hh.Rtp2httpdUserAgent ?? "";
                if (TbExtraPlaybackQuery != null) TbExtraPlaybackQuery.Text = hh.ExtraPlaybackQuery ?? "";
                if (ChkAllowInvalidCert != null) ChkAllowInvalidCert.IsChecked = hh.AllowInvalidCertificates;
                // Password is not shown for security, it stays encrypted
            }
            catch { }

            try
            {
                // Init Controls (Lazy load not strictly needed for local controls, but we populate them now)
                // We reference the controls by x:Name defined in XAML
                _epgDrawerViewModel.LoadDrawer(EpgSettingsControl, _tempEpg);
                _logoDrawerViewModel.LoadDrawer(LogoSettingsControl, _tempLogo);
                _replayDrawerViewModel.LoadDrawer(ReplaySettingsControl, _tempReplay);
                _timeshiftDrawerViewModel.LoadDrawer(TimeshiftSettingsControl, _tempTimeshift);
                _tempRecording = _recordingDrawerViewModel.BuildTempConfig(current.Recording);
                _recordingDrawerViewModel.LoadDrawer(RecordingSettingsControl, _tempRecording);

                // Wire up pointers for HasChanges check if needed, or just check controls directly
                _epgDrawer = EpgSettingsControl;
                _logoDrawer = LogoSettingsControl;
                _playbackDrawer = ReplaySettingsControl;
                _timeshiftDrawer = TimeshiftSettingsControl;
                _recordingDrawer = RecordingSettingsControl;
                
                // Time Override UI init
                try
                {
                    var to = current.TimeOverride ?? new TimeOverrideConfig();
                    if (CbTimeOverrideEnabled != null) CbTimeOverrideEnabled.IsChecked = to.Enabled;
                    if (CbTimeOverrideMode != null)
                    {
                        CbTimeOverrideMode.SelectedIndex = string.Equals(to.Mode, "replace_all", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                        _prevModeIndex = CbTimeOverrideMode.SelectedIndex;
                        CbTimeOverrideMode.SelectionChanged += (_, __) => OnTimeOverrideModeChanged();
                    }
                    if (CbTimeLayout != null)
                    {
                        if (string.Equals(to.Layout, "playseek", StringComparison.OrdinalIgnoreCase)) CbTimeLayout.SelectedIndex = 1;
                        else if (string.Equals(to.Layout, "start_duration", StringComparison.OrdinalIgnoreCase)) CbTimeLayout.SelectedIndex = 2;
                        else CbTimeLayout.SelectedIndex = 0;
                        CbTimeLayout.SelectionChanged += (_, __) => UpdateTimeOverrideKeyFieldsVisibility();
                    }
                    if (CbTimeEncoding != null)
                    {
                        if (string.Equals(to.Encoding, "utc", StringComparison.OrdinalIgnoreCase)) CbTimeEncoding.SelectedIndex = 1;
                        else if (string.Equals(to.Encoding, "unix", StringComparison.OrdinalIgnoreCase)) CbTimeEncoding.SelectedIndex = 2;
                        else if (string.Equals(to.Encoding, "unix_ms", StringComparison.OrdinalIgnoreCase)) CbTimeEncoding.SelectedIndex = 3;
                        else CbTimeEncoding.SelectedIndex = 0;
                    }
                    if (CbStartKey != null) CbStartKey.Text = to.StartKey ?? "start";
                    if (CbEndKey != null) CbEndKey.Text = to.EndKey ?? "end";
                    if (CbDurationKey != null) CbDurationKey.Text = to.DurationKey ?? "duration";
                    if (CbPlayseekKey != null) CbPlayseekKey.Text = to.PlayseekKey ?? "playseek";
                    if (CbUrlEncode != null) CbUrlEncode.IsChecked = to.UrlEncode;
                    UpdateTimeOverrideKeyFieldsVisibility();
                }
                catch { }

                // Web Remote settings
                try
                {
                    var wr = current.WebRemote ?? new WebRemoteConfig();
                    if (CbWebRemoteEnabled != null) CbWebRemoteEnabled.IsChecked = wr.Enabled;
                    if (TbWebRemotePort != null) TbWebRemotePort.Text = wr.HttpPort.ToString();
                    if (CbWebRemotePassword != null) CbWebRemotePassword.IsChecked = wr.RequirePassword;
                    if (TbWebRemotePassword != null) TbWebRemotePassword.Text = wr.Password ?? "";
                    if (CbWebRemoteShowChannels != null) CbWebRemoteShowChannels.IsChecked = wr.ShowChannelList;
                    if (CbWebRemoteShowEpg != null) CbWebRemoteShowEpg.IsChecked = wr.ShowEpgList;
                    if (CbWebRemoteShowChannelNumber != null) CbWebRemoteShowChannelNumber.IsChecked = wr.ShowChannelNumber;
                    // The field accepts 5-500; a stored value outside the range is shown clamped
                    if (TbWebRemoteMaxEpgItems != null) TbWebRemoteMaxEpgItems.Text = System.Math.Clamp(wr.MaxEpgItems, 5, 500).ToString();
                    LoadWebRemoteVoiceUi(wr);
                }
                catch { }

                RefreshWebRemoteAccessPanel();

                // 频道快照预览
                try
                {
                    if (CbChannelPreview != null) CbChannelPreview.IsChecked = current.EnableChannelPreview;
                    if (TbChannelPreviewWidth != null) TbChannelPreviewWidth.Text = current.ChannelPreviewWidth.ToString();
                    if (TbChannelPreviewHeight != null) TbChannelPreviewHeight.Text = current.ChannelPreviewHeight.ToString();
                    if (TbChannelPreviewConcurrent != null) TbChannelPreviewConcurrent.Text = current.ChannelPreviewMaxConcurrent.ToString();
                }
                catch { }

                // 源健康检查（开关 + 探测并发数）
                try
                {
                    if (CbSourceHealthEnable != null) CbSourceHealthEnable.IsChecked = current.EnableSourceHealthScan;
                    if (TbSourceHealthConcurrent != null) TbSourceHealthConcurrent.Text = current.SourceHealthMaxConcurrent.ToString();
                }
                catch { }
            }
            catch { }

            try
            {
                if (CbLanguage != null)
                {
                    CbLanguage.SelectedIndex = _appearanceViewModel.ResolveLanguageIndex(current.Language);
                }
                if (CbTheme != null)
                {
                    CbTheme.SelectedIndex = _appearanceViewModel.ResolveThemeIndex(current.ThemeMode);
                }
                // Screenbox / Cinema are a single combined appearance: normalize legacy half-set
                // values so the two dropdowns always show the same profile (Classic stays 0/0).
                var effectiveAppearance = LibmpvIptvClient.Helpers.AppearanceProfile.Resolve(current.ThemePack, current.LayoutMode);
                _syncingAppearanceSelection = true;
                try
                {
                    if (CbThemePack != null)
                    {
                        CbThemePack.SelectedIndex = _appearanceViewModel.ResolveThemePackIndex(effectiveAppearance);
                    }
                    if (CbLayoutMode != null)
                    {
                        CbLayoutMode.SelectedIndex = _appearanceViewModel.ResolveLayoutIndex(effectiveAppearance);
                    }
                }
                finally { _syncingAppearanceSelection = false; }
            }
            catch { }
            // CDN
            _cdnViewModel.Load(current.UpdateCdnMirrors);
            ListCdn.ItemsSource = _cdnViewModel.CdnList;
            
            if (TxtVersionInline != null) TxtVersionInline.Text = $"v{_updateViewModel.CurrentVersion}";
            _ = CheckUpdateInlineAsync(false);
            
            try
            {
                SetWebDavFields(current.WebDav);
            }
            catch { }
        }
        void SetWebDavFields(WebDavConfig? wd)
        {
            try
            {
                var state = _webDavViewModel.BuildFormState(wd);
                CbWebDavEnabled.IsChecked = state.Enabled;
                TbWebDavBase.Text = state.BaseUrl;
                TbWebDavUser.Text = state.Username;
                PbWebDavToken.Password = state.Token;
                CbWebDavSelfSigned.IsChecked = state.AllowSelfSignedCert;
                TbWebDavRoot.Text = state.RootPath;
                TbWebDavRec.Text = state.RecordingsPath;
                TbWebDavUserData.Text = state.UserDataPath;
            }
            catch { }
        }
        SettingsWebDavFormState ReadWebDavFormState()
        {
            return new SettingsWebDavFormState(
                CbWebDavEnabled?.IsChecked == true,
                TbWebDavBase?.Text ?? "",
                TbWebDavUser?.Text ?? "",
                PbWebDavToken?.Password ?? "",
                CbWebDavSelfSigned?.IsChecked == true,
                TbWebDavRoot?.Text ?? "/srcbox/",
                TbWebDavRec?.Text ?? "/srcbox/recordings/",
                TbWebDavUserData?.Text ?? "/srcbox/user-data/");
        }
        SettingsPlaybackFormState ReadPlaybackFormState()
        {
            return new SettingsPlaybackFormState(
                GetComboTag(CbDecoder, "auto"),
                TbCacheSecs?.Text ?? "0",
                TbMaxBytes?.Text ?? "1",
                TbMaxBackBytes?.Text ?? "0",
                TbFccPrefetch?.Text ?? "0",
                TbSourceTimeout?.Text ?? "30",
                CbAdaptive?.IsChecked == true,
                CbHlsStart?.IsChecked == true,
                TbHlsReadahead?.Text ?? "0",
                TbAlang?.Text ?? "",
                TbSlang?.Text ?? "",
                TbMpvTimeout?.Text ?? "0",
                CbRememberPlaylistSource?.IsChecked == true,
                CbRememberChannel?.IsChecked == true,
                CbRememberChannelSource?.IsChecked == true,
                ParseSeekBarStyle(GetComboTag(CbSeekBarStyle, "EpgTimeline")),
                ParseChannelSwitchClick(GetComboTag(CbChannelSwitchClick, "DoubleClick")),
                ParseOverlayDisplay(GetComboTag(CbOverlayDisplay, "Timed")),
                TbOverlayHideSeconds?.Text ?? "2",
                CbBrowseRotationAudio?.IsChecked == true,
                Math.Clamp((int)Math.Round(SliderBrowseRotationVolume?.Value ?? 50), 0, 100),
                CbBrowseLiveWallHoverAudio?.IsChecked == true,
                Math.Clamp((int)Math.Round(SliderBrowseHoverVolume?.Value ?? 50), 0, 100),
                string.Equals(GetComboTag(CbBrowseMode, "Thumbnails"), "LiveWall", StringComparison.OrdinalIgnoreCase)
                    ? BrowsePlaybackMode.LiveWall
                    : BrowsePlaybackMode.Thumbnails,
                TbBrowseDwellSeconds?.Text ?? "3",
                GetComboTag(CbBrowseScope, ""),
                ReadOptimizationFormState());
        }

        PlaybackOptimizationSettings ReadOptimizationFormState()
        {
            var opt = new PlaybackOptimizationSettings
            {
                EnableProbeRecovery = CbOptProbeRecovery?.IsChecked == true,
                EnableTieredTimeouts = CbOptTieredTimeout?.IsChecked == true,
                EnableCachePhaseOverlay = CbOptCachePhase?.IsChecked == true,
                EnableArchiveWindowGuard = CbOptArchiveGuard?.IsChecked == true,
                EnableWarmPoolTable = CbOptWarmPool?.IsChecked == true,
                EnableSourceHealthMemory = CbOptHealthMemory?.IsChecked == true,
                EnableAudioLimiterChain = CbOptAudioLimiter?.IsChecked == true
            };
            if (opt.AllEnabled)
                opt.AppliedRecommendationUtc = AppSettings.Current?.Optimizations?.AppliedRecommendationUtc ?? DateTime.UtcNow.ToString("O");
            return opt;
        }

        void SetOptimizationControls(PlaybackOptimizationSettings? opt)
        {
            opt ??= new PlaybackOptimizationSettings();
            if (CbOptProbeRecovery != null) CbOptProbeRecovery.IsChecked = opt.EnableProbeRecovery;
            if (CbOptTieredTimeout != null) CbOptTieredTimeout.IsChecked = opt.EnableTieredTimeouts;
            if (CbOptCachePhase != null) CbOptCachePhase.IsChecked = opt.EnableCachePhaseOverlay;
            if (CbOptArchiveGuard != null) CbOptArchiveGuard.IsChecked = opt.EnableArchiveWindowGuard;
            if (CbOptWarmPool != null) CbOptWarmPool.IsChecked = opt.EnableWarmPoolTable;
            if (CbOptHealthMemory != null) CbOptHealthMemory.IsChecked = opt.EnableSourceHealthMemory;
            if (CbOptAudioLimiter != null) CbOptAudioLimiter.IsChecked = opt.EnableAudioLimiterChain;
            UpdateOptimizationState(opt);
            if (BtnOptimizationsRestore != null)
                BtnOptimizationsRestore.IsEnabled = System.IO.File.Exists(PlaybackOptimizationBackup.DefaultPath);
        }

        void UpdateOptimizationState(PlaybackOptimizationSettings? opt = null)
        {
            if (TxtOptimizationState == null) return;
            opt ??= ReadOptimizationFormState();
            var key = opt.AllEnabled ? "UI_Optimizations_StateOn" : opt.IsAnyEnabled ? "UI_Optimizations_StateCustom" : "UI_Optimizations_StateOff";
            var fallback = opt.AllEnabled ? "已开启（推荐）" : opt.IsAnyEnabled ? "部分开启（自定义）" : "已关闭（默认）";
            try { TxtOptimizationState.Text = LibmpvIptvClient.Helpers.ResxLocalizer.Get(key, fallback); }
            catch { TxtOptimizationState.Text = fallback; }
        }

        void BtnOptimizationsDisable_Click(object sender, RoutedEventArgs e)
        {
            SetOptimizationControls(new PlaybackOptimizationSettings());
            BtnSave_Click(sender, e);
        }

        void BtnOptimizationsRecommend_Click(object sender, RoutedEventArgs e)
        {
            var current = AppSettings.Current?.Optimizations ?? new PlaybackOptimizationSettings();
            if (!PlaybackOptimizationBackup.TrySave(current, null, out var error))
            {
                ShowOptimizationError(
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("UI_Optimizations_BackupFailed", "无法备份当前优化设置，未应用推荐优化"),
                    error);
                return;
            }
            var recommended = new PlaybackOptimizationSettings();
            recommended.CopyFrom(current);
            recommended.ApplyRecommended(DateTime.UtcNow);
            SetOptimizationControls(recommended);
            BtnSave_Click(sender, e);
        }

        void BtnOptimizationsRestore_Click(object sender, RoutedEventArgs e)
        {
            var backup = PlaybackOptimizationBackup.TryLoad(null, out var error);
            if (backup == null)
            {
                ShowOptimizationError(
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("UI_Optimizations_BackupMissing", "没有可恢复的优化设置备份"),
                    error);
                return;
            }
            SetOptimizationControls(backup);
            BtnSave_Click(sender, e);
        }

        void ShowOptimizationError(string message, string detail)
        {
            try
            {
                var text = string.IsNullOrWhiteSpace(detail) ? message : $"{message}\n{detail}";
                ModernMessageBox.Show(this, text,
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
            }
            catch { }
        }

        private IReadOnlyList<string> _browseGroupOptions = Array.Empty<string>();

        private void LoadBrowseScopeOptions(IEnumerable<string>? groups, string? selected)
        {
            _browseGroupOptions = (groups ?? Array.Empty<string>())
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
                .ToList();
            CbBrowseScope.Items.Clear();
            CbBrowseScope.Items.Add(new ComboBoxItem
            {
                Content = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Browse_ScopeAll", "全部频道"),
                Tag = ""
            });
            foreach (var group in _browseGroupOptions)
            {
                CbBrowseScope.Items.Add(new ComboBoxItem { Content = group, Tag = group });
            }
            SetComboByTag(CbBrowseScope, ResolveBrowseScope(selected));
        }

        private string ResolveBrowseScope(string? group)
        {
            var name = (group ?? "").Trim();
            if (name.Length == 0) return "";
            return _browseGroupOptions.FirstOrDefault(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase)) ?? "";
        }

        /// <summary>Maps the combo tag onto the persisted enum; anything unknown keeps double click.</summary>
        static ChannelSwitchClickMode ParseChannelSwitchClick(string? tag)
        {
            return string.Equals(tag, nameof(ChannelSwitchClickMode.SingleClick), StringComparison.OrdinalIgnoreCase)
                ? ChannelSwitchClickMode.SingleClick
                : ChannelSwitchClickMode.DoubleClick;
        }

        /// <summary>Maps the combo tag onto the persisted enum; anything unknown keeps the EPG timeline.</summary>
        static SeekBarStyle ParseSeekBarStyle(string? tag)
        {
            return string.Equals(tag, nameof(SeekBarStyle.Standard), StringComparison.OrdinalIgnoreCase)
                ? SeekBarStyle.Standard
                : SeekBarStyle.EpgTimeline;
        }

        /// <summary>Maps the combo tag onto the persisted overlay mode; anything unknown keeps timed auto-hide.</summary>
        static OverlayDisplayMode ParseOverlayDisplay(string? tag)
        {
            if (string.Equals(tag, nameof(OverlayDisplayMode.AlwaysShow), StringComparison.OrdinalIgnoreCase))
                return OverlayDisplayMode.AlwaysShow;
            if (string.Equals(tag, nameof(OverlayDisplayMode.AlwaysHide), StringComparison.OrdinalIgnoreCase))
                return OverlayDisplayMode.AlwaysHide;
            return OverlayDisplayMode.Timed;
        }

        void CbOverlayDisplay_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateOverlayHideDelayVisibility();
        }

        void UpdateOverlayHideDelayVisibility()
        {
            if (OverlayHideDelayPanel == null) return;
            var tag = GetComboTag(CbOverlayDisplay, nameof(OverlayDisplayMode.Timed));
            OverlayHideDelayPanel.Visibility = string.Equals(tag, nameof(OverlayDisplayMode.Timed), StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        HttpHeaderConfig ReadHttpHeaderFormState()
        {
            var config = new HttpHeaderConfig
            {
                Headers = TbHttpHeaders?.Text ?? ""
            };
            // RTSP Transport
            if (CbRtspTransport?.SelectedItem is ComboBoxItem tItem)
                config.RtspTransport = tItem.Tag?.ToString() ?? "tcp";
            else
                config.RtspTransport = "tcp";
            config.RtspUserAgent = TbRtspUserAgent?.Text ?? "";
            config.RtspUser = TbRtspUser?.Text ?? "";
            // rtp2httpd timezone marker / extra playback query (issue #13)
            config.Rtp2httpdTimezoneEnabled = ChkRtp2httpdTz?.IsChecked == true;
            if (double.TryParse(TbRtp2httpdTzOffset?.Text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var tzOffset))
            {
                config.Rtp2httpdTimezoneOffsetHours = tzOffset;
            }
            config.Rtp2httpdUserAgent = TbRtp2httpdUserAgent?.Text ?? "";
            config.ExtraPlaybackQuery = TbExtraPlaybackQuery?.Text ?? "";
            config.AllowInvalidCertificates = ChkAllowInvalidCert?.IsChecked == true;
            // Password: only update if user entered a new one (not empty and different from placeholder)
            var pwd = PbRtspPassword?.Password ?? "";
            if (!string.IsNullOrWhiteSpace(pwd))
            {
                // New password entered, encrypt and store
                config.EncryptedRtspPassword = LibmpvIptvClient.Services.CryptoUtil.ProtectString(pwd);
            }
            else
            {
                // No new password, keep the original encrypted one
                config.EncryptedRtspPassword = _tempHttpHeader?.EncryptedRtspPassword ?? "";
            }
            return config;
        }
        SettingsTimeOverrideFormState ReadTimeOverrideFormState()
        {
            return new SettingsTimeOverrideFormState(
                CbTimeOverrideEnabled?.IsChecked == true,
                CbTimeOverrideMode?.SelectedIndex ?? 0,
                CbTimeLayout?.SelectedIndex ?? 0,
                CbTimeEncoding?.SelectedIndex ?? 0,
                (CbStartKey?.Text ?? "start").Trim(),
                (CbEndKey?.Text ?? "end").Trim(),
                (CbDurationKey?.Text ?? "duration").Trim(),
                (CbPlayseekKey?.Text ?? "playseek").Trim(),
                CbUrlEncode?.IsChecked == true);
        }
        public void ReloadFromSettings(PlaybackSettings s)
        {
            try
            {
                // 基础播放设置
                var pState = _playbackViewModel.BuildFormState(s);
                SetComboByTag(CbDecoder, pState.Decoder);
                TbCacheSecs.Text = pState.CacheSecs;
                TbMaxBytes.Text = pState.MaxBytes;
                TbMaxBackBytes.Text = pState.MaxBackBytes;
                TbFccPrefetch.Text = pState.FccPrefetch;
                TbSourceTimeout.Text = pState.SourceTimeout;
                // 新增播放选项
                CbAdaptive.IsChecked = pState.EnableProtocolAdaptive;
                CbHlsStart.IsChecked = pState.HlsStartAtLiveEdge;
                TbHlsReadahead.Text = pState.HlsReadahead;
                TbAlang.Text = pState.Alang;
                TbSlang.Text = pState.Slang;
                TbMpvTimeout.Text = pState.MpvNetworkTimeout;
                CbRememberPlaylistSource.IsChecked = pState.RememberPlaylistSource;
                CbRememberChannel.IsChecked = pState.RememberChannel;
                CbRememberChannelSource.IsChecked = pState.RememberChannelSource;
                SetOptimizationControls(pState.Optimizations);
                SetComboByTag(CbSeekBarStyle, pState.SeekBar.ToString());
                SetComboByTag(CbChannelSwitchClick, pState.ChannelSwitchClick.ToString());
                SetComboByTag(CbOverlayDisplay, pState.OverlayDisplay.ToString());
                if (TbOverlayHideSeconds != null) TbOverlayHideSeconds.Text = pState.OverlayHideSeconds;
                UpdateOverlayHideDelayVisibility();
                SliderBrowseRotationVolume.Value = pState.BrowseRotationVolume;
                SliderBrowseHoverVolume.Value = pState.BrowseLiveWallHoverVolume;
                CbBrowseRotationAudio.IsChecked = pState.BrowseRotationAudio;
                CbBrowseLiveWallHoverAudio.IsChecked = pState.BrowseLiveWallHoverAudio;
                UpdateBrowseAudioControlStates();
                SetComboByTag(CbBrowseMode, pState.BrowsePlayback == BrowsePlaybackMode.LiveWall ? "LiveWall" : "Thumbnails");
                TbBrowseDwellSeconds.Text = pState.BrowseDwellSeconds;
                SetComboByTag(CbBrowseScope, ResolveBrowseScope(pState.BrowseScopeGroup));
                // EPG/Logo/Replay/Timeshift 控件刷新
                _tempReplay = _replayDrawerViewModel.BuildTempConfig(s.Replay);
                _tempTimeshift = _timeshiftDrawerViewModel.BuildTempConfig(s.Timeshift);
                _tempEpg = _epgDrawerViewModel.BuildTempConfig(s.Epg);
                _tempLogo = _logoDrawerViewModel.BuildTempConfig(s.Logo);
                _epgDrawerViewModel.LoadDrawer(EpgSettingsControl, _tempEpg);
                _logoDrawerViewModel.LoadDrawer(LogoSettingsControl, _tempLogo);
                _replayDrawerViewModel.LoadDrawer(ReplaySettingsControl, _tempReplay);
                _timeshiftDrawerViewModel.LoadDrawer(TimeshiftSettingsControl, _tempTimeshift);
                _tempRecording = _recordingDrawerViewModel.BuildTempConfig(s.Recording);
                _recordingDrawerViewModel.LoadDrawer(RecordingSettingsControl, _tempRecording);
                try { VodSettingsControl?.LoadSettings(s.Vod); } catch { }
                // 时间覆盖 UI
                var toState = _timeOverrideViewModel.BuildFormState(s.TimeOverride);
                if (CbTimeOverrideEnabled != null) CbTimeOverrideEnabled.IsChecked = toState.Enabled;
                if (CbTimeOverrideMode != null)
                {
                    CbTimeOverrideMode.SelectedIndex = toState.ModeIndex;
                    _prevModeIndex = toState.ModeIndex;
                }
                if (CbTimeLayout != null)
                {
                    CbTimeLayout.SelectedIndex = toState.LayoutIndex;
                    UpdateTimeOverrideKeyFieldsVisibility();
                }
                if (CbTimeEncoding != null)
                {
                    CbTimeEncoding.SelectedIndex = toState.EncodingIndex;
                }
                if (CbStartKey != null) CbStartKey.Text = toState.StartKey;
                if (CbEndKey != null) CbEndKey.Text = toState.EndKey;
                if (CbDurationKey != null) CbDurationKey.Text = toState.DurationKey;
                if (CbPlayseekKey != null) CbPlayseekKey.Text = toState.PlayseekKey;
                if (CbUrlEncode != null) CbUrlEncode.IsChecked = toState.UrlEncode;
                // 语言与主题
                if (CbLanguage != null)
                {
                    CbLanguage.SelectedIndex = _appearanceViewModel.ResolveLanguageIndex(s.Language);
                }
                if (CbTheme != null)
                {
                    CbTheme.SelectedIndex = _appearanceViewModel.ResolveThemeIndex(s.ThemeMode);
                }
                var effectiveAppearance = LibmpvIptvClient.Helpers.AppearanceProfile.Resolve(s.ThemePack, s.LayoutMode);
                _syncingAppearanceSelection = true;
                try
                {
                    if (CbThemePack != null)
                    {
                        CbThemePack.SelectedIndex = _appearanceViewModel.ResolveThemePackIndex(effectiveAppearance);
                    }
                    if (CbLayoutMode != null)
                    {
                        CbLayoutMode.SelectedIndex = _appearanceViewModel.ResolveLayoutIndex(effectiveAppearance);
                    }
                }
                finally { _syncingAppearanceSelection = false; }
                // CDN 列表
                _cdnViewModel.Load(s.UpdateCdnMirrors);
                ListCdn.ItemsSource = _cdnViewModel.CdnList;
                // WebDAV
                SetWebDavFields(s.WebDav);

                // The sections below are written by Save(): reloading them keeps a reused window from
                // writing stale control values back over changes made elsewhere (e.g. the decoder picked
                // from the menu while this window was open).
                var hh = s.HttpHeaders ?? new HttpHeaderConfig();
                _tempHttpHeader = new HttpHeaderConfig
                {
                    Headers = hh.Headers,
                    RtspUserAgent = hh.RtspUserAgent,
                    RtspUser = hh.RtspUser,
                    EncryptedRtspPassword = hh.EncryptedRtspPassword,
                    RtspTransport = hh.RtspTransport,
                    Rtp2httpdTimezoneEnabled = hh.Rtp2httpdTimezoneEnabled,
                    Rtp2httpdTimezoneOffsetHours = hh.Rtp2httpdTimezoneOffsetHours,
                    Rtp2httpdUserAgent = hh.Rtp2httpdUserAgent,
                    ExtraPlaybackQuery = hh.ExtraPlaybackQuery,
                    AllowInvalidCertificates = hh.AllowInvalidCertificates
                };
                if (TbHttpHeaders != null) TbHttpHeaders.Text = hh.Headers ?? "";
                if (CbRtspTransport != null)
                {
                    var transport = string.IsNullOrWhiteSpace(hh.RtspTransport) ? "tcp" : hh.RtspTransport;
                    for (int i = 0; i < CbRtspTransport.Items.Count; i++)
                    {
                        if (CbRtspTransport.Items[i] is ComboBoxItem item &&
                            string.Equals(item.Tag?.ToString(), transport, StringComparison.OrdinalIgnoreCase))
                        {
                            CbRtspTransport.SelectedIndex = i;
                            break;
                        }
                    }
                }
                if (TbRtspUserAgent != null) TbRtspUserAgent.Text = hh.RtspUserAgent ?? "";
                if (TbRtspUser != null) TbRtspUser.Text = hh.RtspUser ?? "";
                if (ChkRtp2httpdTz != null) ChkRtp2httpdTz.IsChecked = hh.Rtp2httpdTimezoneEnabled;
                if (TbRtp2httpdTzOffset != null)
                    TbRtp2httpdTzOffset.Text = hh.Rtp2httpdTimezoneOffsetHours.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (TbRtp2httpdUserAgent != null) TbRtp2httpdUserAgent.Text = hh.Rtp2httpdUserAgent ?? "";
                if (TbExtraPlaybackQuery != null) TbExtraPlaybackQuery.Text = hh.ExtraPlaybackQuery ?? "";
                if (ChkAllowInvalidCert != null) ChkAllowInvalidCert.IsChecked = hh.AllowInvalidCertificates;

                SetComboByTag(CbDeinterlaceMode, string.IsNullOrWhiteSpace(s.Deinterlace) ? "auto" : s.Deinterlace);
                SetComboByTag(CbDeinterlaceAlgo, string.IsNullOrWhiteSpace(s.DeinterlaceAlgorithm) ? "yadif" : s.DeinterlaceAlgorithm);

                if (SliderVolumeGain != null) SliderVolumeGain.Value = VolumeMath.ClampUserGainDb(s.VolumeGain);
                if (SliderVolumeMax != null) SliderVolumeMax.Value = s.VolumeMax;
                if (SliderAudioDelay != null) SliderAudioDelay.Value = s.AudioDelay;

                var wr = s.WebRemote ?? new WebRemoteConfig();
                if (CbWebRemoteEnabled != null) CbWebRemoteEnabled.IsChecked = wr.Enabled;
                if (TbWebRemotePort != null) TbWebRemotePort.Text = wr.HttpPort.ToString();
                if (CbWebRemotePassword != null) CbWebRemotePassword.IsChecked = wr.RequirePassword;
                if (TbWebRemotePassword != null) TbWebRemotePassword.Text = wr.Password ?? "";
                if (CbWebRemoteShowChannels != null) CbWebRemoteShowChannels.IsChecked = wr.ShowChannelList;
                if (CbWebRemoteShowEpg != null) CbWebRemoteShowEpg.IsChecked = wr.ShowEpgList;
                if (CbWebRemoteShowChannelNumber != null) CbWebRemoteShowChannelNumber.IsChecked = wr.ShowChannelNumber;
                // The field accepts 5-500; a stored value outside the range is shown clamped
                if (TbWebRemoteMaxEpgItems != null) TbWebRemoteMaxEpgItems.Text = System.Math.Clamp(wr.MaxEpgItems, 5, 500).ToString();
                LoadWebRemoteVoiceUi(wr);

                RefreshWebRemoteAccessPanel();

                if (CbChannelPreview != null) CbChannelPreview.IsChecked = s.EnableChannelPreview;
                if (TbChannelPreviewWidth != null) TbChannelPreviewWidth.Text = s.ChannelPreviewWidth.ToString();
                if (TbChannelPreviewHeight != null) TbChannelPreviewHeight.Text = s.ChannelPreviewHeight.ToString();
                if (TbChannelPreviewConcurrent != null) TbChannelPreviewConcurrent.Text = s.ChannelPreviewMaxConcurrent.ToString();

                if (CbSourceHealthEnable != null) CbSourceHealthEnable.IsChecked = s.EnableSourceHealthScan;
                if (TbSourceHealthConcurrent != null) TbSourceHealthConcurrent.Text = s.SourceHealthMaxConcurrent.ToString();
            }
            catch { }
        }
        void Settings_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            try
            {
                if (_windowUiActionsViewModel.ShouldTriggerDebug(LibmpvIptvClient.Helpers.WpfKeyInput.NormalizeKey(e)))
                {
                    _shellActionsViewModel.RaiseDebug(DebugRequested);
                    e.Handled = true;
                }
            }
            catch { }
        }
        
        int _prevModeIndex = 0;
        void OnTimeOverrideModeChanged()
        {
            try
            {
                if (CbTimeOverrideMode == null) return;
                var idx = CbTimeOverrideMode.SelectedIndex;
                var prompt = _windowUiActionsViewModel.BuildModeChangePrompt(idx);
                if (prompt.ShouldConfirm)
                {
                    var ok = ModernMessageBox.Show(this, prompt.Message, prompt.Title, MessageBoxButton.YesNo) == true;
                    if (!ok)
                    {
                        CbTimeOverrideMode.SelectedIndex = _prevModeIndex;
                        return;
                    }
                }
                _prevModeIndex = idx;
            }
            catch { }
        }
        void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            // Save from Controls to Temp Configs
            _replayDrawerViewModel.SaveDrawer(_playbackDrawer, _tempReplay);
            _timeshiftDrawerViewModel.SaveDrawer(_timeshiftDrawer, _tempTimeshift);
            _epgDrawerViewModel.SaveDrawer(_epgDrawer, _tempEpg);
            _logoDrawerViewModel.SaveDrawer(_logoDrawer, _tempLogo);
            _recordingDrawerViewModel.SaveDrawer(_recordingDrawer, _tempRecording);

            // VOD sites are validated before the whole settings object is built, so a typo cannot be
            // persisted silently (an empty/ill-formed API URL would make every later search fail).
            var vodError = VodSettingsControl?.ValidateSettings();
            if (vodError != null)
            {
                try { NavTabs.SelectedItem = TabVod; } catch { }
                try
                {
                    ModernMessageBox.Show(this, vodError,
                        LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"),
                        MessageBoxButton.OK);
                }
                catch { }
                return;
            }

            PlaybackSettings s;
            try
            {
                s = _saveCoordinator.BuildSettings(
                    ReadPlaybackFormState(),
                    ReadTimeOverrideFormState(),
                    ReadWebDavFormState(),
                    CbLanguage?.SelectedIndex ?? 0,
                    CbTheme?.SelectedIndex ?? 0,
                    _tempReplay,
                    _tempTimeshift,
                    _tempEpg,
                    _tempLogo,
                    _tempRecording,
                    VodSettingsControl!.BuildSaveConfig(),
                    CbThemePack?.SelectedIndex ?? 0,
                    CbLayoutMode?.SelectedIndex ?? 0);
            }
            catch (Exception ex)
            {
                // Building the settings object used to fall back to a fresh default instance, which then
                // overwrote and persisted the user's whole configuration because of one unexpected error
                // while reading the form. Abort the save instead and say so.
                try { LibmpvIptvClient.Diagnostics.Logger.Error("[Settings] 构建设置失败，本次保存已取消: " + ex); } catch { }
                try
                {
                    ModernMessageBox.Show(this,
                        LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Error", "错误") + ": " + ex.Message,
                        LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"),
                        MessageBoxButton.OK);
                }
                catch { }
                return;
            }
            // Save HTTP/RTSP Header settings
            s.HttpHeaders = ReadHttpHeaderFormState();

            // Deinterlace (反交错) - 三选一 + 算法
            try
            {
                s.Deinterlace = GetComboTag(CbDeinterlaceMode, "auto");
                s.DeinterlaceAlgorithm = GetComboTag(CbDeinterlaceAlgo, "yadif");
                // 场序固定为 auto（与 mpv 行为一致；如需更细粒度可后续扩展 UI）
                s.DeinterlaceFieldParity = "auto";
            }
            catch { }

            // 音频设置
            try
            {
                s.VolumeGain = SliderVolumeGain.Value;
                s.VolumeMax = (int)SliderVolumeMax.Value;
                s.AudioDelay = SliderAudioDelay.Value;
            }
            catch { }

            // Web Remote settings
            try
            {
                s.WebRemote = BuildWebRemoteConfigFromUi();
            }
            catch { }

            // 频道快照预览
            try
            {
                s.EnableChannelPreview = CbChannelPreview?.IsChecked == true;
                s.ChannelPreviewWidth = int.TryParse(TbChannelPreviewWidth?.Text, out var w) ? Math.Max(80, w) : 214;
                s.ChannelPreviewHeight = int.TryParse(TbChannelPreviewHeight?.Text, out var h) ? Math.Max(60, h) : 120;
                s.ChannelPreviewMaxConcurrent = int.TryParse(TbChannelPreviewConcurrent?.Text, out var pc) ? Math.Max(1, Math.Min(16, pc)) : 2;
            }
            catch { }

            // 源健康检查
            try
            {
                s.EnableSourceHealthScan = CbSourceHealthEnable?.IsChecked == true;
                s.SourceHealthMaxConcurrent = int.TryParse(TbSourceHealthConcurrent?.Text, out var hc) ? Math.Max(1, Math.Min(100, hc)) : 5;
            }
            catch { }

            Result = s;
            ApplySettingsRequested?.Invoke(s);

            var layoutChanged = !string.Equals(
                _initialLayoutMode,
                LibmpvIptvClient.Helpers.LayoutModeCatalog.Normalize(s.LayoutMode),
                StringComparison.OrdinalIgnoreCase);
            if (layoutChanged)
            {
                ModernMessageBox.Show(this,
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_SettingsSavedRestart", "设置已保存，界面布局将在重启 SrcBox 后生效。"),
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"),
                    MessageBoxButton.OK);
                _initialLayoutMode = LibmpvIptvClient.Helpers.LayoutModeCatalog.Normalize(s.LayoutMode);
            }
            else
            {
                ModernMessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_SettingsSaved", "设置已保存"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
            }
            // DialogResult = true;
            // Close();
        }
        async void BtnWebDavTest_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = await _webDavActionsViewModel.TestConnectionAsync(ReadWebDavFormState());
                ModernMessageBox.Show(this, result.Message, result.Title, MessageBoxButton.OK);
            }
            catch { }
        }
        async void BtnTestHttp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var url = TbTestUrl?.Text?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(url))
                {
                    ModernMessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_TestUrlRequired", "请输入测试URL"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
                    return;
                }
                if (BtnTestHttp != null)
                {
                    BtnTestHttp.IsEnabled = false;
                    BtnTestRtsp.IsEnabled = false;
                }
                try
                {
                    // Apply current HTTP headers to temp settings for testing
                    var testSettings = AppSettings.Current;
                    testSettings.HttpHeaders = ReadHttpHeaderFormState();

                    using var player = new LibmpvIptvClient.MpvInterop("test-http");
                    player.Create();
                    player.SetSettings(testSettings);
                    player.Initialize();

                    // Show mpv console for testing
                    player.SetString("terminal", "yes");
                    player.SetString("msg-level", "all=debug");
                    player.LoadFile(url);
                    await System.Threading.Tasks.Task.Delay(3000);
                    ModernMessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_TestHttpStarted", "HTTP测试已启动，请查看播放器的调试日志"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
                }
                finally
                {
                    if (BtnTestHttp != null) BtnTestHttp.IsEnabled = true;
                    if (BtnTestRtsp != null) BtnTestRtsp.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, $"{LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Error", "错误")}: {ex.Message}", LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
            }
        }
        async void BtnTestRtsp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var url = TbTestUrl?.Text?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(url))
                {
                    ModernMessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_TestUrlRequired", "请输入测试URL"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
                    return;
                }
                if (BtnTestRtsp != null)
                {
                    BtnTestRtsp.IsEnabled = false;
                    BtnTestHttp.IsEnabled = false;
                }
                try
                {
                    // Apply current HTTP headers to temp settings for testing
                    var testSettings = AppSettings.Current;
                    testSettings.HttpHeaders = ReadHttpHeaderFormState();

                    using var player = new LibmpvIptvClient.MpvInterop("test-rtsp");
                    player.Create();
                    player.SetSettings(testSettings);
                    player.Initialize();

                    // Show mpv console for testing
                    player.SetString("terminal", "yes");
                    player.SetString("msg-level", "all=debug");
                    player.LoadFile(url);
                    await System.Threading.Tasks.Task.Delay(3000);
                    ModernMessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_TestRtspStarted", "RTSP测试已启动，请查看播放器的调试日志"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
                }
                finally
                {
                    if (BtnTestRtsp != null) BtnTestRtsp.IsEnabled = true;
                    if (BtnTestHttp != null) BtnTestHttp.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, $"{LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Error", "错误")}: {ex.Message}", LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
            }
        }
        async void BtnWebDavBackup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = await _webDavActionsViewModel.BackupUserDataAsync(ReadWebDavFormState(), AppDomain.CurrentDomain.BaseDirectory);
                ModernMessageBox.Show(this, result.Message, result.Title, MessageBoxButton.OK);
            }
            catch { }
        }
        async void BtnWebDavRestore_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dir = AppDomain.CurrentDomain.BaseDirectory;
                var confirmInfo = _webDavActionsViewModel.BuildRestoreConfirmation(dir);
                if (confirmInfo.ShouldConfirm)
                {
                    bool? confirm = ModernMessageBox.Show(this, confirmInfo.Message, confirmInfo.Title, MessageBoxButton.YesNo);
                    if (confirm != true) return;
                }
                var result = await _webDavActionsViewModel.RestoreUserDataAsync(ReadWebDavFormState(), dir);
                ModernMessageBox.Show(this, result.Message, result.Title, MessageBoxButton.OK);
                try
                {
                    if (result.ShouldReload)
                    {
                        var reloaded = PlaybackSettings.Load();
                        AppSettings.Current = reloaded;
                        ReloadFromSettings(reloaded);
                        ApplySettingsRequested?.Invoke(reloaded);
                    }
                }
                catch { }
            }
            catch { }
        }
        async void BtnWebDavTestRecordingsWrite_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = await _webDavActionsViewModel.TestRecordingsWriteAsync(ReadWebDavFormState());
                ModernMessageBox.Show(this, result.Message, result.Title, MessageBoxButton.OK);
            }
            catch { }
        }
        
        void BtnPreviewReplay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var baseUrl = TbBaseUrl?.Text?.Trim() ?? "";
                var result = _timePreviewActionsViewModel.BuildPreview(baseUrl, ReadTimeOverrideFormState(), false);
                if (TbPreviewResult != null) TbPreviewResult.Text = result.PreviewUrl;
                if (TbPreviewTemplate != null) TbPreviewTemplate.Text = result.PreviewTemplate;
            }
            catch { }
        }
        void BtnPreviewTimeshift_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var baseUrl = TbBaseUrl?.Text?.Trim() ?? "";
                var result = _timePreviewActionsViewModel.BuildPreview(baseUrl, ReadTimeOverrideFormState(), true);
                if (TbPreviewResult != null) TbPreviewResult.Text = result.PreviewUrl;
                if (TbPreviewTemplate != null) TbPreviewTemplate.Text = result.PreviewTemplate;
            }
            catch { }
        }

        void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            try { Close(); } catch { }
        }
        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            try
            {
                if (Owner != null)
                {
                    Owner.Activate();
                }
            }
            catch { }
        }
        void BtnOpenDocs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _shellActionsViewModel.OpenDocs();
            }
            catch { }
        }
        void BtnOpenIssues_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _shellActionsViewModel.OpenIssues();
            }
            catch { }
        }
        
        void UpdateTimeOverrideKeyFieldsVisibility()
        {
            try
            {
                var layoutIndex = CbTimeLayout?.SelectedIndex ?? 0;
                var visibility = _windowUiActionsViewModel.BuildTimeOverrideVisibility(layoutIndex);
                
                if (CbStartKey != null) CbStartKey.Visibility = visibility.ShowStart ? Visibility.Visible : Visibility.Collapsed;
                if (CbEndKey != null) CbEndKey.Visibility = visibility.ShowEnd ? Visibility.Visible : Visibility.Collapsed;
                if (CbDurationKey != null) CbDurationKey.Visibility = visibility.ShowDuration ? Visibility.Visible : Visibility.Collapsed;
                if (SpPlayseekRow != null) SpPlayseekRow.Visibility = visibility.ShowPlayseek ? Visibility.Visible : Visibility.Collapsed;
                if (CbPlayseekKey != null) CbPlayseekKey.Visibility = visibility.ShowPlayseek ? Visibility.Visible : Visibility.Collapsed;
                
                // 对应标签同步隐藏/显示
                if (LblStartKey != null) LblStartKey.Visibility = visibility.ShowStart ? Visibility.Visible : Visibility.Collapsed;
                if (LblEndKey != null) LblEndKey.Visibility = visibility.ShowEnd ? Visibility.Visible : Visibility.Collapsed;
                if (LblDurationKey != null) LblDurationKey.Visibility = visibility.ShowDuration ? Visibility.Visible : Visibility.Collapsed;
                if (LblPlayseekKey != null) LblPlayseekKey.Visibility = visibility.ShowPlayseek ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }
        


        void BtnDebug_Click(object sender, RoutedEventArgs e)
        {
            _shellActionsViewModel.RaiseDebug(DebugRequested);
        }
        async void BtnCheckUpdateInline_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (BtnCheckUpdateInline != null)
                {
                    BtnCheckUpdateInline.IsEnabled = false;
                    var old = BtnCheckUpdateInline.Content;
                    BtnCheckUpdateInline.Content = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Checking", "检查中…");
                    try { await CheckUpdateInlineAsync(true); }
                    finally
                    {
                        BtnCheckUpdateInline.Content = old;
                        BtnCheckUpdateInline.IsEnabled = true;
                    }
                }
                else
                {
                    await CheckUpdateInlineAsync(true);
                }
            }
            catch { }
        }

        private void OpenDrawer()
        {
            // Drawer logic removed
        }

        private void CloseDrawer()
        {
            // Drawer logic removed
        }

        private void DrawerOverlay_Click(object sender, MouseButtonEventArgs e)
        {
            // Drawer logic removed
        }
/*
        async void BtnViewUpdate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (BtnViewUpdate != null)
                {
                    BtnViewUpdate.IsEnabled = false;
                    var old = BtnViewUpdate.Content;
                    BtnViewUpdate.Content = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Opening", "打开中…");
                    try
                    {
                        var latest = _updateViewModel.GetLatestRelease();
                        if (latest == null)
                        {
                            await CheckUpdateInlineAsync(true);
                            return;
                        }
                        var dlg = new UpdateDialog(latest);
                        dlg.Owner = this;
                        dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                        dlg.Topmost = this.Topmost;
                        dlg.ShowDialog();
                    }
                    finally
                    {
                        BtnViewUpdate.Content = old;
                        BtnViewUpdate.IsEnabled = true;
                    }
                    return;
                }
                
                var latest2 = _updateViewModel.GetLatestRelease();
                if (latest2 == null)
                {
                    await CheckUpdateInlineAsync(true);
                    return;
                }
                var dlg2 = new UpdateDialog(latest2);
                dlg2.Owner = this;
                dlg2.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                dlg2.Topmost = this.Topmost;
                dlg2.ShowDialog();
            }
            catch { }
        }
*/
        void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed && e.ClickCount == 1)
            {
                try { DragMove(); } catch { }
            }
        }
        void BtnCloseTitle_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
        public event Action? DebugRequested;

        // CDN 管理交互
        void BtnCdnAdd_Click(object sender, RoutedEventArgs e)
        {
            if (TbNewCdn != null)
            {
                TbNewCdn.Text = _cdnActionsViewModel.AddFromInput(TbNewCdn.Text);
            }
        }
        void BtnCdnRemove_Click(object sender, RoutedEventArgs e)
        {
            _cdnActionsViewModel.RemoveSelected(ListCdn.SelectedItems);
        }
        void BtnCdnUp_Click(object sender, RoutedEventArgs e)
        {
            _cdnActionsViewModel.MoveUp(ListCdn.SelectedItem);
        }
        void BtnCdnDown_Click(object sender, RoutedEventArgs e)
        {
            _cdnActionsViewModel.MoveDown(ListCdn.SelectedItem);
        }
        async void BtnCdnSpeedTest_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await _cdnActionsViewModel.RunSpeedTestAsync();
            }
            catch { }
        }
        void Inline_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try { _shellActionsViewModel.OpenUrl(e.Uri.AbsoluteUri); } catch { }
        }
        async void BtnLicense_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                object? oldContent = null;
                if (BtnLicense != null)
                {
                    oldContent = BtnLicense.Content;
                    var loading = _legalActionsViewModel.CreateLoadingState(oldContent);
                    BtnLicense.Content = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Loading", "加载中…");
                    BtnLicense.IsEnabled = loading.IsButtonEnabled;
                }
                var result = await _legalActionsViewModel.LoadLicenseAsync();
                if (BtnLicense != null)
                {
                    BtnLicense.Content = oldContent;
                    BtnLicense.IsEnabled = true;
                }
                if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                {
                    ModernMessageBox.Show(this, result.ErrorMessage, result.TipsTitle, MessageBoxButton.OK);
                    return;
                }
                if (result.ShouldShowDialog)
                {
                    var dlg = new TextViewerDialog(result.DialogTitle, result.DialogContent)
                    {
                        Owner = this,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Topmost = this.Topmost
                    };
                    dlg.ShowDialog();
                }
            }
            catch { }
        }
        async void BtnThirdParty_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                object? oldContent = null;
                if (BtnThirdParty != null)
                {
                    oldContent = BtnThirdParty.Content;
                    var loading = _legalActionsViewModel.CreateLoadingState(oldContent);
                    BtnThirdParty.Content = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Loading", "加载中…");
                    BtnThirdParty.IsEnabled = loading.IsButtonEnabled;
                }
                var result = await _legalActionsViewModel.LoadThirdPartyAsync();
                if (BtnThirdParty != null)
                {
                    BtnThirdParty.Content = oldContent;
                    BtnThirdParty.IsEnabled = true;
                }
                if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                {
                    ModernMessageBox.Show(this, result.ErrorMessage, result.TipsTitle, MessageBoxButton.OK);
                    return;
                }
                if (result.ShouldShowDialog)
                {
                    var dlg = new TextViewerDialog(result.DialogTitle, result.DialogContent)
                    {
                        Owner = this,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Topmost = this.Topmost
                    };
                    dlg.ShowDialog();
                }
            }
            catch { }
        }
        /// <summary>
        /// Runs the update check on demand (used by the title-bar badge click).
        /// </summary>
        public void TriggerUpdateCheck() => _ = CheckUpdateInlineAsync(true);

        async System.Threading.Tasks.Task CheckUpdateInlineAsync(bool interactive)
        {
            try
            {
                var result = await _updateActionsViewModel.CheckUpdateAsync(interactive);
                if (result.ShowBadge)
                {
                    if (BadgeNewInline != null) BadgeNewInline.Visibility = Visibility.Visible;
                }
                if (result.ShouldPromptUpdate)
                {
                    var r = ModernMessageBox.Show(this, result.PromptMessage, result.Title, MessageBoxButton.YesNo);
                    if (r == true && result.ReleaseInfo != null)
                    {
                        try
                        {
                            var dlg = new UpdateDialog(result.ReleaseInfo);
                            dlg.Owner = this;
                            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                            dlg.Topmost = this.Topmost;
                            dlg.ShowDialog();
                        }
                        catch { }
                    }
                    return;
                }
                if (result.ShouldShowInfo)
                {
                    ModernMessageBox.Show(this, result.InfoMessage, result.Title, MessageBoxButton.OK);
                }
            }
            catch { }
        }

        // ---- Web Remote (遥控器) 设置 ----

        /// <summary>Applies the Web Remote switch immediately so the QR code and link always match reality.</summary>
        private void CbWebRemoteEnabled_Changed(object sender, RoutedEventArgs e)
        {
            try
            {
                var desired = CbWebRemoteEnabled?.IsChecked == true;
                var current = AppSettings.Current.WebRemote ?? new WebRemoteConfig();
                if (current.Enabled != desired)
                {
                    ApplyWebRemoteSettingsNow();
                    return;
                }
            }
            catch (Exception ex)
            {
                Logger.Debug($"[WebRemote] toggle handler failed: {ex.Message}");
            }

            RefreshWebRemoteAccessPanel();
        }

        /// <summary>Refreshes the QR code preview while the port is being edited.</summary>
        private void TbWebRemotePort_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            try
            {
                RefreshWebRemoteAccessPanel();
            }
            catch { }
        }

        /// <summary>Issues a new CA/server certificate and reloads the HTTPS listener with it.</summary>
        private void BtnWebRemoteCertRegenerate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                WebRemoteCertificateService.Regenerate();
                if (AppSettings.Current.WebRemote?.Enabled == true) WebRemoteManager.RestartIfNeeded();
            }
            catch (Exception ex)
            {
                Logger.Error($"[WebRemote] regenerate certificate failed: {ex.Message}");
            }

            RefreshWebRemoteAccessPanel();
        }

        private void BtnCopyWebRemoteUrl_Click(object sender, RoutedEventArgs e) => CopyWebRemoteText(TbWebRemoteUrl?.Text);

        private void BtnCopyWebRemoteCertUrl_Click(object sender, RoutedEventArgs e) => CopyWebRemoteText(TbWebRemoteCertUrl?.Text);

        /// <summary>Copies a remote address and flashes the "copied" hint for two seconds.</summary>
        private void CopyWebRemoteText(string? text)
        {
            try
            {
                var url = text ?? string.Empty;
                if (string.IsNullOrWhiteSpace(url)) return;

                System.Windows.Clipboard.SetText(url);
                if (TbWebRemoteCopied == null) return;

                TbWebRemoteCopied.Visibility = Visibility.Visible;
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    if (TbWebRemoteCopied != null) TbWebRemoteCopied.Visibility = Visibility.Collapsed;
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                Logger.Debug($"[WebRemote] copy link failed: {ex.Message}");
            }
        }

        private WebRemoteConfig BuildWebRemoteConfigFromUi()
        {
            var port = ParsePort(TbWebRemotePort?.Text, 8899);
            if (!int.TryParse(TbWebRemoteMaxEpgItems?.Text?.Trim(), out var maxEpgItems)) maxEpgItems = 50;

            return new WebRemoteConfig
            {
                Enabled = CbWebRemoteEnabled?.IsChecked == true,
                HttpPort = port,
                RequirePassword = CbWebRemotePassword?.IsChecked == true,
                Password = TbWebRemotePassword?.Text ?? "",
                ShowChannelList = CbWebRemoteShowChannels?.IsChecked == true,
                ShowEpgList = CbWebRemoteShowEpg?.IsChecked == true,
                ShowChannelNumber = CbWebRemoteShowChannelNumber?.IsChecked != false,
                // 5-500 is the range the settings field and the guide document
                MaxEpgItems = System.Math.Clamp(maxEpgItems, 5, 500),
                Voice = BuildVoiceConfigFromUi()
            };
        }

        /// <summary>Reads the voice controls; called by every Web Remote save path.</summary>
        private VoiceConfig BuildVoiceConfigFromUi()
        {
            var step = 10.0;
            if (!double.TryParse(TbWebRemoteVoiceVolumeStep?.Text?.Trim(), out step)) step = 10.0;

            var wakeWords = (TbWebRemoteVoiceWakeWords?.Text ?? "")
                .Split(new[] { '|', ',', '，', '、', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Trim())
                .Where(w => w.Length > 0)
                .Distinct()
                .ToList();

            var hint = VoiceTimeParser.DefaultTimeHintMinutes;
            if (!int.TryParse(TbWebRemoteVoiceTimeHint?.Text?.Trim(), out hint)) hint = VoiceTimeParser.DefaultTimeHintMinutes;

            var extraNoise = (TbWebRemoteVoiceExtraNoise?.Text ?? "")
                .Split(new[] { '|', ',', '，', '、', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Trim())
                .Where(w => w.Length > 0)
                .Distinct()
                .ToList();

            return new VoiceConfig
            {
                Enabled = CbWebRemoteVoiceEnabled?.IsChecked != false,
                HandsFree = CbWebRemoteVoiceHandsFree?.IsChecked == true,
                SpeakBack = CbWebRemoteVoiceSpeak?.IsChecked != false,
                Lang = TbWebRemoteVoiceLang?.Text?.Trim() ?? "",
                VolumeStep = System.Math.Clamp(step, 1, 50),
                OfflineEnabled = CbWebRemoteVoiceOffline?.IsChecked == true,
                WakeWords = wakeWords,
                CustomRules = VoiceRuleText.Parse(TbWebRemoteVoiceRules?.Text),
                MatchStrictness = SelectedMatchStrictness(),
                // The window may open this much before or after the spoken hour; an hour is the default.
                TimeHintMinutes = System.Math.Clamp(hint, 0, 240),
                ParseCalendarDates = CbWebRemoteVoiceCalendarDates?.IsChecked != false,
                AutoReplaySingle = CbWebRemoteVoiceAutoReplay?.IsChecked != false,
                AdditionalNoiseWords = extraNoise,
                // The token stays as stored: a shortcut on the phone already carries the issued value.
                Token = AppSettings.Current?.WebRemote?.Voice?.Token ?? ""
            };
        }

        /// <summary>The strictness the combo box shows; standard when it has not been touched.</summary>
        private string SelectedMatchStrictness()
        {
            var tag = (CbWebRemoteVoiceStrictness?.SelectedItem as ComboBoxItem)?.Tag as string;
            return string.IsNullOrWhiteSpace(tag) ? "standard" : tag;
        }

        /// <summary>Points the strictness combo box at one of the three stored names.</summary>
        private void SelectMatchStrictness(string strictness)
        {
            if (CbWebRemoteVoiceStrictness == null) return;

            var wanted = (strictness ?? "").Trim().ToLowerInvariant();
            foreach (var item in CbWebRemoteVoiceStrictness.Items)
            {
                if (item is ComboBoxItem choice && string.Equals(choice.Tag as string, wanted, StringComparison.Ordinal))
                {
                    CbWebRemoteVoiceStrictness.SelectedItem = choice;
                    return;
                }
            }

            CbWebRemoteVoiceStrictness.SelectedIndex = 1;
        }

        /// <summary>Fills the voice controls of the Web Remote tab. Both settings load paths call this.</summary>
        private void LoadWebRemoteVoiceUi(WebRemoteConfig wr)
        {
            var voice = wr.Voice ?? new VoiceConfig();
            if (CbWebRemoteVoiceEnabled != null) CbWebRemoteVoiceEnabled.IsChecked = voice.Enabled;
            if (CbWebRemoteVoiceHandsFree != null) CbWebRemoteVoiceHandsFree.IsChecked = voice.HandsFree;
            if (CbWebRemoteVoiceSpeak != null) CbWebRemoteVoiceSpeak.IsChecked = voice.SpeakBack;
            if (TbWebRemoteVoiceLang != null) TbWebRemoteVoiceLang.Text = voice.Lang ?? "";
            if (TbWebRemoteVoiceVolumeStep != null) TbWebRemoteVoiceVolumeStep.Text = System.Math.Clamp(voice.VolumeStep, 1, 50).ToString();
            if (TbWebRemoteVoiceWakeWords != null) TbWebRemoteVoiceWakeWords.Text = string.Join("|", voice.WakeWords ?? new List<string>());
            if (TbWebRemoteVoiceRules != null) TbWebRemoteVoiceRules.Text = VoiceRuleText.Format(voice.CustomRules);
            SelectMatchStrictness(voice.MatchStrictness);
            if (TbWebRemoteVoiceTimeHint != null) TbWebRemoteVoiceTimeHint.Text = System.Math.Clamp(voice.TimeHintMinutes, 0, 240).ToString();
            if (CbWebRemoteVoiceCalendarDates != null) CbWebRemoteVoiceCalendarDates.IsChecked = voice.ParseCalendarDates;
            if (CbWebRemoteVoiceAutoReplay != null) CbWebRemoteVoiceAutoReplay.IsChecked = voice.AutoReplaySingle;
            if (TbWebRemoteVoiceExtraNoise != null) TbWebRemoteVoiceExtraNoise.Text = string.Join("|", voice.AdditionalNoiseWords ?? new List<string>());

            var token = WebRemoteManager.CurrentVoiceToken;
            if (TbWebRemoteVoiceToken != null) TbWebRemoteVoiceToken.Text = string.IsNullOrWhiteSpace(token) ? voice.Token ?? "" : token;
            if (CbWebRemoteVoiceOffline != null) SetVoiceOfflineChecked(voice.OfflineEnabled);

            RefreshVoiceModelStatus();
            RefreshVoicePackStatus();
        }

        /// <summary>Shows which vocabulary is in force and, when a pack failed, why.</summary>
        private void RefreshVoicePackStatus()
        {
            if (TbWebRemoteVoicePackStatus == null) return;

            var error = VoiceGrammar.LastError;
            if (!string.IsNullOrWhiteSpace(error))
            {
                TbWebRemoteVoicePackStatus!.Text = string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoicePackImportFailed", "词表包不可用：{0}"), error);
                return;
            }

            TbWebRemoteVoicePackStatus!.Text = string.IsNullOrWhiteSpace(VoiceGrammar.InstalledSource)
                ? string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoicePackBuiltIn", "内置词表 v{0}"),
                    VoiceGrammar.InstalledVersion)
                : string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoicePackInstalled", "词表包 v{0}（{1}）"),
                    VoiceGrammar.InstalledVersion, VoiceGrammar.InstalledLang);
        }

        /// <summary>The language whose pack the page offers: what the user typed, else the interface language.</summary>
        private string PackLanguage()
        {
            var lang = TbWebRemoteVoiceLang?.Text?.Trim();
            return string.IsNullOrWhiteSpace(lang) ? System.Globalization.CultureInfo.CurrentUICulture.Name : lang!;
        }

        private async void BtnWebRemoteVoicePackCheck_Click(object sender, RoutedEventArgs e)
        {
            if (BtnWebRemoteVoicePackCheck == null || TbWebRemoteVoicePackStatus == null) return;

            BtnWebRemoteVoicePackCheck.IsEnabled = false;
            if (BtnWebRemoteVoicePackImport != null) BtnWebRemoteVoicePackImport.IsEnabled = false;
            try
            {
                TbWebRemoteVoicePackStatus!.Text = Helpers.Localizer.S("UI_WebRemote_VoicePackChecking", "正在检查词表包…");
                var manifest = await VoiceGrammarPackStore.FetchManifestAsync(
                    VoiceGrammarPackStore.ManifestUrls(), System.Threading.CancellationToken.None);
                var entry = VoiceGrammarPackStore.Update(manifest, PackLanguage());
                if (entry == null)
                {
                    RefreshVoicePackStatus();
                    TbWebRemoteVoicePackStatus!.Text = string.Format(
                        Helpers.Localizer.S("UI_WebRemote_VoicePackUpToDate", "词表包已是最新（v{0}）"),
                        VoiceGrammar.InstalledVersion);
                    return;
                }

                var ok = await VoiceGrammarPackStore.InstallAsync(entry, null, System.Threading.CancellationToken.None);
                if (ok)
                {
                    RefreshVoicePackStatus();
                    return;
                }

                TbWebRemoteVoicePackStatus!.Text = string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoicePackFailed", "词表包更新失败：{0}"),
                    VoiceGrammarPackStore.LastError);
            }
            catch (Exception ex)
            {
                TbWebRemoteVoicePackStatus!.Text = string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoicePackFailed", "词表包更新失败：{0}"), ex.Message);
            }
            finally
            {
                BtnWebRemoteVoicePackCheck.IsEnabled = true;
                if (BtnWebRemoteVoicePackImport != null) BtnWebRemoteVoicePackImport.IsEnabled = true;
            }
        }

        private void BtnWebRemoteVoicePackImport_Click(object sender, RoutedEventArgs e)
        {
            if (TbWebRemoteVoicePackStatus == null) return;

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Helpers.Localizer.S("UI_WebRemote_VoicePackImportTitle", "选择词表包"),
                Filter = "JSON (*.json)|*.json",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;

            if (VoiceGrammarPackStore.InstallFromFile(dialog.FileName))
            {
                RefreshVoicePackStatus();
                TbWebRemoteVoicePackStatus!.Text = string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoicePackImported", "已导入词表包 v{0}"),
                    VoiceGrammar.InstalledVersion);
                return;
            }

            TbWebRemoteVoicePackStatus!.Text = string.Format(
                Helpers.Localizer.S("UI_WebRemote_VoicePackImportFailed", "词表包不可用：{0}"),
                VoiceGrammarPackStore.LastError);
        }

        private void BtnWebRemoteVoicePackRemove_Click(object sender, RoutedEventArgs e)
        {
            if (TbWebRemoteVoicePackStatus == null) return;
            if (string.IsNullOrWhiteSpace(VoiceGrammar.InstalledSource))
            {
                RefreshVoicePackStatus();
                return;
            }

            var answer = ModernMessageBox.Show(
                this,
                Helpers.Localizer.S("UI_WebRemote_VoicePackRemoveConfirm", "移除词表包并回到内置词表？"),
                Helpers.Localizer.S("UI_WebRemote_VoicePackTitle", "词表包"),
                MessageBoxButton.OKCancel);
            if (answer != true) return;

            VoiceGrammarPackStore.Remove();
            TbWebRemoteVoicePackStatus!.Text = Helpers.Localizer.S("UI_WebRemote_VoicePackRemoved", "已回到内置词表");
        }

        /// <summary>Shows whether the offline model is on disk; the button next to it fills the gap.</summary>
        private void RefreshVoiceModelStatus()
        {
            if (TbWebRemoteVoiceModelStatus == null) return;

            try
            {
                TbWebRemoteVoiceModelStatus.Text = VoiceModelStore.IsInstalled(null)
                    ? Helpers.Localizer.S("UI_WebRemote_VoiceModelReady", "语音模型已就绪")
                    : string.Format(
                        Helpers.Localizer.S("UI_WebRemote_VoiceModelMissing", "语音模型未下载（约 {0} MB）"),
                        VoiceModelStore.TotalMegabytes);
            }
            catch (Exception ex)
            {
                TbWebRemoteVoiceModelStatus.Text = ex.Message;
            }
        }

        /// <summary>
        /// True while the code, not the user, moves the offline switch: loading the settings must not look
        /// like somebody asking for a 228 MB download.
        /// </summary>
        private bool _suppressVoiceOfflineToggle;

        /// <summary>
        /// The switch is the entry point for the whole feature: turning it on offers the download when the
        /// model is missing and loads it once it is there, so nobody has to hunt for a second button.
        /// </summary>
        private async void CbWebRemoteVoiceOffline_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressVoiceOfflineToggle) return;

            if (CbWebRemoteVoiceOffline?.IsChecked != true)
            {
                // Off: hand the model's memory back instead of leaving a warm session with nothing to do.
                OfflineSpeechRecognizer.Forget();
                SaveVoiceSettings();
                return;
            }

            if (!VoiceModelStore.IsInstalled(null))
            {
                var question = string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoiceModelDownloadPrompt", "离线语音需要先下载语音模型（约 {0} MB），现在下载吗？"),
                    VoiceModelStore.TotalMegabytes);
                var answer = ModernMessageBox.Show(this, question,
                    Helpers.Localizer.S("UI_WebRemote_VoiceModelDialog_Title", "语音模型"),
                    MessageBoxButton.YesNo);
                if (answer != true || !DownloadVoiceModel())
                {
                    SetVoiceOfflineChecked(false);
                    return;
                }
            }

            SetVoiceModelStatus(Helpers.Localizer.S("UI_WebRemote_VoiceModelLoading", "正在加载语音模型…"));
            await CheckVoiceModelAsync();
            SaveVoiceSettings();
        }

        /// <summary>Moves the offline switch without going through the download prompt.</summary>
        private void SetVoiceOfflineChecked(bool value)
        {
            _suppressVoiceOfflineToggle = true;
            try
            {
                if (CbWebRemoteVoiceOffline != null) CbWebRemoteVoiceOffline.IsChecked = value;
            }
            finally
            {
                _suppressVoiceOfflineToggle = false;
            }
        }

        /// <summary>Writes the status line next to the offline model row.</summary>
        private void SetVoiceModelStatus(string text)
        {
            if (TbWebRemoteVoiceModelStatus != null) TbWebRemoteVoiceModelStatus.Text = text;
        }

        /// <summary>
        /// Downloads the offline model through a window that shows its phase, speed and time left. The button
        /// stays disabled while the window is open so a second click cannot start a competing download into
        /// the same files; closing the window stops the download and keeps the part that arrived.
        /// </summary>
        private bool DownloadVoiceModel()
        {
            if (BtnWebRemoteVoiceModelDownload == null || TbWebRemoteVoiceModelStatus == null) return false;

            BtnWebRemoteVoiceModelDownload.IsEnabled = false;
            try
            {
                var dialog = new VoiceModelDownloadWindow { Owner = this };
                dialog.ShowDialog();

                if (dialog.Succeeded) return true;
                if (!dialog.WasCancelled)
                {
                    SetVoiceModelStatus(string.Format(
                        Helpers.Localizer.S("UI_WebRemote_VoiceModelFailed", "下载失败：{0}"),
                        dialog.Failure ?? string.Empty));
                    return false;
                }

                return VoiceModelStore.IsInstalled(null);
            }
            finally
            {
                BtnWebRemoteVoiceModelDownload.IsEnabled = true;
                RefreshVoiceModelStatus();
            }
        }

        /// <summary>Loads the model and runs one silent clip through it, so "ready" means it really ran.</summary>
        private async Task CheckVoiceModelAsync()
        {
            try
            {
                await Task.Run(() => OfflineSpeechRecognizer.VerifyRunnable(null));
                SetVoiceModelStatus(Helpers.Localizer.S("UI_WebRemote_VoiceModelCheckOk", "语音模型已就绪，自检通过"));
            }
            catch (Exception ex)
            {
                SetVoiceModelStatus(string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoiceModelCheckFailed", "语音模型自检失败：{0}"),
                    ex.Message));
            }
        }

        /// <summary>
        /// Frees the disk and the memory. The switch cannot stay on once the files are gone, so it is cleared
        /// and saved right away rather than leaving a setting that promises something that is not there.
        /// </summary>
        private void BtnWebRemoteVoiceModelDelete_Click(object sender, RoutedEventArgs e)
        {
            if (!VoiceModelStore.IsInstalled(null))
            {
                RefreshVoiceModelStatus();
                return;
            }

            var question = string.Format(
                Helpers.Localizer.S("UI_WebRemote_VoiceModelDeleteConfirm", "删除语音模型？以后使用离线语音需要重新下载（约 {0} MB）。"),
                VoiceModelStore.TotalMegabytes);
            var answer = ModernMessageBox.Show(this, question,
                Helpers.Localizer.S("UI_WebRemote_VoiceModelDelete", "删除模型"),
                MessageBoxButton.YesNo);
            if (answer != true) return;

            // Let go of the files before deleting them: a warm session holds the 228 MB model open.
            OfflineSpeechRecognizer.Forget();
            VoiceModelStore.Delete(null);
            SetVoiceOfflineChecked(false);
            SaveVoiceSettings();
            RefreshVoiceModelStatus();
        }

        /// <summary>Downloads the model on request, then leaves it loaded and switched on.</summary>
        private async void BtnWebRemoteVoiceModelDownload_Click(object sender, RoutedEventArgs e)
        {
            if (!DownloadVoiceModel()) return;

            SetVoiceOfflineChecked(true);
            SaveVoiceSettings();
            SetVoiceModelStatus(Helpers.Localizer.S("UI_WebRemote_VoiceModelLoading", "正在加载语音模型…"));
            await CheckVoiceModelAsync();
        }

        /// <summary>
        /// Persists just the voice settings: the switch saves itself the moment it moves, and going through
        /// the dialog's save would restart the Web Remote and pop a "settings saved" box for one checkbox.
        /// </summary>
        private void SaveVoiceSettings()
        {
            AppSettings.Current.WebRemote = BuildWebRemoteConfigFromUi();
            AppSettings.Current.Save();
        }

        /// <summary>Saves and applies the current Web Remote UI state (used when the switch is toggled).</summary>
        private void ApplyWebRemoteSettingsNow()
        {
            var config = BuildWebRemoteConfigFromUi();
            AppSettings.Current.WebRemote = config;
            AppSettings.Current.Save();
            WebRemoteManager.RestartIfNeeded();
            RefreshWebRemoteAccessPanel();
        }

        /// <summary>Rebuilds the access link and QR code from the current switch/port state.</summary>
        private void RefreshWebRemoteAccessPanel()
        {
            try
            {
                var enabled = CbWebRemoteEnabled?.IsChecked == true;
                var port = ParsePort(TbWebRemotePort?.Text, 8899);

                var host = enabled ? WebRemoteAddressHelper.GetPreferredLocalIPv4() : null;
                // The QR code targets the HTTPS address, which is the only form a phone can install; it only
                // falls back to HTTP while the certificate is unavailable (or the TLS port failed to bind).
                var useHttps = enabled && WebRemoteManager.IsTlsAvailable;
                var url = enabled
                    ? WebRemoteAddressHelper.BuildUrl(host, port, useHttps ? "https" : "http")
                    : string.Empty;
                var certUrl = enabled ? WebRemoteAddressHelper.BuildUrl(host, port) + "cert" : string.Empty;
                var hasUrl = !string.IsNullOrEmpty(url);

                if (TbWebRemoteUrl != null) TbWebRemoteUrl.Text = url;
                if (TbWebRemoteCertUrl != null) TbWebRemoteCertUrl.Text = certUrl;
                if (ImgWebRemoteQr != null) ImgWebRemoteQr.Source = hasUrl ? WebRemoteQrCode.Create(url) : null;
                if (GridWebRemoteAccess != null) GridWebRemoteAccess.Visibility = hasUrl ? Visibility.Visible : Visibility.Collapsed;
                if (TbWebRemoteCopied != null) TbWebRemoteCopied.Visibility = Visibility.Collapsed;

                if (TbWebRemoteNotEnabled != null)
                {
                    TbWebRemoteNotEnabled.Visibility = hasUrl ? Visibility.Collapsed : Visibility.Visible;
                    TbWebRemoteNotEnabled.Text = enabled
                        ? Helpers.Localizer.S("UI_WebRemote_NoAddress", "未找到局域网地址，请检查网络连接")
                        : Helpers.Localizer.S("UI_WebRemote_NotEnabled", "开启后可在同一局域网内扫码访问");
                }

                RefreshWebRemoteCertificateStatus();
            }
            catch (Exception ex)
            {
                Logger.Debug($"[WebRemote] refresh access panel failed: {ex.Message}");
            }
        }

        /// <summary>Shows whether the HTTPS certificate is ready, together with its expiry date.</summary>
        private void RefreshWebRemoteCertificateStatus()
        {
            if (TbWebRemoteCertStatus == null) return;

            try
            {
                if (WebRemoteCertificateService.TryGetServerCertificate(out var certificate) && certificate != null)
                {
                    TbWebRemoteCertStatus.Text = Helpers.Localizer.S("UI_WebRemote_CertReady", "证书已就绪")
                        + " · " + certificate.NotAfter.ToString("yyyy-MM-dd");
                }
                else
                {
                    TbWebRemoteCertStatus.Text = Helpers.Localizer.S("UI_WebRemote_CertMissing", "证书未生成");
                }
            }
            catch (Exception ex)
            {
                Logger.Debug($"[WebRemote] certificate status failed: {ex.Message}");
                TbWebRemoteCertStatus.Text = Helpers.Localizer.S("UI_WebRemote_CertMissing", "证书未生成");
            }
        }

        /// <summary>Parses a port from a text box, falling back for missing or out-of-range input.</summary>
        private static int ParsePort(string? text, int fallback)
        {
            return int.TryParse(text?.Trim(), out var parsed) && parsed > 0 && parsed <= 65535 ? parsed : fallback;
        }

        // ---- Deinterlace (反交错) 设置 ----

        /// <summary>
        /// 根据 ComboBox 的 SelectedItem.Tag 返回字符串值，缺省返回 fallback
        /// </summary>
        private static string GetComboTag(System.Windows.Controls.ComboBox? cb, string fallback)
        {
            try
            {
                if (cb == null) return fallback;
                if (cb.SelectedItem is System.Windows.Controls.ComboBoxItem item && item.Tag is string s && !string.IsNullOrEmpty(s))
                    return s;
            }
            catch { }
            return fallback;
        }

        /// <summary>
        /// 根据 tag 值选中 ComboBox 对应项，若无匹配保留当前
        /// </summary>
        private static void SetComboByTag(System.Windows.Controls.ComboBox? cb, string tag)
        {
            try
            {
                if (cb == null || string.IsNullOrEmpty(tag)) return;
                foreach (var obj in cb.Items)
                {
                    if (obj is System.Windows.Controls.ComboBoxItem item &&
                        string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                    {
                        cb.SelectedItem = item;
                        return;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Screenbox / Cinema settings chrome: keeps the existing modal window and all tabs, but
        /// presents them as the demo's left navigation page (B) or rounded overlay sheet with top
        /// segmented pills (C). Classic returns immediately so the default window is untouched.
        /// </summary>
        private void ApplyAppearanceChrome(PlaybackSettings current)
        {
            try
            {
                var profile = LibmpvIptvClient.Helpers.AppearanceProfile.Resolve(current.ThemePack, current.LayoutMode);
                if (profile == LibmpvIptvClient.Helpers.LayoutModeCatalog.Classic) return;
                if (profile == LibmpvIptvClient.Helpers.LayoutModeCatalog.Screenbox)
                {
                    Width = 1080;
                    Height = 720;
                    RootBorder.CornerRadius = new CornerRadius(8);
                    SettingsTitleBar.Height = 48;
                    SettingsContentHost.Margin = new Thickness(24, 16, 24, 16);
                    NavTabs.TabStripPlacement = Dock.Left;
                    NavTabs.Padding = new Thickness(0, 0, 16, 0);
                    NavTabs.ItemContainerStyle = (Style)FindResource("SettingsTabScreenbox");
                }
                else
                {
                    Width = 1120;
                    Height = 720;
                    RootBorder.CornerRadius = new CornerRadius(24);
                    RootBorder.BorderThickness = new Thickness(1);
                    SettingsTitleBar.Height = 44;
                    SettingsContentHost.Margin = new Thickness(18, 12, 18, 18);
                    NavTabs.TabStripPlacement = Dock.Top;
                    NavTabs.Padding = new Thickness(18, 8, 18, 0);
                    NavTabs.ItemContainerStyle = (Style)FindResource("SettingsTabCinema");
                    try
                    {
                        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
                        if (chrome != null) chrome.CornerRadius = new CornerRadius(24);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private void CbThemePack_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingAppearanceSelection) return;
            SyncAppearanceSelection(CbThemePack, CbLayoutMode);
        }

        private void CbLayoutMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingAppearanceSelection) return;
            SyncAppearanceSelection(CbLayoutMode, CbThemePack);
        }

        /// <summary>
        /// Keeps the "theme style" and "layout" dropdowns paired: Screenbox / Cinema are one
        /// combined appearance in the demos, so picking either selects the matching one in the
        /// other dropdown. Classic stays the untouched default.
        /// </summary>
        private void SyncAppearanceSelection(System.Windows.Controls.ComboBox source, System.Windows.Controls.ComboBox target)
        {
            if (source == null || target == null) return;
            if (target.SelectedIndex == source.SelectedIndex) return;
            _syncingAppearanceSelection = true;
            try { target.SelectedIndex = source.SelectedIndex; }
            finally { _syncingAppearanceSelection = false; }
        }

        private void CbDeinterlaceMode_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            try
            {
                var mode = GetComboTag(CbDeinterlaceMode, "auto");
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Deinterlace] 设置页变更模式: {mode}");
                // 立即生效：仅预览，不保存（用户在 BtnSave 时才落盘）
                _previewPlayerEngine?.SetDeinterlace(
                    mode,
                    "auto",
                    GetComboTag(CbDeinterlaceAlgo, "yadif"));
            }
            catch { }
        }

        private void CbDeinterlaceAlgo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            try
            {
                var algo = GetComboTag(CbDeinterlaceAlgo, "yadif");
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Deinterlace] 设置页变更算法: {algo}");
                _previewPlayerEngine?.SetDeinterlace(
                    GetComboTag(CbDeinterlaceMode, "auto"),
                    "auto",
                    algo);
            }
            catch { }
        }

        private void SliderVolumeGain_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtVolumeGain == null) return;
            TxtVolumeGain.Text = $"{e.NewValue:0} dB";
        }

        private void SliderVolumeMax_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtVolumeMax == null) return;
            TxtVolumeMax.Text = $"{e.NewValue:0}%";
        }

        private void SliderAudioDelay_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtAudioDelay == null) return;
            TxtAudioDelay.Text = $"{e.NewValue:0.0} s";
        }

        private void SliderBrowseRotationVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtBrowseRotationVolume == null) return;
            TxtBrowseRotationVolume.Text = $"{e.NewValue:0}%";
        }

        private void SliderBrowseHoverVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtBrowseHoverVolume == null) return;
            TxtBrowseHoverVolume.Text = $"{e.NewValue:0}%";
        }

        private void BrowseAudioToggle_Changed(object sender, RoutedEventArgs e)
        {
            UpdateBrowseAudioControlStates();
        }

        private void UpdateBrowseAudioControlStates()
        {
            if (PanelBrowseRotationVolume != null)
                PanelBrowseRotationVolume.IsEnabled = CbBrowseRotationAudio?.IsChecked == true;
            if (PanelBrowseHoverVolume != null)
                PanelBrowseHoverVolume.IsEnabled = CbBrowseLiveWallHoverAudio?.IsChecked == true;
        }

        // 预览引擎引用（由 MainWindow 在打开设置时注入，避免循环依赖）
        private Architecture.Application.Player.IPlayerEngine? _previewPlayerEngine;
        public void SetPreviewPlayerEngine(Architecture.Application.Player.IPlayerEngine? engine)
        {
            _previewPlayerEngine = engine;
        }

        private void ListCdn_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is System.Windows.Controls.ListBox lb && NetworkScrollViewer != null)
            {
                var sv = GetScrollViewer(lb);
                bool shouldHandle = false;
                if (sv == null || sv.ScrollableHeight <= 0)
                {
                    shouldHandle = true;
                }
                else
                {
                    double offset = sv.VerticalOffset;
                    bool atTop = offset <= 0;
                    bool atBottom = offset >= sv.ScrollableHeight - 1;
                    if ((e.Delta > 0 && atTop) || (e.Delta < 0 && atBottom))
                        shouldHandle = true;
                }

                if (shouldHandle)
                {
                    NetworkScrollViewer.ScrollToVerticalOffset(NetworkScrollViewer.VerticalOffset - e.Delta);
                    e.Handled = true;
                }
            }
        }

        private static System.Windows.Controls.ScrollViewer? GetScrollViewer(System.Windows.DependencyObject parent)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is System.Windows.Controls.ScrollViewer sv)
                    return sv;
                if (GetScrollViewer(child) is System.Windows.Controls.ScrollViewer found)
                    return found;
            }
            return null;
        }

        public const int VodTabIndex = 6;

        public void SelectTab(int index)
        {
            if (index >= 0 && index < NavTabs.Items.Count)
                NavTabs.SelectedIndex = index;
        }

    }
}
