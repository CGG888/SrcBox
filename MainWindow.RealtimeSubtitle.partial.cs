using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using LibmpvIptvClient.Services.RealtimeSubtitle;
using LibmpvIptvClient.Services.Translation;
using LibmpvIptvClient.Services.WebRemote.Voice;
using Color = System.Windows.Media.Color;

namespace LibmpvIptvClient
{
    /// <summary>
    /// Real-time speech translation subtitles: owns the capture/ASR pipeline, the translation
    /// coordinator and the top-most Popup that renders the subtitle card above the WinForms video
    /// surface. Public state is <see cref="IsRealtimeSubtitleRunning"/>; the settings config remains
    /// the single persisted source (<see cref="RealtimeTranslationConfig.Enabled"/>).
    /// </summary>
    public partial class MainWindow
    {
        private RealtimeSubtitleCoordinator? _realtimeSubtitleCoordinator;
        private RealtimeSpeechService? _realtimeSpeechService;
        private RealtimeTranslationConfig _realtimeTranslationConfig = new();
        private bool _realtimeSubtitleHooked;
        private bool _realtimeSubtitleRunning;
        private bool _realtimeSubtitleMoveScheduled;
        private SubtitleDisplay? _lastRealtimeSubtitleDisplay;
        private long _realtimeSubtitleRenderVersion;
        private DispatcherTimer? _realtimeSubtitleHideTimer;
        private DispatcherTimer? _realtimeSubtitlePaceTimer;
        private DispatcherTimer? _realtimeSubtitleVisibilityTimer;
        private readonly System.Collections.Generic.List<SubtitleDisplay> _realtimeSubtitlePending = new();
        private DateTime _realtimeSubtitleShownUtc = DateTime.MinValue;
        private int _realtimeSubtitlePageIndex;
        private double _realtimeSubtitleCurrentHoldMs;
        private HwndSource? _realtimeSubtitlePopupSource;
        private static readonly IntPtr RealtimeSubtitleHwndTopmost = new IntPtr(-1);

        internal bool IsRealtimeSubtitleRunning => _realtimeSubtitleRunning;

        void InitRealtimeSubtitle()
        {
            if (_realtimeSubtitleHooked) return;
            _realtimeSubtitleHooked = true;

            _realtimeTranslationConfig = (AppSettings.Current.RealtimeTranslation ?? new RealtimeTranslationConfig()).Clone();
            _realtimeTranslationConfig.Normalize();
            // Runtime is always off until the progress-bar subtitle button (or the explicit
            // auto-start-on-play option) starts the pipeline. Never resume a stale Enabled flag
            // from the previous session, otherwise local ASR / translation APIs would run with
            // the button shown as off.
            _realtimeTranslationConfig.Enabled = false;
            try
            {
                if (AppSettings.Current.RealtimeTranslation != null)
                    AppSettings.Current.RealtimeTranslation.Enabled = false;
            }
            catch { }

            _realtimeSubtitleCoordinator = new RealtimeSubtitleCoordinator(TranslationRouter.Shared);
            _realtimeSubtitleCoordinator.UpdateConfig(_realtimeTranslationConfig);
            _realtimeSubtitleCoordinator.SubtitleReady += OnRealtimeSubtitleReady;
            _realtimeSubtitleCoordinator.SubtitlePreviewReady += OnRealtimeSubtitlePreviewReady;
            _realtimeSubtitleCoordinator.SubtitlePartialReady += OnRealtimeSubtitlePartialReady;

            _realtimeSubtitleHideTimer = new DispatcherTimer();
            _realtimeSubtitleHideTimer.Tick += (_, _) =>
            {
                _realtimeSubtitleHideTimer?.Stop();
                AdvanceRealtimeSubtitle();
            };
            _realtimeSubtitlePaceTimer = new DispatcherTimer();
            _realtimeSubtitlePaceTimer.Tick += (_, _) =>
            {
                _realtimeSubtitlePaceTimer?.Stop();
                AdvanceRealtimeSubtitle();
            };
            // Re-checks whether queued captions can be shown again: the coverage guard has no
            // window event when another app stops overlapping the subtitle strip.
            _realtimeSubtitleVisibilityTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _realtimeSubtitleVisibilityTimer.Tick += (_, _) => RefreshRealtimeSubtitleVisibility();

            _shell.PropertyChanged += OnRealtimeSubtitleShellPropertyChanged;
            _shell.ChannelPlaybackActions.PlaybackStarting += OnRealtimeSubtitlePlaybackStarting;
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] 实时字幕模块已初始化 providers={_realtimeTranslationConfig.Providers.Count} target={_realtimeTranslationConfig.TargetLanguage}");

            try { RealtimeSubtitlePopup.PlacementTarget = VideoArea; } catch { }
            VideoArea.SizeChanged += (_, _) => ScheduleRealtimeSubtitleMove();
            LocationChanged += (_, _) => ScheduleRealtimeSubtitleMove();
            SizeChanged += (_, _) => ScheduleRealtimeSubtitleMove();
            StateChanged += (_, _) =>
            {
                if (WindowState == WindowState.Minimized) HideRealtimeSubtitlePopup(clearPending: false);
                else
                {
                    ScheduleRealtimeSubtitleMove();
                    RefreshRealtimeSubtitleVisibility();
                }
            };
            IsVisibleChanged += (_, _) =>
            {
                ScheduleRealtimeSubtitleMove();
                RefreshRealtimeSubtitleVisibility();
            };
            // Keep captions over the player even when the player is not the active window, but
            // still hide them when another application actually covers the video area.
            Deactivated += (_, _) => Dispatcher.BeginInvoke(
                new Action(RefreshRealtimeSubtitleVisibility),
                DispatcherPriority.Background);
            Activated += (_, _) => RefreshRealtimeSubtitleVisibility();

            SyncRealtimeSubtitleToggles();
        }

        void CloseRealtimeSubtitle()
        {
            if (!_realtimeSubtitleHooked) return;
            _realtimeSubtitleHooked = false;
            Diagnostics.Logger.Info("[RealtimeSubtitle] 实时字幕模块已关闭");
            try { _shell.PropertyChanged -= OnRealtimeSubtitleShellPropertyChanged; } catch { }
            try { _shell.ChannelPlaybackActions.PlaybackStarting -= OnRealtimeSubtitlePlaybackStarting; } catch { }
            try { if (_realtimeSubtitleCoordinator != null) _realtimeSubtitleCoordinator.SubtitleReady -= OnRealtimeSubtitleReady; } catch { }
            try { if (_realtimeSubtitleCoordinator != null) _realtimeSubtitleCoordinator.SubtitlePreviewReady -= OnRealtimeSubtitlePreviewReady; } catch { }
            try { if (_realtimeSubtitleCoordinator != null) _realtimeSubtitleCoordinator.SubtitlePartialReady -= OnRealtimeSubtitlePartialReady; } catch { }
            StopRealtimeSpeechPipeline(updateRunning: false);
            try { _realtimeSubtitleCoordinator?.Dispose(); } catch { }
            _realtimeSubtitleCoordinator = null;
            try { _realtimeSubtitleHideTimer?.Stop(); } catch { }
            _realtimeSubtitleHideTimer = null;
            try { _realtimeSubtitlePaceTimer?.Stop(); } catch { }
            _realtimeSubtitlePaceTimer = null;
            try { _realtimeSubtitleVisibilityTimer?.Stop(); } catch { }
            _realtimeSubtitleVisibilityTimer = null;
            _realtimeSubtitlePending.Clear();
            HideRealtimeSubtitlePopup();
            try
            {
                if (_realtimeSubtitlePopupSource != null)
                    _realtimeSubtitlePopupSource.RemoveHook(RealtimeSubtitlePopupWindowProc);
            }
            catch { }
            _realtimeSubtitlePopupSource = null;
        }

        /// <summary>Called after the settings dialog saves so style, provider and toggles update live.</summary>
        internal void ApplyRealtimeTranslationSettings()
        {
            if (!_realtimeSubtitleHooked) return;
            var incoming = (AppSettings.Current.RealtimeTranslation ?? new RealtimeTranslationConfig()).Clone();
            incoming.Normalize();

            var wasRunning = _realtimeSubtitleRunning;
            // The progress-bar subtitle button is the single runtime switch. Settings only
            // change parameters; saving them must never start the backend while the button is off.
            incoming.Enabled = wasRunning;

            _realtimeTranslationConfig = incoming;
            Diagnostics.Logger.Info($"[RealtimeSubtitle] 实时字幕设置已应用 providers={incoming.Providers.Count} enabledProviders={incoming.Providers.Count(p => p != null && p.Enabled)} source={incoming.SourceLanguage} target={incoming.TargetLanguage} batchWindow={incoming.BatchWindowMs}ms restart={wasRunning}");
            _realtimeSubtitleCoordinator?.UpdateConfig(_realtimeTranslationConfig);

            if (wasRunning)
            {
                // Segmentation/timeout/provider changes need a fresh service; keep captions alive.
                RestartRealtimeSpeechPipeline();
            }

            _realtimeTranslationConfig.Enabled = _realtimeSubtitleRunning;
            try
            {
                if (AppSettings.Current.RealtimeTranslation != null)
                    AppSettings.Current.RealtimeTranslation.Enabled = _realtimeSubtitleRunning;
            }
            catch { }

            if (_lastRealtimeSubtitleDisplay != null && RealtimeSubtitlePopup.IsOpen
                && CanShowRealtimeSubtitlePopup())
            {
                RenderRealtimeSubtitle(_lastRealtimeSubtitleDisplay, animate: false);
                ScheduleRealtimeSubtitleHold();
            }
            SyncRealtimeSubtitleToggles();
        }

        internal void SetRealtimeSubtitleEnabled(bool on)
        {
            if (!_realtimeSubtitleHooked) InitRealtimeSubtitle();
            if (on == _realtimeSubtitleRunning)
            {
                Diagnostics.Logger.Debug($"[RealtimeSubtitle] 实时字幕开关无变化 on={on}");
                SyncRealtimeSubtitleToggles();
                return;
            }
            Diagnostics.Logger.Info($"[RealtimeSubtitle] 用户切换实时字幕 on={on}");

            if (on)
            {
                if (!TryStartRealtimeSpeechPipeline())
                {
                    Diagnostics.Logger.Warn("[RealtimeSubtitle] 实时字幕开启失败 reason=pipeline_start_failed");
                    _realtimeTranslationConfig.Enabled = false;
                    SyncRealtimeSubtitleToggles();
                    return;
                }
                _realtimeTranslationConfig.Enabled = true;
            }
            else
            {
                StopRealtimeSpeechPipeline(updateRunning: true);
                _realtimeTranslationConfig.Enabled = false;
                HideRealtimeSubtitlePopup();
                Diagnostics.Logger.Info("[RealtimeSubtitle] 实时字幕已关闭");
            }

            PersistRealtimeConfig();
            SyncRealtimeSubtitleToggles();
        }

        bool TryStartRealtimeSpeechPipeline()
        {
            var cfg = _realtimeTranslationConfig;
            cfg.Normalize();

            if (!VoiceModelStore.IsInstalled(null))
            {
                Diagnostics.Logger.Warn($"[RealtimeSubtitle] 实时字幕启动被阻止 reason=model_missing directory={VoiceModelStore.Resolve(null)}");
                NotifyRealtimeBlocked(
                    Localizer.S("RealtimeTranslation_ToastModelMissingTitle", "实时字幕需要本地语音识别模型"),
                    Localizer.S("RealtimeTranslation_ToastModelMissingBody", "请先在 设置 > 字幕 下载语音识别模型。"));
                return false;
            }

            if (!HasUsableTranslationProvider(cfg))
            {
                Diagnostics.Logger.Warn($"[RealtimeSubtitle] 实时字幕启动被阻止 reason=no_usable_provider providers={cfg.Providers.Count} enabledProviders={cfg.Providers.Count(p => p != null && p.Enabled)}");
                NotifyRealtimeBlocked(
                    Localizer.S("RealtimeTranslation_ToastProviderMissingTitle", "没有可用的翻译接口"),
                    Localizer.S("RealtimeTranslation_ToastProviderMissingBody", "请先在 设置 > 字幕 配置并启用一个翻译 Provider（填写 API Key）。"));
                return false;
            }

            try
            {
                StartRealtimeSpeechPipelineInternal(cfg);
                return true;
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[RealtimeSubtitle] 实时字幕启动失败 error={ex.GetType().Name}: {ex.Message}");
                Services.ToastService.ShowSimple(Services.ToastKind.Error,
                    Localizer.S("RealtimeTranslation_ToastStartFailedTitle", "实时字幕启动失败"),
                    ex.Message, null, 4000);
                StopRealtimeSpeechPipeline(updateRunning: true);
                return false;
            }
        }

        void StartRealtimeSpeechPipelineInternal(RealtimeTranslationConfig cfg)
        {
            Diagnostics.Logger.Info($"[RealtimeSubtitle] 实时字幕管线启动中 source={cfg.SourceLanguage} target={cfg.TargetLanguage} silenceMs={cfg.SegmentSilenceMs} maxSeconds={cfg.SegmentMaxSeconds} batchWindow={cfg.BatchWindowMs}ms");
            StopRealtimeSpeechPipeline(updateRunning: false, releaseModel: false);

            _realtimeSubtitleCoordinator ??= new RealtimeSubtitleCoordinator(TranslationRouter.Shared);
            _realtimeSubtitleCoordinator.UpdateConfig(cfg);
            _realtimeSubtitleCoordinator.StartSession();

            var service = new RealtimeSpeechService();
            service.SegmentRecognized += OnRealtimeSegmentRecognized;
            service.PartialRecognized += OnRealtimeSegmentPartial;
            service.Error += OnRealtimeSpeechError;
            try
            {
                service.Start(cfg);
            }
            catch
            {
                try { service.Dispose(); } catch { }
                throw;
            }
            _realtimeSpeechService = service;
            _realtimeSubtitleRunning = true;
            UpdateRealtimePauseState();
        }

        void RestartRealtimeSpeechPipeline()
        {
            try
            {
                StartRealtimeSpeechPipelineInternal(_realtimeTranslationConfig);
                SyncRealtimeSubtitleToggles();
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[RealtimeSubtitle] 实时字幕重启失败 error={ex.GetType().Name}: {ex.Message}");
                StopRealtimeSpeechPipeline(updateRunning: true);
                SyncRealtimeSubtitleToggles();
            }
        }

        void StopRealtimeSpeechPipeline(bool updateRunning, bool releaseModel = true)
        {
            var service = _realtimeSpeechService;
            var wasRunning = _realtimeSubtitleRunning || service != null;
            _realtimeSpeechService = null;
            _realtimeSubtitleRunning = false;
            if (service != null)
            {
                service.SegmentRecognized -= OnRealtimeSegmentRecognized;
                service.PartialRecognized -= OnRealtimeSegmentPartial;
                service.Error -= OnRealtimeSpeechError;
                try { service.Dispose(); } catch { }
            }
            LogRealtimeSubtitleLatency();
            try { _realtimeSubtitleCoordinator?.StopSession(); } catch { }
            if (wasRunning)
                Diagnostics.Logger.Info($"[RealtimeSubtitle] 实时字幕管线已停止 updateRunning={updateRunning} releaseModel={releaseModel}");
            if (releaseModel)
            {
                // Release the warm ONNX session once the switch is off so local recognition really
                // stops consuming memory. Runs off the UI thread because an in-flight sentence may
                // hold the recognizer lock for a moment.
                try
                {
                    Task.Run(() =>
                    {
                        if (!_realtimeSubtitleRunning) OfflineSpeechRecognizer.Forget();
                    });
                }
                catch { }
            }
            if (updateRunning)
            {
                try { _realtimeSubtitleCoordinator?.ClearBatch(); } catch { }
                _realtimeSubtitlePending.Clear();
                HideRealtimeSubtitlePopup();
            }
            if (updateRunning) SyncRealtimeSubtitleToggles();
        }

        void LogRealtimeSubtitleLatency()
        {
            try
            {
                var snapshot = _realtimeSubtitleCoordinator?.LatencySnapshot();
                if (snapshot == null || (snapshot.PreviewSamples == 0 && snapshot.FinalSamples == 0)) return;
                Diagnostics.Logger.Info(
                    $"[RealtimeSubtitle] 实时字幕延迟汇总 previewP50={snapshot.PreviewP50Ms:0}ms previewP95={snapshot.PreviewP95Ms:0}ms " +
                    $"finalP50={snapshot.FinalP50Ms:0}ms finalP95={snapshot.FinalP95Ms:0}ms " +
                    $"translateP50={snapshot.TranslationP50Ms:0}ms translateP95={snapshot.TranslationP95Ms:0}ms " +
                    $"previewSamples={snapshot.PreviewSamples} finalSamples={snapshot.FinalSamples}");
            }
            catch { }
        }

        void PersistRealtimeConfig()
        {
            try
            {
                _realtimeTranslationConfig.Normalize();
                _realtimeTranslationConfig.Enabled = _realtimeSubtitleRunning;
                AppSettings.Current.RealtimeTranslation = _realtimeTranslationConfig.Clone();
                AppSettings.Current.Save();
                Diagnostics.Logger.Debug($"[RealtimeSubtitle] 实时字幕配置已保存 enabled={_realtimeSubtitleRunning} source={_realtimeTranslationConfig.SourceLanguage} target={_realtimeTranslationConfig.TargetLanguage}");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[RealtimeSubtitle] 实时字幕配置保存失败 error={ex.GetType().Name}: {ex.Message}");
            }
        }

        void NotifyRealtimeBlocked(string title, string body)
        {
            try { Services.ToastService.ShowSimple(Services.ToastKind.Error, title, body, null, 4200); } catch { }
            try { OpenSettings(SettingsWindow.RealtimeSubtitleTabIndex); } catch { }
        }

        static bool HasUsableTranslationProvider(RealtimeTranslationConfig config)
        {
            if (config?.Providers == null) return false;
            foreach (var p in config.Providers)
            {
                if (p == null || !p.Enabled) continue;
                if (!TranslationProviderPresets.IsKindSupported(p.Kind)) continue;
                switch (p.Kind)
                {
                    case TranslationProviderKind.MyMemory:
                        return true;
                    case TranslationProviderKind.AzureTranslator:
                        if (!string.IsNullOrWhiteSpace(p.BaseUrl) && !string.IsNullOrWhiteSpace(p.ResolveApiKey()))
                            return true;
                        break;
                    case TranslationProviderKind.BaiduTranslate:
                        if (!string.IsNullOrWhiteSpace(p.AppId) && !string.IsNullOrWhiteSpace(p.ResolveApiKey()))
                            return true;
                        break;
                    case TranslationProviderKind.OpenAiCompatible:
                        if (string.IsNullOrWhiteSpace(p.BaseUrl) || string.IsNullOrWhiteSpace(p.Model))
                            break;
                        var preset = TranslationProviderPresets.Find(p.PresetId);
                        if (preset != null && !preset.RequiresKey)
                            return true;
                        if (!string.IsNullOrWhiteSpace(p.ResolveApiKey()))
                            return true;
                        break;
                }
            }
            return false;
        }

        void SyncRealtimeSubtitleToggles()
        {
            var on = _realtimeSubtitleRunning;
            try { BtnRealtimeSubtitle.IsChecked = on; } catch { }
            try { _overlayManager?.OverlayWpf?.SetRealtimeSubtitle(on); } catch { }
        }

        void OnRealtimeSubtitleShellPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainShellViewModel.IsPaused)
                || e.PropertyName == nameof(MainShellViewModel.IsMuted)
                || e.PropertyName == nameof(MainShellViewModel.PlaybackMode))
            {
                if (_shell.IsPaused || _shell.PlaybackMode == PlaybackMode.Stopped)
                {
                    _realtimeSubtitlePending.Clear();
                    HideRealtimeSubtitlePopup();
                    try { _realtimeSubtitleCoordinator?.ClearBatch(); } catch { }
                }
                UpdateRealtimePauseState();
            }
            else if (e.PropertyName == nameof(MainShellViewModel.CurrentChannel))
            {
                ClearRealtimeSubtitles();
            }
        }

        void UpdateRealtimePauseState()
        {
            if (_realtimeSpeechService == null) return;
            var paused = _shell.IsPaused
                || _shell.PlaybackMode == PlaybackMode.Stopped
                || (_realtimeTranslationConfig.PauseOnMute && _shell.IsMuted);
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] 实时字幕暂停状态更新 paused={paused} shellPaused={_shell.IsPaused} muted={_shell.IsMuted} mode={_shell.PlaybackMode}");
            try { _realtimeSpeechService.SetPaused(paused); } catch { }
            if (paused)
            {
                _realtimeSubtitlePending.Clear();
                HideRealtimeSubtitlePopup();
            }
        }

        void ClearRealtimeSubtitles()
        {
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] 清空实时字幕 pending={_realtimeSubtitlePending.Count}");
            _lastRealtimeSubtitleDisplay = null;
            _realtimeSubtitlePending.Clear();
            try { _realtimeSubtitleCoordinator?.ClearBatch(); } catch { }
            HideRealtimeSubtitlePopup();
        }

        void OnRealtimeSubtitlePlaybackStarting(Channel? channel)
        {
            ClearRealtimeSubtitles();
            if (!_realtimeSubtitleHooked) return;
            // Only the explicit auto-start option may start the pipeline without a button click.
            // Whenever the backend starts, the progress-bar button is synced on so the UI never
            // shows "off" while local ASR or translation APIs are running.
            if (_realtimeTranslationConfig.AutoStartOnPlay && !_realtimeSubtitleRunning)
            {
                Diagnostics.Logger.Info("[RealtimeSubtitle] 播放开始，自动启动实时字幕");
                if (TryStartRealtimeSpeechPipeline())
                {
                    _realtimeTranslationConfig.Enabled = true;
                    PersistRealtimeConfig();
                }
                SyncRealtimeSubtitleToggles();
            }
        }

        void OnRealtimeSegmentRecognized(SpeechSegmentResult segment)
        {
            if (!_realtimeSubtitleRunning) return;
            try { _realtimeSubtitleCoordinator?.Submit(segment); }
            catch (Exception ex) { Diagnostics.Logger.Warn($"[RealtimeSubtitle] 提交识别结果失败 segmentId={segment.SegmentId} error={ex.GetType().Name}: {ex.Message}"); }
        }

        void OnRealtimeSegmentPartial(SpeechSegmentResult segment)
        {
            if (!_realtimeSubtitleRunning) return;
            try { _realtimeSubtitleCoordinator?.SubmitPartial(segment); }
            catch (Exception ex) { Diagnostics.Logger.Debug($"[RealtimeSubtitle] 提交识别片段失败 segmentId={segment.SegmentId} error={ex.GetType().Name}: {ex.Message}"); }
        }

        void OnRealtimeSpeechError(Exception ex)
        {
            Diagnostics.Logger.Warn($"[RealtimeSubtitle] 实时语音服务异常 error={ex.GetType().Name}: {ex.Message}");
        }

        void OnRealtimeSubtitleReady(SubtitleDisplay display)
        {
            if (display == null) return;
            // Translation completes on a worker thread; every WPF member (including IsVisible)
            // must be touched on the UI dispatcher thread.
            if (Dispatcher.CheckAccess())
            {
                HandleRealtimeSubtitleReadyOnUi(display);
                return;
            }
            try
            {
                Dispatcher.BeginInvoke(
                    new Action(() => HandleRealtimeSubtitleReadyOnUi(display)),
                    DispatcherPriority.Normal);
            }
            catch
            {
                Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕最终结果调度失败 sequence={display.Sequence}");
            }
        }

        void OnRealtimeSubtitlePreviewReady(SubtitleDisplay display)
        {
            if (display == null) return;
            if (Dispatcher.CheckAccess())
            {
                HandleRealtimeSubtitlePreviewOnUi(display);
                return;
            }
            try
            {
                Dispatcher.BeginInvoke(
                    new Action(() => HandleRealtimeSubtitlePreviewOnUi(display)),
                    DispatcherPriority.Normal);
            }
            catch
            {
                Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕预览调度失败 sequence={display.Sequence}");
            }
        }

        void OnRealtimeSubtitlePartialReady(SubtitleDisplay display)
        {
            if (display == null) return;
            if (Dispatcher.CheckAccess())
            {
                HandleRealtimeSubtitlePartialOnUi(display);
                return;
            }
            try
            {
                Dispatcher.BeginInvoke(
                    new Action(() => HandleRealtimeSubtitlePartialOnUi(display)),
                    DispatcherPriority.Normal);
            }
            catch
            {
                Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕片段调度失败 segmentId={display.SegmentId}");
            }
        }

        /// <summary>Grows the original text of the utterance being spoken, in place.</summary>
        void HandleRealtimeSubtitlePartialOnUi(SubtitleDisplay display)
        {
            if (!_realtimeSubtitleRunning || _shell.IsPaused) return;
            if (!display.IsPreview) return;
            if (!CanShowRealtimeSubtitlePopup()) return;
            if (_realtimeSubtitlePending.Count > 0) return;
            if (RealtimeSubtitlePopup.IsOpen)
            {
                if (_lastRealtimeSubtitleDisplay == null || !_lastRealtimeSubtitleDisplay.IsPreview
                    || _lastRealtimeSubtitleDisplay.SegmentId != display.SegmentId)
                    return;
                _lastRealtimeSubtitleDisplay = display;
                RenderRealtimeSubtitle(display, animate: false);
                RestartRealtimeSubtitleHideTimer();
                return;
            }
            if (_lastRealtimeSubtitleDisplay?.SegmentId == display.SegmentId) return;
            ShowRealtimeSubtitleNow(display, animate: true);
        }

        void HandleRealtimeSubtitlePreviewOnUi(SubtitleDisplay display)
        {
            if (!_realtimeSubtitleRunning || _shell.IsPaused) return;
            if (!CanShowRealtimeSubtitlePopup())
            {
                HideRealtimeSubtitlePopup(clearPending: false);
                return;
            }
            if (!display.IsPreview) return;
            // A finalized utterance replaces its own partial preview in place even while the
            // popup is open, so the text never flashes empty between streaming and final.
            if (RealtimeSubtitlePopup.IsOpen && _realtimeSubtitlePending.Count == 0
                && display.SegmentId != 0 && _lastRealtimeSubtitleDisplay != null
                && _lastRealtimeSubtitleDisplay.IsPreview
                && _lastRealtimeSubtitleDisplay.SegmentId == display.SegmentId
                && (_lastRealtimeSubtitleDisplay.Sequence == 0 || display.Sequence == 0
                    || _lastRealtimeSubtitleDisplay.Sequence == display.Sequence))
            {
                _lastRealtimeSubtitleDisplay = display;
                RenderRealtimeSubtitle(display, animate: false);
                RestartRealtimeSubtitleHideTimer();
                return;
            }
            // Previews are only an idle-time convenience. While any card or queued final
            // translation is on screen, the translated sentences own the display order so
            // nothing gets skipped just to keep up with the speaker.
            if (RealtimeSubtitlePopup.IsOpen || _realtimeSubtitlePending.Count > 0) return;
            if (_lastRealtimeSubtitleDisplay?.Sequence == display.Sequence) return;

            try { _realtimeSubtitlePaceTimer?.Stop(); } catch { }
            ShowRealtimeSubtitleNow(display, animate: true);
        }

        void HandleRealtimeSubtitleReadyOnUi(SubtitleDisplay display)
        {
            if (!_realtimeSubtitleRunning) return;
            if (_shell.IsPaused) return;
            // Completeness comes first: every translated sentence is queued in sequence
            // order and displayed for a readable duration instead of being dropped as stale.
            EnqueueRealtimeSubtitle(display);
        }

        /// <summary>Shows every sentence card in order, holding each long enough to read.</summary>
        void EnqueueRealtimeSubtitle(SubtitleDisplay display)
        {
            // Preview -> final translation for the same sentence updates in place immediately,
            // including replacing the streaming partial preview of the same utterance.
            var replacesPreview = _lastRealtimeSubtitleDisplay != null
                && _lastRealtimeSubtitleDisplay.IsPreview
                && display.SegmentId != 0
                && _lastRealtimeSubtitleDisplay.SegmentId == display.SegmentId;
            if (_lastRealtimeSubtitleDisplay?.Sequence == display.Sequence || replacesPreview)
            {
                ShowRealtimeSubtitleNow(display, animate: true);
                return;
            }

            InsertPendingInOrder(display);
            _realtimeSubtitleHideTimer?.Stop();

            if (!CanShowRealtimeSubtitlePopup())
            {
                // Keep the sentence queued; it is shown once the video area is visible again.
                HideRealtimeSubtitlePopup(clearPending: false);
                return;
            }

            if (!RealtimeSubtitlePopup.IsOpen)
            {
                ShowNextQueuedRealtimeSubtitle();
                return;
            }

            var remaining = RemainingRealtimeSubtitleHoldMs();
            var hasMorePages = RealtimeSubtitleView.PageIndex + 1 < RealtimeSubtitleView.PageCount;
            if (remaining <= 0 && !hasMorePages && _realtimeSubtitlePending.Count > 0
                && _realtimeSubtitlePending[0].Sequence == display.Sequence)
            {
                ShowNextQueuedRealtimeSubtitle();
                return;
            }

            EnsureRealtimeSubtitlePaceTimer(remaining);
        }

        void InsertPendingInOrder(SubtitleDisplay display)
        {
            for (var index = 0; index < _realtimeSubtitlePending.Count; index++)
            {
                if (_realtimeSubtitlePending[index].Sequence == display.Sequence)
                {
                    _realtimeSubtitlePending[index] = display;
                    return;
                }
                if (_realtimeSubtitlePending[index].Sequence > display.Sequence)
                {
                    _realtimeSubtitlePending.Insert(index, display);
                    return;
                }
            }
            _realtimeSubtitlePending.Add(display);
        }

        double RemainingRealtimeSubtitleHoldMs()
        {
            if (_lastRealtimeSubtitleDisplay == null || !RealtimeSubtitlePopup.IsOpen) return 0;
            var hold = _realtimeSubtitleCurrentHoldMs > 0
                ? _realtimeSubtitleCurrentHoldMs
                : RealtimeSubtitleHoldMs(_lastRealtimeSubtitleDisplay);
            var elapsed = (DateTime.UtcNow - _realtimeSubtitleShownUtc).TotalMilliseconds;
            return Math.Max(0, hold - elapsed);
        }

        int RealtimeSubtitleHoldMs(SubtitleDisplay display)
        {
            return RealtimeSubtitleTiming.ReadingHoldMs(RealtimeSubtitleHoldText(display));
        }

        /// <summary>
        /// Runs when the current page or card has been visible long enough: flip to the next page
        /// of the same card first, then show the next queued sentence, then fade out.
        /// </summary>
        void AdvanceRealtimeSubtitle()
        {
            if (!_realtimeSubtitleRunning || _shell.IsPaused) return;
            if (RealtimeSubtitlePopup.IsOpen)
            {
                var pageIndex = RealtimeSubtitleView.PageIndex;
                if (pageIndex + 1 < RealtimeSubtitleView.PageCount)
                {
                    ShowRealtimeSubtitlePage(pageIndex + 1);
                    return;
                }
            }
            if (_realtimeSubtitlePending.Count > 0)
            {
                ShowNextQueuedRealtimeSubtitle();
                return;
            }
            BeginRealtimeSubtitleFadeOut();
        }

        void ShowRealtimeSubtitlePage(int pageIndex)
        {
            if (_lastRealtimeSubtitleDisplay == null || !RealtimeSubtitlePopup.IsOpen) return;
            _realtimeSubtitlePageIndex = pageIndex;
            _realtimeSubtitleShownUtc = DateTime.UtcNow;
            RenderRealtimeSubtitle(_lastRealtimeSubtitleDisplay, animate: true);
            ScheduleRealtimeSubtitleHold();
        }

        /// <summary>
        /// Starts the timer for the currently visible page: intermediate pages stay long enough to
        /// read, while the final page of the card uses the configured hold before fading out.
        /// </summary>
        void ScheduleRealtimeSubtitleHold()
        {
            if (!RealtimeSubtitlePopup.IsOpen) return;
            try { _realtimeSubtitleHideTimer?.Stop(); } catch { }
            try { _realtimeSubtitlePaceTimer?.Stop(); } catch { }

            var pageCount = RealtimeSubtitleView.PageCount;
            var pageIndex = RealtimeSubtitleView.PageIndex;
            _realtimeSubtitlePageIndex = pageIndex;
            var isLastPage = pageIndex >= pageCount - 1;

            if (isLastPage && _realtimeSubtitlePending.Count == 0)
            {
                _realtimeSubtitleCurrentHoldMs = Math.Clamp(
                    (_realtimeTranslationConfig.Style ?? new SubtitleStyleConfig()).HoldMs, 500, 10000);
                RestartRealtimeSubtitleHideTimer();
                return;
            }

            var pageText = RealtimeSubtitleView.PageReadingText(pageIndex);
            if (string.IsNullOrEmpty(pageText) && _lastRealtimeSubtitleDisplay != null)
                pageText = RealtimeSubtitleHoldText(_lastRealtimeSubtitleDisplay);
            var hold = RealtimeSubtitleTiming.ReadingHoldMs(pageText);
            // When several cards are waiting, tighten each page's hold proportionally but never
            // below the readable minimum so the queue catches up without flashing text away.
            if (_realtimeSubtitlePending.Count >= 4)
                hold = Math.Max(RealtimeSubtitleTiming.MinReadingHoldMs, (int)Math.Round(hold * 0.75));
            _realtimeSubtitleCurrentHoldMs = hold;
            EnsureRealtimeSubtitlePaceTimer(_realtimeSubtitleCurrentHoldMs);
        }

        static string RealtimeSubtitleHoldText(SubtitleDisplay display)
            => string.IsNullOrWhiteSpace(display.TranslatedText) ? display.OriginalText : display.TranslatedText;

        void ShowNextQueuedRealtimeSubtitle()
        {
            if (_realtimeSubtitlePending.Count == 0) return;
            if (!_realtimeSubtitleRunning || _shell.IsPaused)
            {
                _realtimeSubtitlePending.Clear();
                return;
            }
            if (!CanShowRealtimeSubtitlePopup())
            {
                HideRealtimeSubtitlePopup(clearPending: false);
                return;
            }

            var next = _realtimeSubtitlePending[0];
            _realtimeSubtitlePending.RemoveAt(0);
            ShowRealtimeSubtitleNow(next, animate: true);
        }

        void ShowRealtimeSubtitleNow(SubtitleDisplay display, bool animate)
        {
            if (!CanShowRealtimeSubtitlePopup())
            {
                // Do not lose a card that was already dequeued: keep it queued and retry
                // once the player is visible again.
                InsertPendingInOrder(display);
                HideRealtimeSubtitlePopup(clearPending: false);
                return;
            }
            _lastRealtimeSubtitleDisplay = display;
            _realtimeSubtitlePageIndex = 0;
            _realtimeSubtitleShownUtc = DateTime.UtcNow;
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] 准备显示字幕 sequence={display.Sequence} segmentId={display.SegmentId} preview={display.IsPreview} fallback={display.IsFallback} chars={display.TranslatedText.Length} animate={animate}");
            try { _realtimeSubtitleVisibilityTimer?.Stop(); } catch { }
            RenderRealtimeSubtitle(display, animate);
            ScheduleRealtimeSubtitleHold();
        }

        void RefreshRealtimeSubtitleVisibility()
        {
            if (!_realtimeSubtitleRunning || _shell.IsPaused)
            {
                try { _realtimeSubtitleVisibilityTimer?.Stop(); } catch { }
                return;
            }
            if (!CanShowRealtimeSubtitlePopup())
            {
                if (RealtimeSubtitlePopup != null && RealtimeSubtitlePopup.IsOpen)
                    HideRealtimeSubtitlePopup(clearPending: false);
                else
                    EnsureRealtimeSubtitleVisibilityRetry();
                return;
            }
            // Resume the sequential queue after the player becomes visible/active again.
            if (RealtimeSubtitlePopup == null || RealtimeSubtitlePopup.IsOpen)
            {
                try { _realtimeSubtitleVisibilityTimer?.Stop(); } catch { }
                return;
            }
            if (_realtimeSubtitlePending.Count > 0)
            {
                try { _realtimeSubtitleVisibilityTimer?.Stop(); } catch { }
                ShowNextQueuedRealtimeSubtitle();
                return;
            }
            // A temporary hide keeps the current card so it can be restored instead of
            // disappearing until the next sentence arrives.
            if (_lastRealtimeSubtitleDisplay != null)
            {
                try { _realtimeSubtitleVisibilityTimer?.Stop(); } catch { }
                ShowRealtimeSubtitleNow(_lastRealtimeSubtitleDisplay, animate: false);
                return;
            }
            try { _realtimeSubtitleVisibilityTimer?.Stop(); } catch { }
        }

        /// <summary>Keeps polling the coverage guard while captions are waiting to be shown.</summary>
        void EnsureRealtimeSubtitleVisibilityRetry()
        {
            var timer = _realtimeSubtitleVisibilityTimer;
            if (timer == null) return;
            if (!_realtimeSubtitleRunning || _shell.IsPaused
                || (_realtimeSubtitlePending.Count == 0 && _lastRealtimeSubtitleDisplay == null))
            {
                try { timer.Stop(); } catch { }
                return;
            }
            if (!timer.IsEnabled) timer.Start();
        }

        void EnsureRealtimeSubtitlePaceTimer(double delayMs)
        {
            if (_realtimeSubtitlePaceTimer == null) return;
            _realtimeSubtitlePaceTimer.Stop();
            _realtimeSubtitlePaceTimer.Interval = TimeSpan.FromMilliseconds(
                Math.Clamp(delayMs, 20, RealtimeSubtitleTiming.MaxReadingHoldMs));
            _realtimeSubtitlePaceTimer.Start();
        }

        void RestartRealtimeSubtitleHideTimer()
        {
            _realtimeSubtitleHideTimer?.Stop();
            if (_realtimeSubtitleHideTimer == null) return;
            var style = _realtimeTranslationConfig.Style ?? new SubtitleStyleConfig();
            _realtimeSubtitleHideTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(style.HoldMs, 500, 10000));
            _realtimeSubtitleHideTimer.Start();
        }

        void RenderRealtimeSubtitle(SubtitleDisplay display, bool animate)
        {
            try
            {
                var style = _realtimeTranslationConfig.Style ?? new SubtitleStyleConfig();
                style.Normalize();
                var bilingual = string.Equals(style.SubtitleMode, "Bilingual", StringComparison.OrdinalIgnoreCase);
                var sameText = string.Equals(
                    (display.OriginalText ?? "").Trim(),
                    (display.TranslatedText ?? "").Trim(),
                    StringComparison.OrdinalIgnoreCase);
                var showOriginal = bilingual && !sameText && !display.IsFallback && !string.IsNullOrWhiteSpace(display.OriginalText);
                var badge = style.ShowStatusBadge && display.IsFallback
                    ? (string.IsNullOrWhiteSpace(display.StatusText)
                        ? Localizer.S("RealtimeTranslation_FallbackBadge", "原文")
                        : display.StatusText)
                    : "";

                // The view applies MaxWidthPercent itself so alignment and background stay accurate.
                var hostWidth = Math.Max(120, VideoArea.ActualWidth);
                RealtimeSubtitleView.Apply(
                    style,
                    display.TranslatedText,
                    display.OriginalText,
                    showOriginal,
                    display.IsFallback,
                    badge);
                RealtimeSubtitleView.SetPage(_realtimeSubtitlePageIndex);
                LayoutRealtimeSubtitleHost(hostWidth);
                _realtimeSubtitlePageIndex = RealtimeSubtitleView.PageIndex;

                _realtimeSubtitleRenderVersion++;
                if (!RealtimeSubtitlePopup.IsOpen)
                {
                    RealtimeSubtitlePopup.IsOpen = true;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!RealtimeSubtitlePopup.IsOpen) return;
                        MoveRealtimeSubtitlePopup();
                        ApplyRealtimeSubtitlePopupStyle();
                        // The popup HWND may only exist after its first layout pass; re-assert
                        // placement once more so the first caption of a session is never misplaced.
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (RealtimeSubtitlePopup.IsOpen) MoveRealtimeSubtitlePopup();
                        }), DispatcherPriority.Render);
                    }), DispatcherPriority.Loaded);
                }
                else
                {
                    // Apply the new height immediately so the subtitle never lingers with the
                    // previous (shorter) popup height for a frame, then re-assert after layout.
                    MoveRealtimeSubtitlePopup();
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (RealtimeSubtitlePopup.IsOpen) MoveRealtimeSubtitlePopup();
                    }), DispatcherPriority.Render);
                }

                var slide = RealtimeSubtitleView.RenderTransform as TranslateTransform;
                if (slide == null)
                {
                    slide = new TranslateTransform();
                    RealtimeSubtitleView.RenderTransform = slide;
                }
                if (style.FadeAnimation && animate)
                {
                    RealtimeSubtitleView.BeginAnimation(UIElement.OpacityProperty,
                        new DoubleAnimation(RealtimeSubtitleView.Opacity, 1.0,
                            new Duration(TimeSpan.FromMilliseconds(140)))
                        {
                            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                        });
                    slide.BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(8.0, 0.0, new Duration(TimeSpan.FromMilliseconds(140)))
                        {
                            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                        });
                }
                else
                {
                    RealtimeSubtitleView.BeginAnimation(UIElement.OpacityProperty, null);
                    RealtimeSubtitleView.Opacity = 1.0;
                    slide.BeginAnimation(TranslateTransform.YProperty, null);
                    slide.Y = 0;
                }
                Diagnostics.Logger.Debug($"[RealtimeSubtitle] 字幕渲染完成 sequence={display.Sequence} segmentId={display.SegmentId} preview={display.IsPreview} fallback={display.IsFallback} bilingual={showOriginal} pages={RealtimeSubtitleView.PageCount}");
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[RealtimeSubtitle] 字幕渲染失败 sequence={display.Sequence} error={ex.GetType().Name}: {ex.Message}");
            }
        }

        void BeginRealtimeSubtitleFadeOut()
        {
            if (!RealtimeSubtitlePopup.IsOpen) return;
            var style = _realtimeTranslationConfig.Style;
            var version = _realtimeSubtitleRenderVersion;
            if (style == null || !style.FadeAnimation)
            {
                if (_realtimeSubtitlePending.Count > 0) ShowNextQueuedRealtimeSubtitle();
                else HideRealtimeSubtitlePopup();
                return;
            }
            var animation = new DoubleAnimation(RealtimeSubtitleView.Opacity, 0.0,
                new Duration(TimeSpan.FromMilliseconds(200)))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            animation.Completed += (_, _) =>
            {
                if (version != _realtimeSubtitleRenderVersion || _realtimeSubtitleHideTimer?.IsEnabled == true)
                    return;
                // A new sentence can arrive during the fade-out window; show it instead of
                // clearing the queue.
                if (_realtimeSubtitlePending.Count > 0)
                {
                    ShowNextQueuedRealtimeSubtitle();
                    return;
                }
                HideRealtimeSubtitlePopup();
            };
            RealtimeSubtitleView.BeginAnimation(UIElement.OpacityProperty, animation);
        }

        void HideRealtimeSubtitlePopup(bool clearPending = true)
        {
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] 隐藏字幕弹窗 clearPending={clearPending} pending={_realtimeSubtitlePending.Count}");
            try { _realtimeSubtitleHideTimer?.Stop(); } catch { }
            try { _realtimeSubtitlePaceTimer?.Stop(); } catch { }
            if (clearPending)
            {
                _realtimeSubtitlePending.Clear();
                _lastRealtimeSubtitleDisplay = null;
                try { _realtimeSubtitleVisibilityTimer?.Stop(); } catch { }
            }
            else
            {
                EnsureRealtimeSubtitleVisibilityRetry();
            }
            _realtimeSubtitlePageIndex = 0;
            _realtimeSubtitleCurrentHoldMs = 0;
            _realtimeSubtitleRenderVersion++;
            try { RealtimeSubtitleView.BeginAnimation(UIElement.OpacityProperty, null); } catch { }
            try { RealtimeSubtitleView.Opacity = 1.0; } catch { }
            try { if (RealtimeSubtitlePopup != null && RealtimeSubtitlePopup.IsOpen) RealtimeSubtitlePopup.IsOpen = false; } catch { }
        }

        void ScheduleRealtimeSubtitleMove()
        {
            if (RealtimeSubtitlePopup == null || !RealtimeSubtitlePopup.IsOpen || _realtimeSubtitleMoveScheduled) return;
            _realtimeSubtitleMoveScheduled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _realtimeSubtitleMoveScheduled = false;
                if (RealtimeSubtitlePopup.IsOpen) MoveRealtimeSubtitlePopup();
            }), DispatcherPriority.Render);
        }

        IntPtr GetRealtimeSubtitlePopupHandle()
        {
            try
            {
                var child = RealtimeSubtitlePopup.Child;
                if (child == null) return IntPtr.Zero;
                return (PresentationSource.FromVisual(child) as HwndSource)?.Handle ?? IntPtr.Zero;
            }
            catch { return IntPtr.Zero; }
        }

        void ApplyRealtimeSubtitlePopupStyle()
        {
            var handle = GetRealtimeSubtitlePopupHandle();
            if (handle == IntPtr.Zero) return;
            try
            {
                if (_realtimeSubtitlePopupSource == null)
                {
                    var source = HwndSource.FromHwnd(handle);
                    if (source != null)
                    {
                        _realtimeSubtitlePopupSource = source;
                        source.AddHook(RealtimeSubtitlePopupWindowProc);
                    }
                }
                var style = GetWindowLong(handle, GwlExStyle);
                var wanted = style | WsExNoActivate | WsExToolWindow | WsExTransparent;
                if (wanted != style)
                {
                    SetWindowLong(handle, GwlExStyle, wanted);
                    SetWindowPos(handle, RealtimeSubtitleHwndTopmost, 0, 0, 0, 0,
                        SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChanged);
                }
            }
            catch { }
        }

        IntPtr RealtimeSubtitlePopupWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmMouseActivate)
            {
                handled = true;
                return new IntPtr(MaNoActivate);
            }
            return IntPtr.Zero;
        }

        /// <summary>Measures and lays out the subtitle host synchronously and returns its DIP height.</summary>
        double LayoutRealtimeSubtitleHost(double width)
        {
            width = Math.Max(120, width);
            RealtimeSubtitleView.Measure(new System.Windows.Size(width, double.PositiveInfinity));
            var height = Math.Max(1, RealtimeSubtitleView.DesiredSize.Height);
            // Update WPF's own placement before the host changes size so the popup never
            // flashes at the top-left of the video area for a frame.
            UpdateRealtimeSubtitlePopupPlacementOffsets(height);
            RealtimeSubtitleHost.Width = width;
            RealtimeSubtitleHost.Height = height;
            RealtimeSubtitleHost.UpdateLayout();
            return height;
        }

        /// <summary>
        /// Keeps the Popup's WPF placement offsets aligned with the native screen position.
        /// Otherwise a layout pass or child resize snaps the popup back to the video top-left.
        /// </summary>
        void UpdateRealtimeSubtitlePopupPlacementOffsets(double hostHeight)
        {
            var style = _realtimeTranslationConfig.Style ?? new SubtitleStyleConfig();
            var videoHeight = Math.Max(1, VideoArea.ActualHeight);
            var isTop = string.Equals(style.Position, "Top", StringComparison.OrdinalIgnoreCase);
            var margin = isTop
                ? Math.Clamp(style.TopMargin, 0, 240)
                : Math.Clamp(style.BottomMargin, 0, 400);
            var top = isTop ? margin : videoHeight - hostHeight - margin;
            top = Math.Clamp(top, 0, Math.Max(0, videoHeight - hostHeight));
            RealtimeSubtitlePopup.HorizontalOffset = 0;
            RealtimeSubtitlePopup.VerticalOffset = top;
        }

        bool CanShowRealtimeSubtitlePopup()
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return false;
            if (VideoArea.ActualWidth <= 0 || VideoArea.ActualHeight <= 0) return false;
            return !IsRealtimeSubtitleCoveredByOtherApp();
        }

        /// <summary>
        /// The caption lives in a WPF Popup (always a top-most native window). Only hide it while
        /// another application actually covers the subtitle strip; windows covering other parts of
        /// the video (for example a chat window beside the caption) must not suppress subtitles.
        /// </summary>
        bool IsRealtimeSubtitleCoveredByOtherApp()
        {
            try
            {
                var width = VideoArea.ActualWidth;
                var height = VideoArea.ActualHeight;
                if (width <= 0 || height <= 0 || !VideoArea.IsVisible) return false;

                var style = _realtimeTranslationConfig.Style ?? new SubtitleStyleConfig();
                var isTop = string.Equals(style.Position, "Top", StringComparison.OrdinalIgnoreCase);
                var margin = isTop ? Math.Clamp(style.TopMargin, 0, 240) : Math.Clamp(style.BottomMargin, 0, 400);
                var hostHeight = RealtimeSubtitleHost != null ? RealtimeSubtitleHost.Height : 0;
                if (double.IsNaN(hostHeight) || hostHeight <= 1)
                    hostHeight = Math.Max(60, style.FontSize * 2.4);
                var bandTop = isTop ? margin : height - margin - hostHeight;
                bandTop = Math.Clamp(bandTop, 0, Math.Max(0, height - hostHeight));

                var dpi = VisualTreeHelper.GetDpi(VideoArea);
                var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                var topLeft = VideoArea.PointToScreen(new System.Windows.Point(0, bandTop));
                var rect = new Rect(
                    topLeft.X,
                    topLeft.Y,
                    width * scaleX,
                    hostHeight * scaleY);
                return Helpers.PlayerOverlayGuard.IsRectangleCoveredByOtherProcess(this, rect);
            }
            catch
            {
                return false;
            }
        }

        void MoveRealtimeSubtitlePopup()
        {
            try
            {
                if (!RealtimeSubtitlePopup.IsOpen) return;
                if (VideoArea.ActualWidth <= 0 || VideoArea.ActualHeight <= 0) return;
                var popupHandle = GetRealtimeSubtitlePopupHandle();
                if (popupHandle == IntPtr.Zero) return;

                ApplyRealtimeSubtitlePopupStyle();

                var style = _realtimeTranslationConfig.Style ?? new SubtitleStyleConfig();
                var dpi = VisualTreeHelper.GetDpi(VideoArea);
                var targetWidth = Math.Max(120, VideoArea.ActualWidth);

                double hostHeight;
                var widthChanged = double.IsNaN(RealtimeSubtitleHost.Width)
                    || Math.Abs(RealtimeSubtitleHost.Width - targetWidth) > 0.5;
                if (widthChanged)
                {
                    hostHeight = LayoutRealtimeSubtitleHost(targetWidth);
                }
                else
                {
                    RealtimeSubtitleView.Measure(new System.Windows.Size(targetWidth, double.PositiveInfinity));
                    var desiredHeight = Math.Max(1, RealtimeSubtitleView.DesiredSize.Height);
                    var heightChanged = double.IsNaN(RealtimeSubtitleHost.Height)
                        || Math.Abs(RealtimeSubtitleHost.Height - desiredHeight) > 0.5;
                    hostHeight = heightChanged
                        ? LayoutRealtimeSubtitleHost(targetWidth)
                        : RealtimeSubtitleHost.Height;
                }

                UpdateRealtimeSubtitlePopupPlacementOffsets(hostHeight);
                _realtimeSubtitlePageIndex = RealtimeSubtitleView.PageIndex;

                var topLeft = VideoArea.PointToScreen(new System.Windows.Point(0, 0));
                var bottomRight = VideoArea.PointToScreen(new System.Windows.Point(VideoArea.ActualWidth, VideoArea.ActualHeight));
                var videoLeft = (int)Math.Round(Math.Min(topLeft.X, bottomRight.X));
                var videoTop = (int)Math.Round(Math.Min(topLeft.Y, bottomRight.Y));
                var videoRight = (int)Math.Round(Math.Max(topLeft.X, bottomRight.X));
                var videoBottom = (int)Math.Round(Math.Max(topLeft.Y, bottomRight.Y));

                // Size the native popup window from the freshly laid out host instead of reading
                // GetWindowRect, which still carries the previous subtitle height at this point.
                var width = Math.Max(1, (int)Math.Round(targetWidth * dpi.DpiScaleX));
                var height = Math.Max(1, (int)Math.Round(hostHeight * dpi.DpiScaleY));

                // Horizontal alignment is rendered inside the full-width subtitle view.
                var left = videoLeft;
                int top = string.Equals(style.Position, "Top", StringComparison.OrdinalIgnoreCase)
                    ? videoTop + (int)Math.Round(Math.Clamp(style.TopMargin, 0, 240) * dpi.DpiScaleY)
                    : videoBottom - height - (int)Math.Round(Math.Clamp(style.BottomMargin, 0, 400) * dpi.DpiScaleY);

                // Keep the whole card inside the video area so the translation is never clipped.
                left = Math.Max(videoLeft, Math.Min(left, Math.Max(videoLeft, videoRight - width)));
                top = Math.Max(videoTop, Math.Min(top, Math.Max(videoTop, videoBottom - height)));

                // Re-assert top-most z-order on every move: when the player is not the active
                // window WPF can leave the popup behind the player surface.
                SetWindowPos(popupHandle, RealtimeSubtitleHwndTopmost, left, top, width, height,
                    SwpNoActivate);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[RealtimeSubtitle] 移动字幕弹窗失败 error={ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
