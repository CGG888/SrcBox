using System;
using System.Windows;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowSettingsManager
    {
        private readonly MainWindow _window;
        private readonly MainShellViewModel _shell;
        private readonly MainWindowOverlayManager _overlayManager;

        public MainWindowSettingsManager(MainWindow window, MainShellViewModel shell, MainWindowOverlayManager overlayManager)
        {
            _window = window;
            _shell = shell;
            _overlayManager = overlayManager;
        }

        public void OpenSettings(int tabIndex = 0)
        {
            Logger.Info($"[Settings] 请求打开设置窗口: tab_index={tabIndex}");
            // Fullscreen is applied to the main window itself, so the settings window is always owned by it.
            var owner = (Window)_window;
            try
            {
                foreach (Window w in System.Windows.Application.Current.Windows)
                {
                    if (w is SettingsWindow existing)
                    {
                        // The window snapshots the settings when it is constructed but stays open after
                        // saving, so without reloading it would write stale control values back over
                        // anything changed in the meantime (e.g. the decoder picked from the menu).
                        try { existing.ReloadFromSettings(AppSettings.Current); } catch (Exception ex) { Logger.Warn($"[Settings] 复用窗口时重新加载设置失败: reason={ex.Message} outcome=failed"); }
                        try { existing.SetUpdateCoordinator(_window.UpdateCoordinator); } catch (Exception ex) { Logger.Warn($"[Settings] 复用窗口时更新协调器注入失败: reason={ex.Message} outcome=failed"); }
                        try { existing.Owner = owner; } catch (Exception ex) { Logger.Warn($"[Settings] 复用窗口时设置 Owner 失败: reason={ex.Message} outcome=failed"); }
                        try { existing.SelectTab(tabIndex); } catch (Exception ex) { Logger.Warn($"[Settings] 复用窗口时切换页签失败: reason={ex.Message} outcome=failed"); }
                        try { existing.Activate(); existing.Topmost = existing.Topmost; } catch (Exception ex) { Logger.Warn($"[Settings] 复用窗口时激活失败: reason={ex.Message} outcome=failed"); }
                        Logger.Info($"[Settings] 已复用现有设置窗口: tab_index={tabIndex} outcome=ok");
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 查找/复用设置窗口失败: reason={ex.Message} outcome=failed");
            }
            var browseGroups = _shell.ChannelGroups.Select(g => g.Name).ToList();
            var dlg = new SettingsWindow(AppSettings.Current, browseGroups) { Owner = owner };
            try { dlg.SetUpdateCoordinator(_window.UpdateCoordinator); } catch { }
            dlg.DebugRequested += () => _window.OpenDebugWindowFromManager();
            try { dlg.Topmost = _shell.WindowStateActions.IsFullscreen; } catch { }

            // 注入播放器引擎引用，用于反交错"预览即生效"
            try { dlg.SetPreviewPlayerEngine(_shell.PlayerEngine); } catch { }

            dlg.ApplySettingsRequested += ApplySettings;
            try { dlg.SelectTab(tabIndex); } catch { }
            dlg.Show();
            Logger.Info($"[Settings] 设置窗口已显示: tab_index={tabIndex} outcome=ok");
        }

        /// <summary>
        /// Copies the three "remember / resume" switches that the playback form owns onto the live settings.
        /// They used to be missing from the copy list, so unchecking one looked saved (the form was rebuilt
        /// from the untouched value next time the window opened) while the behaviour never changed.
        /// </summary>
        internal static void ApplyMemorySwitches(PlaybackSettings target, PlaybackSettings source)
        {
            if (target == null || source == null) return;
            target.AutoLoadLastSource = source.AutoLoadLastSource;
            target.RememberChannelPerPlaylist = source.RememberChannelPerPlaylist;
            target.RememberChannelSource = source.RememberChannelSource;
        }

        private void ApplySettings(PlaybackSettings settings)
        {
            double? resumePos = null;
            string? resumeUrl = null;
            bool wasTimeshift = _shell.IsTimeshiftActive;
            bool wasReplay = _shell.CurrentPlayingProgram != null;
            var old = AppSettings.Current;
            var oldLanguage = old.Language;
            var oldTheme = old.ThemeMode;
            bool mpvWillChange =
                !string.Equals(old.Decoder, settings.Decoder, StringComparison.OrdinalIgnoreCase)
                || old.CacheSecs != settings.CacheSecs
                || old.DemuxerMaxBytesMiB != settings.DemuxerMaxBytesMiB
                || old.DemuxerMaxBackBytesMiB != settings.DemuxerMaxBackBytesMiB
                || old.EnableProtocolAdaptive != settings.EnableProtocolAdaptive
                || old.HlsStartAtLiveEdge != settings.HlsStartAtLiveEdge
                || old.HlsReadaheadSecs != settings.HlsReadaheadSecs
                || (old.Alang ?? "") != (settings.Alang ?? "")
                || (old.Slang ?? "") != (settings.Slang ?? "")
                || old.MpvNetworkTimeoutSec != settings.MpvNetworkTimeoutSec
                || !string.Equals(old.Deinterlace, settings.Deinterlace, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(old.DeinterlaceFieldParity, settings.DeinterlaceFieldParity, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(old.DeinterlaceAlgorithm, settings.DeinterlaceAlgorithm, StringComparison.OrdinalIgnoreCase);
            Logger.Info($"[Settings] 主窗口开始应用设置: language={oldLanguage} theme={oldTheme} update_channel={UpdateChannelOptions.Normalize(old.UpdateChannel)} new_language={settings.Language} new_theme={settings.ThemeMode} new_update_channel={UpdateChannelOptions.Normalize(settings.UpdateChannel)} decoder={settings.Decoder} mpv_reinit={mpvWillChange} outcome=start");
            try
            {
                if (_window.PlayerInterop != null)
                {
                    resumePos = _window.PlayerInterop.GetTimePos();
                    resumeUrl = _shell.CurrentUrl;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 读取当前播放进度失败: reason={ex.Message} outcome=ignored");
            }
            AppSettings.Current.Decoder = settings.Decoder;
            AppSettings.Current.CacheSecs = settings.CacheSecs;
            AppSettings.Current.SeekBar = settings.SeekBar;
            AppSettings.Current.ChannelSwitchClick = settings.ChannelSwitchClick;
            AppSettings.Current.OverlayDisplay = settings.OverlayDisplay;
            AppSettings.Current.OverlayHideSeconds = Math.Clamp(settings.OverlayHideSeconds, 1, 60);
            AppSettings.Current.BrowseRotationAudio = settings.BrowseRotationAudio;
            AppSettings.Current.BrowseRotationVolume = Math.Clamp(settings.BrowseRotationVolume, 0, 100);
            AppSettings.Current.BrowseLiveWallHoverAudio = settings.BrowseLiveWallHoverAudio;
            AppSettings.Current.BrowseLiveWallHoverVolume = Math.Clamp(settings.BrowseLiveWallHoverVolume, 0, 100);
            AppSettings.Current.BrowsePlayback = settings.BrowsePlayback;
            AppSettings.Current.BrowseDwellSeconds = Math.Clamp(settings.BrowseDwellSeconds, 1, 30);
            AppSettings.Current.BrowseScopeGroup = (settings.BrowseScopeGroup ?? "").Trim();
            AppSettings.Current.Optimizations ??= new PlaybackOptimizationSettings();
            AppSettings.Current.Optimizations.CopyFrom(settings.Optimizations);
            ApplyMemorySwitches(AppSettings.Current, settings);
            AppSettings.Current.DemuxerMaxBytesMiB = settings.DemuxerMaxBytesMiB;
            AppSettings.Current.DemuxerMaxBackBytesMiB = settings.DemuxerMaxBackBytesMiB;
            AppSettings.Current.FccPrefetchCount = settings.FccPrefetchCount;
            AppSettings.Current.SourceTimeoutSec = settings.SourceTimeoutSec;
            AppSettings.Current.LiveReconnectWaitSec = LiveReconnectController.ClampWaitSeconds(settings.LiveReconnectWaitSec);
            AppSettings.Current.CustomEpgUrl = settings.CustomEpgUrl;
            AppSettings.Current.CustomLogoUrl = settings.CustomLogoUrl;
            AppSettings.Current.TimeshiftHours = settings.TimeshiftHours;
            AppSettings.Current.UpdateCdnMirrors = settings.UpdateCdnMirrors;
            var oldUpdateChannel = UpdateChannelOptions.Normalize(old.UpdateChannel);
            var newUpdateChannel = UpdateChannelOptions.Normalize(settings.UpdateChannel);
            AppSettings.Current.UpdateChannel = newUpdateChannel;
            AppSettings.Current.EnableProtocolAdaptive = settings.EnableProtocolAdaptive;
            AppSettings.Current.HlsStartAtLiveEdge = settings.HlsStartAtLiveEdge;
            AppSettings.Current.HlsReadaheadSecs = settings.HlsReadaheadSecs;
            AppSettings.Current.Alang = settings.Alang ?? "";
            AppSettings.Current.Slang = settings.Slang ?? "";
            AppSettings.Current.MpvNetworkTimeoutSec = settings.MpvNetworkTimeoutSec;
            AppSettings.Current.VolumeGain = settings.VolumeGain;
            AppSettings.Current.VolumeMax = settings.VolumeMax;
            AppSettings.Current.Volume = settings.Volume;
            AppSettings.Current.IsMuted = settings.IsMuted;
            AppSettings.Current.AudioDelay = settings.AudioDelay;
            AppSettings.Current.EnableChannelPreview = settings.EnableChannelPreview;
            AppSettings.Current.ChannelPreviewWidth = settings.ChannelPreviewWidth;
            AppSettings.Current.ChannelPreviewHeight = settings.ChannelPreviewHeight;
            AppSettings.Current.ChannelPreviewMaxConcurrent = settings.ChannelPreviewMaxConcurrent;
            AppSettings.Current.EnableSourceHealthScan = settings.EnableSourceHealthScan;
            AppSettings.Current.SourceHealthMaxConcurrent = settings.SourceHealthMaxConcurrent;
            try
            {
                // Disabling the scan takes effect immediately; manual per-channel re-checks stay available.
                if (!settings.EnableSourceHealthScan)
                    LibmpvIptvClient.Services.SourceHealthService.Instance.Stop();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 停止源健康扫描失败: reason={ex.Message} outcome=failed");
            }
            AppSettings.Current.Deinterlace = settings.Deinterlace;
            AppSettings.Current.DeinterlaceFieldParity = settings.DeinterlaceFieldParity;
            AppSettings.Current.DeinterlaceAlgorithm = settings.DeinterlaceAlgorithm;
            try
            {
                if (settings.Replay != null)
                {
                    AppSettings.Current.Replay.Enabled = settings.Replay.Enabled;
                    AppSettings.Current.Replay.UrlFormat = settings.Replay.UrlFormat ?? "";
                    AppSettings.Current.Replay.DurationHours = settings.Replay.DurationHours;
                    AppSettings.Current.Replay.AppendEpgTime = settings.Replay.AppendEpgTime;
                }
                if (settings.Timeshift != null)
                {
                    AppSettings.Current.Timeshift.Enabled = settings.Timeshift.Enabled;
                    AppSettings.Current.Timeshift.UrlFormat = settings.Timeshift.UrlFormat ?? "";
                    AppSettings.Current.Timeshift.DurationHours = settings.Timeshift.DurationHours;
                    AppSettings.Current.Timeshift.AppendEpgTime = settings.Timeshift.AppendEpgTime;
                }
                if (settings.Logo != null)
                {
                    AppSettings.Current.Logo.Enabled = settings.Logo.Enabled;
                    AppSettings.Current.Logo.Url = settings.Logo.Url ?? "";
                    AppSettings.Current.Logo.EnableCache = settings.Logo.EnableCache;
                    AppSettings.Current.Logo.CacheDir = settings.Logo.CacheDir ?? "";
                    AppSettings.Current.Logo.CacheTtlHours = settings.Logo.CacheTtlHours;
                    AppSettings.Current.Logo.CacheMaxMiB = settings.Logo.CacheMaxMiB;
                }
                if (settings.Epg != null)
                {
                    // CopyFrom also writes the additional sources list, which used to be dropped here
                    // (issue #38: extra EPG urls disappeared after saving the settings page).
                    AppSettings.Current.Epg.CopyFrom(settings.Epg);
                }
                if (settings.Vod != null)
                {
                    // Detached copy: the window keeps editing its own snapshot after the save.
            AppSettings.Current.Vod = settings.Vod.Clone();
            try { LibmpvIptvClient.Services.Vod.VodPosterLoader.Clear(); } catch { }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 应用回看/时移/EPG/台标/点播设置失败: reason={ex.Message} outcome=failed");
            }
            AppSettings.Current.Language = settings.Language;
            AppSettings.Current.ThemeMode = settings.ThemeMode;
            try
            {
                if (settings.WebDav != null)
                {
                    AppSettings.Current.WebDav.Enabled = settings.WebDav.Enabled;
                    AppSettings.Current.WebDav.BaseUrl = settings.WebDav.BaseUrl ?? "";
                    AppSettings.Current.WebDav.Username = settings.WebDav.Username ?? "";
                    AppSettings.Current.WebDav.TokenOrPassword = settings.WebDav.TokenOrPassword ?? "";
                    AppSettings.Current.WebDav.EncryptedToken = settings.WebDav.EncryptedToken ?? "";
                    AppSettings.Current.WebDav.AllowSelfSignedCert = settings.WebDav.AllowSelfSignedCert;
                    AppSettings.Current.WebDav.RootPath = settings.WebDav.RootPath ?? "/srcbox/";
                    AppSettings.Current.WebDav.RecordingsPath = settings.WebDav.RecordingsPath ?? "/srcbox/recordings/";
                    AppSettings.Current.WebDav.UserDataPath = settings.WebDav.UserDataPath ?? "/srcbox/user-data/";
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 应用 WebDAV 设置失败: reason={ex.Message} outcome=failed");
            }
            // Web Remote settings
            try
            {
                if (settings.WebRemote != null)
                {
                    AppSettings.Current.WebRemote.Enabled = settings.WebRemote.Enabled;
                    AppSettings.Current.WebRemote.HttpPort = settings.WebRemote.HttpPort;
                    AppSettings.Current.WebRemote.RequirePassword = settings.WebRemote.RequirePassword;
                    AppSettings.Current.WebRemote.Password = settings.WebRemote.Password ?? "";
                    AppSettings.Current.WebRemote.ShowChannelList = settings.WebRemote.ShowChannelList;
                    AppSettings.Current.WebRemote.ShowEpgList = settings.WebRemote.ShowEpgList;
                    AppSettings.Current.WebRemote.MaxEpgItems = settings.WebRemote.MaxEpgItems;
                }
                // Restart Web Remote server if settings changed
                LibmpvIptvClient.Services.WebRemote.WebRemoteManager.RestartIfNeeded();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 应用 Web Remote 设置失败: reason={ex.Message} outcome=failed");
            }
            // Real-time translation subtitles: keep a detached copy and let the window apply the
            // new style/provider list live (start/stop follows the Enabled switch).
            try
            {
                if (settings.RealtimeTranslation != null)
                {
                    AppSettings.Current.RealtimeTranslation = settings.RealtimeTranslation.Clone();
                    AppSettings.Current.RealtimeTranslation.Normalize();
                    try { _window.ApplyRealtimeTranslationSettings(); } catch (Exception ex) { Logger.Warn($"[Settings] 立即应用实时翻译字幕设置失败: section=realtime_translation reason={ex.Message} outcome=failed"); }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 应用实时翻译字幕设置失败: reason={ex.Message} outcome=failed");
            }
            // HTTP/RTSP Header settings
            try
            {
                if (settings.HttpHeaders != null)
                {
                    AppSettings.Current.HttpHeaders.Headers = settings.HttpHeaders.Headers ?? "";
                    AppSettings.Current.HttpHeaders.RtspUserAgent = settings.HttpHeaders.RtspUserAgent ?? "";
                    AppSettings.Current.HttpHeaders.RtspUser = settings.HttpHeaders.RtspUser ?? "";
                    AppSettings.Current.HttpHeaders.EncryptedRtspPassword = settings.HttpHeaders.EncryptedRtspPassword ?? "";
                    AppSettings.Current.HttpHeaders.RtspTransport = settings.HttpHeaders.RtspTransport ?? "tcp";
                    AppSettings.Current.HttpHeaders.Rtp2httpdTimezoneEnabled = settings.HttpHeaders.Rtp2httpdTimezoneEnabled;
                    AppSettings.Current.HttpHeaders.Rtp2httpdTimezoneOffsetHours = settings.HttpHeaders.Rtp2httpdTimezoneOffsetHours;
                    AppSettings.Current.HttpHeaders.Rtp2httpdUserAgent = settings.HttpHeaders.Rtp2httpdUserAgent ?? "";
                    AppSettings.Current.HttpHeaders.ExtraPlaybackQuery = settings.HttpHeaders.ExtraPlaybackQuery ?? "";
                    var allowInvalidBefore = AppSettings.Current.HttpHeaders.AllowInvalidCertificates;
                    AppSettings.Current.HttpHeaders.AllowInvalidCertificates = settings.HttpHeaders.AllowInvalidCertificates;
                    if (allowInvalidBefore != AppSettings.Current.HttpHeaders.AllowInvalidCertificates)
                    {
                        // The shared http client is built once; rebuild it so the new policy applies.
                        try { LibmpvIptvClient.Services.HttpClientService.Instance.InvalidateClient(); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 应用 HTTP/RTSP 头设置失败: reason={ex.Message} outcome=failed");
            }
            // Recording settings
            try
            {
                if (settings.Recording != null)
                {
                    AppSettings.Current.Recording.Enabled = settings.Recording.Enabled;
                    AppSettings.Current.Recording.DefaultPlayChoice = settings.Recording.DefaultPlayChoice ?? "prompt";
                    AppSettings.Current.Recording.LastPlayChoice = settings.Recording.LastPlayChoice ?? "";
                    AppSettings.Current.Recording.SaveMode = settings.Recording.SaveMode ?? "local_then_upload";
                    AppSettings.Current.Recording.DirTemplate = settings.Recording.DirTemplate ?? "recordings/{channel}";
                    AppSettings.Current.Recording.FileTemplate = settings.Recording.FileTemplate ?? "{yyyyMMdd_HHmmss}.ts";
                    AppSettings.Current.Recording.VerifyDirReady = settings.Recording.VerifyDirReady;
                    AppSettings.Current.Recording.GrowthTimeoutSec = settings.Recording.GrowthTimeoutSec;
                    AppSettings.Current.Recording.RetryCount = settings.Recording.RetryCount;
                    AppSettings.Current.Recording.UploadMaxConcurrency = settings.Recording.UploadMaxConcurrency;
                    AppSettings.Current.Recording.UploadRetry = settings.Recording.UploadRetry;
                    AppSettings.Current.Recording.UploadRetryBackoffMs = settings.Recording.UploadRetryBackoffMs;
                    AppSettings.Current.Recording.UploadMaxKBps = settings.Recording.UploadMaxKBps;
                    AppSettings.Current.Recording.ResumeUpload = settings.Recording.ResumeUpload;
                    AppSettings.Current.Recording.RealtimeUploadIntervalSec = settings.Recording.RealtimeUploadIntervalSec;
                    AppSettings.Current.Recording.RemoteTempSuffix = settings.Recording.RemoteTempSuffix ?? ".part";
                    AppSettings.Current.Recording.RealtimeFinalizeEnabled = settings.Recording.RealtimeFinalizeEnabled;
                    AppSettings.Current.Recording.RealtimeFinalizeDelaySec = settings.Recording.RealtimeFinalizeDelaySec;
                    AppSettings.Current.Recording.RealtimeFinalizeMaxKBps = settings.Recording.RealtimeFinalizeMaxKBps;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 应用录制设置失败: reason={ex.Message} outcome=failed");
            }
            try
            {
                if (settings.TimeOverride != null)
                {
                    if (AppSettings.Current.TimeOverride == null)
                        AppSettings.Current.TimeOverride = new TimeOverrideConfig();
                    AppSettings.Current.TimeOverride.Enabled = settings.TimeOverride.Enabled;
                    AppSettings.Current.TimeOverride.Mode = settings.TimeOverride.Mode ?? "time_only";
                    AppSettings.Current.TimeOverride.Layout = settings.TimeOverride.Layout ?? "start_end";
                    AppSettings.Current.TimeOverride.Encoding = settings.TimeOverride.Encoding ?? "local";
                    AppSettings.Current.TimeOverride.StartKey = settings.TimeOverride.StartKey ?? "start";
                    AppSettings.Current.TimeOverride.EndKey = settings.TimeOverride.EndKey ?? "end";
                    AppSettings.Current.TimeOverride.DurationKey = settings.TimeOverride.DurationKey ?? "duration";
                    AppSettings.Current.TimeOverride.PlayseekKey = settings.TimeOverride.PlayseekKey ?? "playseek";
                    AppSettings.Current.TimeOverride.UrlEncode = settings.TimeOverride.UrlEncode;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 应用时间覆盖设置失败: reason={ex.Message} outcome=failed");
            }
            try
            {
                Logger.Debug($"[Settings] apply decoder={settings.Decoder} cache={settings.CacheSecs} max={settings.DemuxerMaxBytesMiB} back={settings.DemuxerMaxBackBytesMiB} fcc={settings.FccPrefetchCount} src_to={settings.SourceTimeoutSec} adaptive={settings.EnableProtocolAdaptive} hls_live={settings.HlsStartAtLiveEdge} hls_ra={settings.HlsReadaheadSecs} alang={settings.Alang} slang={settings.Slang} mpv_to={settings.MpvNetworkTimeoutSec}");
            }
            catch { }
            AppSettings.Current.Save();
            Logger.Debug($"[Settings] 主窗口设置已写入磁盘: language={AppSettings.Current.Language} theme={AppSettings.Current.ThemeMode} update_channel={AppSettings.Current.UpdateChannel} outcome=ok");
            if (!string.Equals(oldUpdateChannel, newUpdateChannel, StringComparison.Ordinal))
            {
                // Channel changed: drop the cached release/dot of the old track and check the new one.
                Logger.Info($"[Settings] 更新通道变更已应用: old={oldUpdateChannel} new={newUpdateChannel} outcome=ok");
                try { _window.HandleUpdateChannelChanged(); } catch (Exception ex) { Logger.Warn($"[Settings] 更新通道变更后重新检查失败: old={oldUpdateChannel} new={newUpdateChannel} reason={ex.Message} outcome=failed"); }
            }
            // Seek bar style takes effect at once: both bars read the same setting and repaint.
            try { _window.ApplySeekBarStyle(); } catch (Exception ex) { Logger.Warn($"[Settings] 立即应用进度条样式失败: reason={ex.Message} outcome=failed"); }
            // Video-top overlay visibility/delay takes effect immediately as well.
            try { _window.ApplyVideoOverlaySettings(); } catch (Exception ex) { Logger.Warn($"[Settings] 立即应用视频顶部浮层设置失败: reason={ex.Message} outcome=failed"); }
            if (_window.PlayerInterop != null && mpvWillChange)
            {
                Logger.Info($"[Settings] 应用播放参数并重新初始化播放器: decoder={AppSettings.Current.Decoder} cache_secs={AppSettings.Current.CacheSecs} max_mib={AppSettings.Current.DemuxerMaxBytesMiB} back_mib={AppSettings.Current.DemuxerMaxBackBytesMiB} adaptive={AppSettings.Current.EnableProtocolAdaptive} outcome=reinit");
                _window.PlayerInterop.SetSettings(AppSettings.Current);
                _window.PlayerInterop.Initialize();
            }
            else if (_window.PlayerInterop != null)
            {
                Logger.Debug($"[Settings] 播放参数无变化，无需重新初始化播放器: decoder={AppSettings.Current.Decoder} outcome=noop");
            }

            // 反交错 (Deinterlace) 立即应用：即使 mpv 不重 init，也需更新 deinterlace/vf
            try
            {
                _shell.PlayerEngine?.SetDeinterlace(
                    AppSettings.Current.Deinterlace,
                    AppSettings.Current.DeinterlaceFieldParity,
                    AppSettings.Current.DeinterlaceAlgorithm);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 立即应用反交错设置失败: mode={AppSettings.Current.Deinterlace} algo={AppSettings.Current.DeinterlaceAlgorithm} reason={ex.Message} outcome=failed");
            }
            // 音频设置立即应用（volume-gain / volume-max / audio-delay）
            try
            {
                _window.PlayerInterop?.ApplyAudioSettings();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 立即应用音频设置失败: reason={ex.Message} outcome=failed");
            }
            try
            {
                App.ApplyLanguage(AppSettings.Current.Language);
                App.ApplyTheme(AppSettings.Current.ThemeMode);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 立即应用界面语言/主题失败: language={AppSettings.Current.Language} theme={AppSettings.Current.ThemeMode} reason={ex.Message} outcome=failed");
            }
            if (!string.Equals(oldLanguage ?? "", AppSettings.Current.Language ?? "", StringComparison.OrdinalIgnoreCase))
                Logger.Info($"[Settings] 界面语言已应用: section=appearance old={oldLanguage} new={AppSettings.Current.Language} outcome=ok");
            if (!string.Equals(oldTheme ?? "System", AppSettings.Current.ThemeMode ?? "System", StringComparison.OrdinalIgnoreCase))
                Logger.Info($"[Settings] 主题模式已应用: section=appearance old={oldTheme} new={AppSettings.Current.ThemeMode} outcome=ok");
            try
            {
                if (_window.PlayerInterop != null && mpvWillChange && !string.IsNullOrWhiteSpace(resumeUrl) && (wasTimeshift || wasReplay)
                    && _shell.ChannelPlaybackActions.TryResolveArchiveResumeUrl(resumeUrl!, out var signedResumeUrl))
                {
                    _window.PlayerInterop.SetPlaybackBufferMode(wasTimeshift ? PlaybackBufferMode.Timeshift : PlaybackBufferMode.Replay);
                    _window.PlayerInterop.LoadFile(signedResumeUrl);
                    var dt = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                    dt.Tick += (s2, e2) =>
                    {
                        dt.Stop();
                        try
                        {
                            if (resumePos.HasValue) _window.PlayerInterop.SeekAbsolute(Math.Max(0, resumePos.Value));
                        }
                        catch { }
                    };
                    dt.Start();
                    try
                    {
                        if (wasTimeshift)
                        {
                            _shell.DispatchPlaybackEvent(new StartTimeshiftPlayback("", DateTime.Now, null, resumeUrl));
                        }
                        else if (wasReplay)
                        {
                            _shell.DispatchPlaybackEvent(new StartReplayPlayback("", null, resumeUrl));
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Settings] 播放器重初始化后恢复回看/时移播放失败: reason={ex.Message} outcome=failed");
            }

            // VOD dock reads its settings lazily; refresh its chips/visibility and re-run the current
            // keyword so enabling a site takes effect without restarting the app.
            try { _shell.VodDock.OnSettingsChanged(); } catch (Exception ex) { Logger.Warn($"[Settings] 刷新点播停靠面板失败: reason={ex.Message} outcome=failed"); }
            try { _window.ApplyVodAdultProtectionChange(); } catch (Exception ex) { Diagnostics.Logger.Warn("[Vod] applying adult protection failed: " + ex.Message); }
            Logger.Info($"[Settings] 主窗口设置应用完成: language={AppSettings.Current.Language} theme={AppSettings.Current.ThemeMode} update_channel={UpdateChannelOptions.Normalize(AppSettings.Current.UpdateChannel)} decoder={AppSettings.Current.Decoder} cache_secs={AppSettings.Current.CacheSecs} seekbar={AppSettings.Current.SeekBar} overlay={AppSettings.Current.OverlayDisplay} mpv_reinit={mpvWillChange} outcome=ok");
        }
    }
}
