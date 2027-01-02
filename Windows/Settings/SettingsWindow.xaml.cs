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
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Architecture.Core;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Update;
using LibmpvIptvClient.Architecture.Presentation.View;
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
        private readonly SettingsEpgDrawerViewModel _epgDrawerViewModel = new();
        private readonly SettingsTimeshiftDrawerViewModel _timeshiftDrawerViewModel = new();
        private readonly SettingsLogoDrawerViewModel _logoDrawerViewModel = new();
        private readonly SettingsRecordingDrawerViewModel _recordingDrawerViewModel = new();
        private readonly SettingsReplayDrawerViewModel _replayDrawerViewModel = new();
        private readonly SettingsSaveCoordinatorViewModel _saveCoordinator;
        private readonly SettingsWebDavActionsViewModel _webDavActionsViewModel;
        private readonly SettingsShellActionsViewModel _shellActionsViewModel = new();
        private readonly SettingsLegalActionsViewModel _legalActionsViewModel;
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
        private string _currentVersion = "0.0.0";
        private UpdateFlowCoordinator? _updateCoordinator;

        /// <summary>The settings dialog lives in the main window flow; the coordinator opens the update window.</summary>
        public void SetUpdateCoordinator(UpdateFlowCoordinator? coordinator) => _updateCoordinator = coordinator;
        
        // private FrameworkElement? _currentDrawer;

        public SettingsWindow(PlaybackSettings current, IEnumerable<string>? browseGroups = null)
        {
            InitializeComponent();
            _currentVersion = ResolveCurrentVersion();
            Logger.Info($"[Settings] 设置窗口已打开: version={_currentVersion} language={current?.Language} theme={current?.ThemeMode} update_channel={current?.UpdateChannel} cdn_count={current?.UpdateCdnMirrors?.Count ?? 0}");
            LoadBrowseScopeOptions(browseGroups, current.BrowseScopeGroup);
            try
            {
                VodSettingsControl?.LoadSettings(current?.Vod);
                Logger.Debug($"[Settings] 点播设置分区已加载: section=vod enabled={current?.Vod?.Enabled} outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 点播设置分区加载失败: section=vod reason={ex.Message} outcome=failed");
            }
            try
            {
                RealtimeTranslationControl?.LoadSettings(current?.RealtimeTranslation);
                Logger.Debug($"[Settings] 实时翻译字幕分区已加载: section=realtime_translation enabled={current?.RealtimeTranslation?.Enabled} outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 实时翻译字幕分区加载失败: section=realtime_translation reason={ex.Message} outcome=failed");
            }
            PreviewKeyDown += Settings_PreviewKeyDown;
            try
            {
                var legalService = SrcBoxArchitectureHost.Kernel.Resolve<ISettingsLegalDocumentService>();
                var localizationService = SrcBoxArchitectureHost.Kernel.Resolve<ILocalizationService>();
                var webDavService = SrcBoxArchitectureHost.Kernel.Resolve<IWebDavSettingsService>();
                var themeService = SrcBoxArchitectureHost.Kernel.Resolve<IThemeTitleBarService>();
                _legalDocumentsViewModel = new SettingsLegalDocumentsViewModel(legalService, localizationService);
                _webDavViewModel = new SettingsWebDavViewModel(localizationService, webDavService);
                _webDavActionsViewModel = new SettingsWebDavActionsViewModel(_webDavViewModel, localizationService);
                _legalActionsViewModel = new SettingsLegalActionsViewModel(_legalDocumentsViewModel, localizationService);
                _windowUiActionsViewModel = new SettingsWindowUiActionsViewModel(_appearanceViewModel, _timeOverrideViewModel, themeService, localizationService);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 解析设置依赖失败，回退到本地实现: reason={ex.Message} outcome=fallback");
                var localizationService = new ResourceLocalizationService();
                var webDavService = new WebDavSettingsService(localizationService);
                var themeService = new WindowsTitleBarThemeService();
                _legalDocumentsViewModel = new SettingsLegalDocumentsViewModel(
                    new SettingsLegalDocumentService(LibmpvIptvClient.Services.HttpClientService.Instance.Client),
                    localizationService);
                _webDavViewModel = new SettingsWebDavViewModel(localizationService, webDavService);
                _webDavActionsViewModel = new SettingsWebDavActionsViewModel(_webDavViewModel, localizationService);
                _legalActionsViewModel = new SettingsLegalActionsViewModel(_legalDocumentsViewModel, localizationService);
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
            SetComboByTag(CbMultiScreenDecoder, MultiScreenDecodeOptions.Normalize(current.MultiScreenDecoder));
            TbCacheSecs.Text = current.CacheSecs.ToString(CultureInfo.InvariantCulture);
            TbMaxBytes.Text = current.DemuxerMaxBytesMiB.ToString(CultureInfo.InvariantCulture);
            TbMaxBackBytes.Text = current.DemuxerMaxBackBytesMiB.ToString(CultureInfo.InvariantCulture);
            TbFccPrefetch.Text = current.FccPrefetchCount.ToString(CultureInfo.InvariantCulture);
            TbSourceTimeout.Text = current.SourceTimeoutSec.ToString(CultureInfo.InvariantCulture);
            if (TbLiveReconnectWait != null)
                TbLiveReconnectWait.Text = LibmpvIptvClient.Architecture.Application.Player.LiveReconnectController
                    .ClampWaitSeconds(current.LiveReconnectWaitSec).ToString(CultureInfo.InvariantCulture);
            SetOptimizationControls(current.Optimizations ?? new PlaybackOptimizationSettings());

            // Deinterlace (反交错) - 三选一下拉框 + 算法下拉
            try
            {
                SetComboByTag(CbDeinterlaceMode, string.IsNullOrWhiteSpace(current.Deinterlace) ? "auto" : current.Deinterlace);
                SetComboByTag(CbDeinterlaceAlgo, string.IsNullOrWhiteSpace(current.DeinterlaceAlgorithm) ? "yadif" : current.DeinterlaceAlgorithm);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 加载反交错控件失败: section=deinterlace reason={ex.Message} outcome=failed");
            }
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
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 加载音频控件失败: section=audio reason={ex.Message} outcome=failed");
            }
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
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 加载播放设置控件失败: section=playback reason={ex.Message} outcome=failed");
            }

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
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 加载 HTTP/RTSP 头设置控件失败: section=http_headers reason={ex.Message} outcome=failed");
            }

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
                catch (Exception ex)
                {
                    Logger.Warn($"[Settings] 加载时间覆盖控件失败: section=time_override reason={ex.Message} outcome=failed");
                }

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
                catch (Exception ex)
                {
                    Logger.Warn($"[Settings] 加载 Web Remote 设置控件失败: section=webremote reason={ex.Message} outcome=failed");
                }

                RefreshWebRemoteAccessPanel();

                // 频道快照预览
                try
                {
                    if (CbChannelPreview != null) CbChannelPreview.IsChecked = current.EnableChannelPreview;
                    if (TbChannelPreviewWidth != null) TbChannelPreviewWidth.Text = current.ChannelPreviewWidth.ToString();
                    if (TbChannelPreviewHeight != null) TbChannelPreviewHeight.Text = current.ChannelPreviewHeight.ToString();
                    if (TbChannelPreviewConcurrent != null) TbChannelPreviewConcurrent.Text = current.ChannelPreviewMaxConcurrent.ToString();
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Settings] 加载频道预览控件失败: section=channel_preview reason={ex.Message} outcome=failed");
                }

                // 源健康检查（开关 + 探测并发数）
                try
                {
                    if (CbSourceHealthEnable != null) CbSourceHealthEnable.IsChecked = current.EnableSourceHealthScan;
                    if (TbSourceHealthConcurrent != null) TbSourceHealthConcurrent.Text = current.SourceHealthMaxConcurrent.ToString();
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Settings] 加载源健康检查控件失败: section=source_health reason={ex.Message} outcome=failed");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 加载设置分区控件失败: section=controls reason={ex.Message} outcome=failed");
            }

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
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 加载界面语言/主题控件失败: section=appearance reason={ex.Message} outcome=failed");
            }
            // CDN
            _cdnViewModel.Load(current.UpdateCdnMirrors);
            ListCdn.ItemsSource = _cdnViewModel.CdnList;
            
            if (TxtVersionInline != null) TxtVersionInline.Text = $"v{_currentVersion}";
            try { SetComboByTag(CbUpdateChannel, UpdateChannelOptions.Normalize(current.UpdateChannel)); } catch { }
            
            try
            {
                SetWebDavFields(current.WebDav);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 回填 WebDAV 字段失败: reason={ex.Message} outcome=failed");
            }
            Logger.Info($"[Settings] 设置窗口初始化完成: version={_currentVersion} language={current?.Language} theme={current?.ThemeMode} update_channel={UpdateChannelOptions.Normalize(current?.UpdateChannel)} cdn_count={_cdnViewModel.CdnList.Count} webdav_enabled={current?.WebDav?.Enabled} outcome=ok");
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
                Logger.Debug($"[Settings] WebDAV 字段已回填: section=webdav enabled={state.Enabled} base_url={state.BaseUrl} username={state.Username} has_credential={!string.IsNullOrEmpty(state.Token)} self_signed={state.AllowSelfSignedCert}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 回填 WebDAV 字段失败: section=webdav reason={ex.Message} outcome=failed");
            }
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
                ReadOptimizationFormState(),
                TbLiveReconnectWait?.Text ?? "30",
                GetComboTag(CbMultiScreenDecoder, MultiScreenDecodeOptions.Auto));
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
            Logger.Info("[Settings] 用户关闭全部播放优化并保存: section=optimizations target=off outcome=apply");
            SetOptimizationControls(new PlaybackOptimizationSettings());
            BtnSave_Click(sender, e);
        }

        void BtnOptimizationsRecommend_Click(object sender, RoutedEventArgs e)
        {
            var current = AppSettings.Current?.Optimizations ?? new PlaybackOptimizationSettings();
            if (!PlaybackOptimizationBackup.TrySave(current, null, out var error))
            {
                Logger.Warn($"[Settings] 备份当前优化设置失败，未应用推荐优化: section=optimizations reason={error} outcome=failed");
                ShowOptimizationError(
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("UI_Optimizations_BackupFailed", "无法备份当前优化设置，未应用推荐优化"),
                    error);
                return;
            }
            var recommended = new PlaybackOptimizationSettings();
            recommended.CopyFrom(current);
            recommended.ApplyRecommended(DateTime.UtcNow);
            SetOptimizationControls(recommended);
            Logger.Info($"[Settings] 已应用推荐播放优化并保存: section=optimizations applied_at={recommended.AppliedRecommendationUtc} outcome=apply");
            BtnSave_Click(sender, e);
        }

        void BtnOptimizationsRestore_Click(object sender, RoutedEventArgs e)
        {
            var backup = PlaybackOptimizationBackup.TryLoad(null, out var error);
            if (backup == null)
            {
                Logger.Warn($"[Settings] 没有可恢复的优化设置备份: section=optimizations reason={error} outcome=failed");
                ShowOptimizationError(
                    LibmpvIptvClient.Helpers.ResxLocalizer.Get("UI_Optimizations_BackupMissing", "没有可恢复的优化设置备份"),
                    error);
                return;
            }
            SetOptimizationControls(backup);
            Logger.Info("[Settings] 已从备份恢复播放优化并保存: section=optimizations outcome=restore");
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
                Logger.Info($"[Settings] 设置窗口重新加载开始: language={s.Language} theme={s.ThemeMode} update_channel={UpdateChannelOptions.Normalize(s.UpdateChannel)} cdn_count={s.UpdateCdnMirrors?.Count ?? 0} webdav_enabled={s.WebDav?.Enabled} outcome=start");
                // 基础播放设置
                var pState = _playbackViewModel.BuildFormState(s);
                SetComboByTag(CbDecoder, pState.Decoder);
                SetComboByTag(CbMultiScreenDecoder, pState.MultiScreenDecoder);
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
                if (TbLiveReconnectWait != null) TbLiveReconnectWait.Text = pState.LiveReconnectWait;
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
                try { RealtimeTranslationControl?.LoadSettings(s.RealtimeTranslation); } catch { }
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
                // CDN 列表
                _cdnViewModel.Load(s.UpdateCdnMirrors);
                ListCdn.ItemsSource = _cdnViewModel.CdnList;
                try { SetComboByTag(CbUpdateChannel, UpdateChannelOptions.Normalize(s.UpdateChannel)); } catch { }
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
                Logger.Info($"[Settings] 设置窗口重新加载完成: language={s.Language} theme={s.ThemeMode} update_channel={UpdateChannelOptions.Normalize(s.UpdateChannel)} cdn_count={s.UpdateCdnMirrors?.Count ?? 0} webdav_enabled={s.WebDav?.Enabled} outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 设置窗口重新加载失败: reason={ex.Message} outcome=failed");
            }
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
                var oldModeIndex = _prevModeIndex;
                var prompt = _windowUiActionsViewModel.BuildModeChangePrompt(idx);
                if (prompt.ShouldConfirm)
                {
                    var ok = ModernMessageBox.Show(this, prompt.Message, prompt.Title, MessageBoxButton.YesNo) == true;
                    if (!ok)
                    {
                        Logger.Info($"[Settings] 时间覆盖模式切换已取消: section=time_override old_mode_index={_prevModeIndex} requested_mode_index={idx} outcome=cancelled");
                        CbTimeOverrideMode.SelectedIndex = _prevModeIndex;
                        return;
                    }
                }
                _prevModeIndex = idx;
                Logger.Info($"[Settings] 时间覆盖模式已切换: section=time_override old_mode_index={oldModeIndex} new_mode_index={idx} outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 时间覆盖模式切换处理失败: section=time_override reason={ex.Message} outcome=failed");
            }
        }
        void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            Logger.Info($"[Settings] 开始保存设置: language_index={CbLanguage?.SelectedIndex ?? 0} theme_index={CbTheme?.SelectedIndex ?? 0} update_channel={UpdateChannelOptions.Normalize(GetComboTag(CbUpdateChannel, UpdateChannelOptions.StableTag))} outcome=start");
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
                Logger.Warn($"[Settings] 保存已取消，点播设置校验失败: section=vod reason={vodError} outcome=cancelled");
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

            var realtimeError = RealtimeTranslationControl?.ValidateSettings();
            if (realtimeError != null)
            {
                Logger.Warn($"[Settings] 保存已取消，实时翻译字幕设置校验失败: section=realtime_translation reason={realtimeError} outcome=cancelled");
                try { NavTabs.SelectedItem = TabRealtimeSubtitle; } catch { }
                try
                {
                    ModernMessageBox.Show(this, realtimeError,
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
                    VodSettingsControl!.BuildSaveConfig());
            }
            catch (Exception ex)
            {
                // Building the settings object used to fall back to a fresh default instance, which then
                // overwrote and persisted the user's whole configuration because of one unexpected error
                // while reading the form. Abort the save instead and say so.
                try { Logger.Error($"[Settings] 构建设置失败，本次保存已取消: reason={ex.Message} outcome=cancelled exception={ex}"); } catch { }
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
            // Real-time translation subtitle settings (DPAPI re-encryption happens inside the view model)
            try { s.RealtimeTranslation = RealtimeTranslationControl?.BuildSaveConfig() ?? s.RealtimeTranslation; } catch (Exception ex) { Logger.Warn($"[Settings] 保存实时翻译字幕设置失败，已跳过该分区: section=realtime_translation reason={ex.Message} outcome=skipped"); }

            // Save HTTP/RTSP Header settings
            s.HttpHeaders = ReadHttpHeaderFormState();

            // Update channel: saved with the rest of the settings; everything update related reads it back.
            try { s.UpdateChannel = UpdateChannelOptions.Normalize(GetComboTag(CbUpdateChannel, UpdateChannelOptions.StableTag)); } catch (Exception ex) { Logger.Warn($"[Settings] 读取更新通道失败，保存时沿用原通道: section=update reason={ex.Message} outcome=fallback"); }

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
                Logger.Debug($"[Settings] Web Remote 设置已从界面回收: section=webremote enabled={s.WebRemote.Enabled} port={s.WebRemote.HttpPort} require_password={s.WebRemote.RequirePassword} show_channels={s.WebRemote.ShowChannelList} show_epg={s.WebRemote.ShowEpgList} voice_enabled={s.WebRemote.Voice?.Enabled} outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 保存 Web Remote 设置失败，已跳过该分区: section=webremote reason={ex.Message} outcome=skipped");
            }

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

            var oldSavedLanguage = AppSettings.Current.Language;
            var oldSavedTheme = AppSettings.Current.ThemeMode;
            var oldSavedUpdateChannel = UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel);
            Result = s;
            ApplySettingsRequested?.Invoke(s);

            if (!string.Equals(oldSavedLanguage ?? "", s.Language ?? "", StringComparison.OrdinalIgnoreCase))
                Logger.Info($"[Settings] 界面语言切换已保存: section=appearance old={oldSavedLanguage} new={s.Language} outcome=ok");
            if (!string.Equals(oldSavedTheme ?? "System", s.ThemeMode ?? "System", StringComparison.OrdinalIgnoreCase))
                Logger.Info($"[Settings] 主题模式切换已保存: section=appearance old={oldSavedTheme} new={s.ThemeMode} outcome=ok");
            if (!string.Equals(oldSavedUpdateChannel, UpdateChannelOptions.Normalize(s.UpdateChannel), StringComparison.Ordinal))
                Logger.Info($"[Settings] 更新通道切换已保存: section=update old={oldSavedUpdateChannel} new={UpdateChannelOptions.Normalize(s.UpdateChannel)} outcome=ok");
            Logger.Info($"[Settings] 设置保存完成: language={s.Language} theme={s.ThemeMode} update_channel={UpdateChannelOptions.Normalize(s.UpdateChannel)} decoder={s.Decoder} cache_secs={s.CacheSecs} replay_enabled={s.Replay?.Enabled} timeshift_enabled={s.Timeshift?.Enabled} epg_enabled={s.Epg?.Enabled} logo_enabled={s.Logo?.Enabled} recording_enabled={s.Recording?.Enabled} vod_enabled={s.Vod?.Enabled} cdn_count={s.UpdateCdnMirrors?.Count ?? 0} webdav_enabled={s.WebDav?.Enabled} time_override_enabled={s.TimeOverride?.Enabled} outcome=ok");

            ModernMessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_SettingsSaved", "设置已保存"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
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
            catch (Exception ex)
            {
                Logger.Error($"[Settings] WebDAV 连接测试异常: reason={ex.Message} outcome=failed");
            }
        }
        async void BtnTestHttp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var url = TbTestUrl?.Text?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(url))
                {
                    Logger.Warn("[Settings] HTTP 测试已取消: reason=empty_url outcome=cancelled");
                    ModernMessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_TestUrlRequired", "请输入测试URL"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
                    return;
                }
                Logger.Info($"[Settings] HTTP 测试开始: url={url}");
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
                    Logger.Info($"[Settings] HTTP 测试已启动: url={url} outcome=started");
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
                Logger.Error($"[Settings] HTTP 测试失败: url={TbTestUrl?.Text?.Trim()} reason={ex.Message} outcome=failed");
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
                    Logger.Warn("[Settings] RTSP 测试已取消: reason=empty_url outcome=cancelled");
                    ModernMessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_TestUrlRequired", "请输入测试URL"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK);
                    return;
                }
                Logger.Info($"[Settings] RTSP 测试开始: url={url}");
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
                    Logger.Info($"[Settings] RTSP 测试已启动: url={url} outcome=started");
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
                Logger.Error($"[Settings] RTSP 测试失败: url={TbTestUrl?.Text?.Trim()} reason={ex.Message} outcome=failed");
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
            catch (Exception ex)
            {
                Logger.Error($"[Settings] WebDAV 用户数据备份异常: reason={ex.Message} outcome=failed");
            }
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
                    if (confirm != true)
                    {
                        Logger.Info("[Settings] 用户取消了 WebDAV 用户数据恢复: outcome=cancelled");
                        return;
                    }
                }
                var result = await _webDavActionsViewModel.RestoreUserDataAsync(ReadWebDavFormState(), dir);
                ModernMessageBox.Show(this, result.Message, result.Title, MessageBoxButton.OK);
                try
                {
                    if (result.ShouldReload)
                    {
                        Logger.Info("[Settings] WebDAV 用户数据恢复后重新加载设置: outcome=ok");
                        var reloaded = PlaybackSettings.Load();
                        AppSettings.Current = reloaded;
                        ReloadFromSettings(reloaded);
                        ApplySettingsRequested?.Invoke(reloaded);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Settings] WebDAV 恢复后重新加载设置失败: reason={ex.Message} outcome=failed");
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[Settings] WebDAV 用户数据恢复失败: reason={ex.Message} outcome=failed");
            }
        }
        async void BtnWebDavTestRecordingsWrite_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = await _webDavActionsViewModel.TestRecordingsWriteAsync(ReadWebDavFormState());
                ModernMessageBox.Show(this, result.Message, result.Title, MessageBoxButton.OK);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] WebDAV 录制目录写入测试失败: reason={ex.Message} outcome=failed");
            }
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
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 生成回看时间覆盖预览失败: kind=replay reason={ex.Message} outcome=failed");
            }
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
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 生成时移时间覆盖预览失败: kind=timeshift reason={ex.Message} outcome=failed");
            }
        }

        void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Logger.Info("[Settings] 用户取消设置修改: outcome=cancelled");
            try { Close(); } catch { }
        }
        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            Logger.Info($"[Settings] 设置窗口已关闭: version={_currentVersion} outcome=closed");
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
            var selected = "unknown";
            try
            {
                selected = UpdateChannelOptions.Normalize(GetComboTag(CbUpdateChannel, UpdateChannelOptions.StableTag));
                Logger.Info($"[Settings] 设置页请求检查更新: section=update channel={selected} coordinator={(_updateCoordinator != null)} outcome=start");
                if (_updateCoordinator != null)
                {
                    _updateCoordinator.OpenFromSettings(this, selected);
                    return;
                }

                // Fallback for a settings dialog created outside the main window flow: the same single
                // update window, no prompt, no inline result.
                var savedChannel = UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel);
                if (!string.Equals(selected, savedChannel, StringComparison.Ordinal))
                {
                    Logger.Info($"[Settings] 更新通道已切换: section=update old={savedChannel} new={selected} outcome=ok");
                    AppSettings.Current.UpdateChannel = selected;
                    AppSettings.Current.KnownNewerRelease = null;
                    AppSettings.Current.KnownNewerVersion = "";
                    AppSettings.Current.Save();
                }
                var service = new GithubUpdateService(LibmpvIptvClient.Services.HttpClientService.Instance.Client);
                var vm = new UpdateWindowViewModel(service, UpdatePackageStore.Default,
                    new ResumableUpdateDownloader(UpdatePackageStore.Default), UpdateChannelOptions.Parse(selected));
                var dlg = new UpdateDialog(vm)
                {
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Topmost = Topmost,
                };
                Logger.Info($"[Settings] 打开独立更新窗口: section=update channel={selected} outcome=open");
                dlg.ShowDialog();
                Logger.Info($"[Settings] 独立更新窗口已关闭: section=update channel={selected} outcome=closed");
            }
            catch (Exception ex)
            {
                Logger.Error($"[Settings] 打开更新检查失败: section=update channel={selected} reason={ex.Message} outcome=failed");
            }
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
            catch (Exception ex)
            {
                Logger.Error($"[Settings] CDN 测速失败: section=cdn reason={ex.Message} outcome=failed");
            }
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
            catch (Exception ex)
            {
                Logger.Error($"[Settings] 打开开源许可证失败: document=license reason={ex.Message} outcome=failed");
            }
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
            catch (Exception ex)
            {
                Logger.Error($"[Settings] 打开第三方声明失败: document=third_party reason={ex.Message} outcome=failed");
            }
        }
        /// <summary>Current running version for the app card; does not require a network client.</summary>
        private static string ResolveCurrentVersion()
        {
            try { return SrcBoxArchitectureHost.Kernel.Resolve<IUpdateService>().GetCurrentVersion(); }
            catch (Exception ex)
            {
                Logger.Debug($"[Settings] 从内核解析更新服务失败，回退到本地版本读取: section=update reason={ex.Message} outcome=fallback");
                try { return new GithubUpdateService(LibmpvIptvClient.Services.HttpClientService.Instance.Client).GetCurrentVersion(); }
                catch (Exception inner)
                {
                    Logger.Warn($"[Settings] 读取当前程序版本失败: section=update reason={inner.Message} fallback=0.0.0 outcome=failed");
                    return "0.0.0";
                }
            }
        }

        /// <summary>Opens the official website in the browser, localized to the current interface language.</summary>
        void OfficialSite_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try
            {
                var language = AppSettings.Current.Language;
                if (string.IsNullOrWhiteSpace(language)) language = CultureInfo.CurrentUICulture.Name;
                _shellActionsViewModel.OpenUrl(LibmpvIptvClient.Helpers.OfficialSiteLink.Resolve(language));
                e.Handled = true;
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
                    Logger.Info($"[Settings] Web Remote 开关已切换: section=webremote old={current.Enabled} new={desired} outcome=apply");
                    ApplyWebRemoteSettingsNow();
                    return;
                }
                Logger.Debug($"[Settings] Web Remote 开关未变化: section=webremote enabled={desired} outcome=noop");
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
                Logger.Info($"[Settings] Web Remote 证书已重新生成: section=webremote restarted={AppSettings.Current.WebRemote?.Enabled == true} outcome=ok");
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
                if (string.IsNullOrWhiteSpace(url))
                {
                    Logger.Debug("[Settings] 复制 Web Remote 地址被跳过: section=webremote reason=empty_url outcome=noop");
                    return;
                }

                System.Windows.Clipboard.SetText(url);
                Logger.Info($"[Settings] 已复制 Web Remote 地址: section=webremote url={url} outcome=ok");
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
            if (!int.TryParse(TbWebRemoteMaxEpgItems?.Text?.Trim(), out var maxEpgItems))
            {
                maxEpgItems = 50;
                Logger.Warn($"[Settings] Web Remote 节目指南条数无效，使用默认值: section=webremote field=max_epg_items value={TbWebRemoteMaxEpgItems?.Text} fallback=50");
            }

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
            if (!double.TryParse(TbWebRemoteVoiceVolumeStep?.Text?.Trim(), out step))
            {
                step = 10.0;
                Logger.Warn($"[Settings] 语音音量步长无效，使用默认值: section=voice field=volume_step value={TbWebRemoteVoiceVolumeStep?.Text} fallback=10");
            }

            var wakeWords = (TbWebRemoteVoiceWakeWords?.Text ?? "")
                .Split(new[] { '|', ',', '，', '、', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Trim())
                .Where(w => w.Length > 0)
                .Distinct()
                .ToList();

            var hint = VoiceTimeParser.DefaultTimeHintMinutes;
            if (!int.TryParse(TbWebRemoteVoiceTimeHint?.Text?.Trim(), out hint))
            {
                hint = VoiceTimeParser.DefaultTimeHintMinutes;
                Logger.Warn($"[Settings] 语音时间提示无效，使用默认值: section=voice field=time_hint_minutes value={TbWebRemoteVoiceTimeHint?.Text} fallback={hint}");
            }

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
                Logger.Warn($"[Settings] 语音词表包不可用: section=voice reason={error} outcome=failed");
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
            Logger.Info($"[Settings] 语音词表包检查开始: section=voice lang={PackLanguage()} manifests={VoiceGrammarPackStore.ManifestUrls().Count} outcome=start");
            try
            {
                TbWebRemoteVoicePackStatus!.Text = Helpers.Localizer.S("UI_WebRemote_VoicePackChecking", "正在检查词表包…");
                var manifest = await VoiceGrammarPackStore.FetchManifestAsync(
                    VoiceGrammarPackStore.ManifestUrls(), System.Threading.CancellationToken.None);
                var entry = VoiceGrammarPackStore.Update(manifest, PackLanguage());
                if (entry == null)
                {
                    RefreshVoicePackStatus();
                    Logger.Info($"[Settings] 语音词表包已是最新: section=voice version={VoiceGrammar.InstalledVersion} outcome=up_to_date");
                    TbWebRemoteVoicePackStatus!.Text = string.Format(
                        Helpers.Localizer.S("UI_WebRemote_VoicePackUpToDate", "词表包已是最新（v{0}）"),
                        VoiceGrammar.InstalledVersion);
                    return;
                }

                var ok = await VoiceGrammarPackStore.InstallAsync(entry, null, System.Threading.CancellationToken.None);
                if (ok)
                {
                    RefreshVoicePackStatus();
                    Logger.Info($"[Settings] 语音词表包已更新: section=voice version={VoiceGrammar.InstalledVersion} lang={VoiceGrammar.InstalledLang} outcome=ok");
                    return;
                }

                Logger.Warn($"[Settings] 语音词表包更新失败: section=voice reason={VoiceGrammarPackStore.LastError} outcome=failed");
                TbWebRemoteVoicePackStatus!.Text = string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoicePackFailed", "词表包更新失败：{0}"),
                    VoiceGrammarPackStore.LastError);
            }
            catch (Exception ex)
            {
                Logger.Error($"[Settings] 语音词表包检查异常: section=voice reason={ex.Message} outcome=failed");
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
            if (dialog.ShowDialog(this) != true)
            {
                Logger.Debug("[Settings] 导入语音词表包已取消: section=voice outcome=cancelled");
                return;
            }

            if (VoiceGrammarPackStore.InstallFromFile(dialog.FileName))
            {
                RefreshVoicePackStatus();
                Logger.Info($"[Settings] 语音词表包已导入: section=voice file={dialog.FileName} version={VoiceGrammar.InstalledVersion} lang={VoiceGrammar.InstalledLang} outcome=ok");
                TbWebRemoteVoicePackStatus!.Text = string.Format(
                    Helpers.Localizer.S("UI_WebRemote_VoicePackImported", "已导入词表包 v{0}"),
                    VoiceGrammar.InstalledVersion);
                return;
            }

            Logger.Warn($"[Settings] 导入语音词表包失败: section=voice file={dialog.FileName} reason={VoiceGrammarPackStore.LastError} outcome=failed");
            TbWebRemoteVoicePackStatus!.Text = string.Format(
                Helpers.Localizer.S("UI_WebRemote_VoicePackImportFailed", "词表包不可用：{0}"),
                VoiceGrammarPackStore.LastError);
        }

        private void BtnWebRemoteVoicePackRemove_Click(object sender, RoutedEventArgs e)
        {
            if (TbWebRemoteVoicePackStatus == null) return;
            if (string.IsNullOrWhiteSpace(VoiceGrammar.InstalledSource))
            {
                Logger.Debug("[Settings] 移除语音词表包被跳过: section=voice reason=using_builtin outcome=noop");
                RefreshVoicePackStatus();
                return;
            }

            var answer = ModernMessageBox.Show(
                this,
                Helpers.Localizer.S("UI_WebRemote_VoicePackRemoveConfirm", "移除词表包并回到内置词表？"),
                Helpers.Localizer.S("UI_WebRemote_VoicePackTitle", "词表包"),
                MessageBoxButton.OKCancel);
            if (answer != true)
            {
                Logger.Info("[Settings] 用户取消移除语音词表包: section=voice outcome=cancelled");
                return;
            }

            VoiceGrammarPackStore.Remove();
            Logger.Info($"[Settings] 语音词表包已移除，回到内置词表: section=voice version={VoiceGrammar.InstalledVersion} outcome=ok");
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
                Logger.Warn($"[Settings] 刷新离线语音模型状态失败: section=voice reason={ex.Message} outcome=failed");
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
                Logger.Info("[Settings] 离线语音已关闭: section=voice outcome=ok");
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
                    Logger.Warn($"[Settings] 离线语音开启已取消: section=voice reason={(answer != true ? "download_declined" : "download_failed")} outcome=cancelled");
                    SetVoiceOfflineChecked(false);
                    return;
                }
            }

            SetVoiceModelStatus(Helpers.Localizer.S("UI_WebRemote_VoiceModelLoading", "正在加载语音模型…"));
            await CheckVoiceModelAsync();
            SaveVoiceSettings();
            Logger.Info("[Settings] 离线语音已开启: section=voice outcome=ok");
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
            Logger.Info($"[Settings] 离线语音模型下载开始: section=voice total_mb={VoiceModelStore.TotalMegabytes} outcome=start");
            try
            {
                var dialog = new VoiceModelDownloadWindow { Owner = this };
                dialog.ShowDialog();

                if (dialog.Succeeded)
                {
                    Logger.Info("[Settings] 离线语音模型下载完成: section=voice outcome=ok");
                    return true;
                }
                if (!dialog.WasCancelled)
                {
                    Logger.Warn($"[Settings] 离线语音模型下载失败: section=voice reason={dialog.Failure} outcome=failed");
                    SetVoiceModelStatus(string.Format(
                        Helpers.Localizer.S("UI_WebRemote_VoiceModelFailed", "下载失败：{0}"),
                        dialog.Failure ?? string.Empty));
                    return false;
                }

                Logger.Info($"[Settings] 离线语音模型下载已取消: section=voice installed={VoiceModelStore.IsInstalled(null)} outcome=cancelled");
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
                Logger.Info("[Settings] 离线语音模型自检通过: section=voice outcome=ok");
                SetVoiceModelStatus(Helpers.Localizer.S("UI_WebRemote_VoiceModelCheckOk", "语音模型已就绪，自检通过"));
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 离线语音模型自检失败: section=voice reason={ex.Message} outcome=failed");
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
                Logger.Debug("[Settings] 删除离线语音模型被跳过: section=voice reason=not_installed outcome=noop");
                RefreshVoiceModelStatus();
                return;
            }

            var question = string.Format(
                Helpers.Localizer.S("UI_WebRemote_VoiceModelDeleteConfirm", "删除语音模型？以后使用离线语音需要重新下载（约 {0} MB）。"),
                VoiceModelStore.TotalMegabytes);
            var answer = ModernMessageBox.Show(this, question,
                Helpers.Localizer.S("UI_WebRemote_VoiceModelDelete", "删除模型"),
                MessageBoxButton.YesNo);
            if (answer != true)
            {
                Logger.Info("[Settings] 用户取消删除离线语音模型: section=voice outcome=cancelled");
                return;
            }

            // Let go of the files before deleting them: a warm session holds the 228 MB model open.
            OfflineSpeechRecognizer.Forget();
            VoiceModelStore.Delete(null);
            SetVoiceOfflineChecked(false);
            SaveVoiceSettings();
            RefreshVoiceModelStatus();
            Logger.Info("[Settings] 离线语音模型已删除: section=voice outcome=ok");
        }

        /// <summary>Downloads the model on request, then leaves it loaded and switched on.</summary>
        private async void BtnWebRemoteVoiceModelDownload_Click(object sender, RoutedEventArgs e)
        {
            if (!DownloadVoiceModel()) return;

            SetVoiceOfflineChecked(true);
            SaveVoiceSettings();
            SetVoiceModelStatus(Helpers.Localizer.S("UI_WebRemote_VoiceModelLoading", "正在加载语音模型…"));
            await CheckVoiceModelAsync();
            Logger.Info("[Settings] 离线语音模型已下载并启用: section=voice outcome=ok");
        }

        /// <summary>
        /// Persists just the voice settings: the switch saves itself the moment it moves, and going through
        /// the dialog's save would restart the Web Remote and pop a "settings saved" box for one checkbox.
        /// </summary>
        private void SaveVoiceSettings()
        {
            var config = BuildWebRemoteConfigFromUi();
            AppSettings.Current.WebRemote = config;
            AppSettings.Current.Save();
            Logger.Info($"[Settings] 语音设置已保存: section=voice enabled={config.Voice?.Enabled} offline={config.Voice?.OfflineEnabled} hands_free={config.Voice?.HandsFree} speak_back={config.Voice?.SpeakBack} outcome=ok");
        }

        /// <summary>Saves and applies the current Web Remote UI state (used when the switch is toggled).</summary>
        private void ApplyWebRemoteSettingsNow()
        {
            var config = BuildWebRemoteConfigFromUi();
            AppSettings.Current.WebRemote = config;
            AppSettings.Current.Save();
            WebRemoteManager.RestartIfNeeded();
            RefreshWebRemoteAccessPanel();
            Logger.Info($"[Settings] Web Remote 设置已实时应用: section=webremote enabled={config.Enabled} port={config.HttpPort} require_password={config.RequirePassword} outcome=ok");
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
                Logger.Debug($"[Settings] Web Remote 访问面板已刷新: section=webremote enabled={enabled} https={useHttps} url={url} has_url={hasUrl} outcome=ok");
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
            if (int.TryParse(text?.Trim(), out var parsed) && parsed > 0 && parsed <= 65535)
                return parsed;
            Logger.Debug($"[Settings] Web Remote 端口无效，使用回退值: section=webremote value={text} fallback={fallback}");
            return fallback;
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
                Logger.Info($"[Settings] 反交错模式预览已应用: section=deinterlace mode={mode} algo={GetComboTag(CbDeinterlaceAlgo, "yadif")} outcome=preview");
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
                Logger.Info($"[Settings] 反交错算法预览已应用: section=deinterlace mode={GetComboTag(CbDeinterlaceMode, "auto")} algo={algo} outcome=preview");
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
        public const int NetworkTabIndex = 7;
        public const int RealtimeSubtitleTabIndex = 8;

        public void SelectTab(int index)
        {
            if (index >= 0 && index < NavTabs.Items.Count)
            {
                NavTabs.SelectedIndex = index;
                Logger.Info($"[Settings] 设置页签已切换: tab_index={index} outcome=ok");
            }
            else
            {
                Logger.Debug($"[Settings] 设置页签切换被忽略: tab_index={index} tab_count={NavTabs.Items.Count} reason=out_of_range outcome=noop");
            }
        }

    }
}
