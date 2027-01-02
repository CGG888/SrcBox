using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Architecture.Core;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowStartupManager
    {
        private readonly MainWindow _window;
        private readonly MainShellViewModel _shell;

        /// <summary>Guards against a second check inside one process; the check itself runs on every launch.</summary>
        private bool _updateCheckStarted;
        private readonly object _updateCheckGate = new();
        private CancellationTokenSource? _updateCheckCts;
        private int _updateCheckGeneration;

        public MainWindowStartupManager(MainWindow window, MainShellViewModel shell)
        {
            _window = window;
            _shell = shell;
        }

        public void InitializeAppServices()
        {
            _window.EnableDarkTitleBarFromManager();
            try
            {
                NotificationService.Instance.SetMenuCallbacks(
                    openMain: () => { try { _window.Dispatcher.Invoke(() => { _window.Show(); _window.WindowState = WindowState.Normal; _window.Activate(); }); } catch { } },
                    openSettings: () => { try { _window.Dispatcher.Invoke(() => _window.OpenSettings()); } catch { } },
                    exitApp: () => { try { System.Windows.Application.Current.Shutdown(); } catch { } },
                    openReminder: () => { try { _window.Dispatcher.Invoke(() => ReminderWindowManager.OpenOrActivate()); } catch { } },
                    openRecordingList: () => { try { _window.Dispatcher.Invoke(() => { var w = new ScheduledRecordingListWindow { Owner = _window }; w.Show(); }); } catch { } },
                    openM3uManage: () => { try { _window.Dispatcher.Invoke(() => M3uWindowManager.OpenOrActivate()); } catch { } },
                    openMultiScreen: (count) => { try { _window.Dispatcher.Invoke(() => _window.OpenMultiScreen(count)); } catch { } }
                );
                NotificationService.Instance.SetTrayTooltip("SrcBox");
            }
            catch { }
            try { ReminderService.Instance.RecordingTriggered += OnRecordingTriggered; } catch { }
            try
            {
                var oldDefault = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SrcBox", "logo-cache");
                if (!string.IsNullOrWhiteSpace(AppSettings.Current.Logo.CacheDir) &&
                    string.Equals(AppSettings.Current.Logo.CacheDir, oldDefault, StringComparison.OrdinalIgnoreCase))
                {
                    AppSettings.Current.Logo.CacheDir = "";
                    AppSettings.Current.Save();
                    try { Logger.Info("[App] Logo缓存目录已迁移"); } catch { }
                }
            }
            catch { }
        }

        public void InitializeAutoLoad()
        {
            // Startup never resumes a channel synchronously: drop any pending per-playlist restore arm
            // before the silent load, otherwise a leftover arm (or the constructor's combo-box
            // selection) would start playback on launch and freeze the UI while the dialog has not
            // appeared yet. The remembered channel is resumed later, after the window is shown
            // (see ScheduleResumeLastChannel).
            try { _shell.SourceLoader.ClearPendingRestore(); } catch { }

            if (!AppSettings.Current.AutoLoadLastSource)
            {
                // "Remember the last playlist source" is off: the user picks the source manually.
                Logger.Info("[App] 启动时不自动载入列表源（设置已关闭）");
                return;
            }

            var loadStarted = false;
            if (!string.IsNullOrWhiteSpace(AppSettings.Current.LastLocalM3uPath) &&
                File.Exists(AppSettings.Current.LastLocalM3uPath))
            {
                Logger.Info($"[Playlist] 正在自动加载上次本地 M3U path={AppSettings.Current.LastLocalM3uPath}");
                _ = _shell.LoadChannels(AppSettings.Current.LastLocalM3uPath);
                loadStarted = true;
            }
            else if (AppSettings.Current.SavedSources != null)
            {
                var lastSelected = AppSettings.Current.SavedSources.FirstOrDefault(s => s.IsSelected);
                if (lastSelected != null)
                {
                    Logger.Info($"[Playlist] 正在自动加载上次选择的源 name={lastSelected.Name} url={lastSelected.Url}");
                    // The load itself must not start playback; the channel memory is resumed afterwards.
                    _shell.MenuActions.LoadM3u(lastSelected, restoreChannel: false);
                    loadStarted = true;
                }
            }

            if (loadStarted)
            {
                ScheduleResumeLastChannel();
            }

            // No full-list source health scan on startup: sources are probed only when their
            // channel starts playing (SourceHealthService.ProbeChannelSourcesAsync) so ONU /
            // modem line limits are not consumed at launch.
        }

        /// <summary>
        /// Starts timer processing only after playback, the recording manager and the trigger
        /// subscriber are ready. A due reminder is retried briefly while the playlist is loading.
        /// </summary>
        public void StartReminders()
        {
            try { ReminderService.Instance.Start(); } catch { }
        }

        private bool _resumeScheduled;

        /// <summary>
        /// Resumes the channel the user last watched, but only once the window is up and the
        /// auto-loaded playlist is ready. Issue #51/#46: the old launch path played a channel while
        /// the main window was still initialising (mpv init and the EPG title sync on the UI thread),
        /// which could leave the second launch frozen. Delaying the playback past that window keeps
        /// the convenience without the hang.
        /// </summary>
        private void ScheduleResumeLastChannel()
        {
            if (_resumeScheduled) return;
            if (!AppSettings.Current.RememberChannelPerPlaylist) return;
            _resumeScheduled = true;
            _ = ResumeLastChannelAsync();
        }

        private async System.Threading.Tasks.Task ResumeLastChannelAsync()
        {
            if (!AppSettings.Current.RememberChannelPerPlaylist) return;
            try
            {
                // The auto-load runs asynchronously: wait (bounded) for the channel list, bailing out
                // as soon as the user starts something themselves.
                for (var attempt = 0; attempt < 40; attempt++)
                {
                    await System.Threading.Tasks.Task.Delay(250);
                    if (!_window.IsLoaded) return;
                    if (_shell.CurrentChannel != null) return;
                    if (_shell.Channels != null && _shell.Channels.Count > 0) break;
                }
                if (!_window.IsLoaded) return;
                if (_shell.CurrentChannel != null) return;
                if (_shell.Channels == null || _shell.Channels.Count == 0) return;

                // Give the startup I/O (EPG download, logo warmup) a moment so the resume does not
                // compete with it, then play through the dispatcher.
                await System.Threading.Tasks.Task.Delay(1200);
                if (!_window.IsLoaded || _shell.CurrentChannel != null) return;
                var dispatcher = _window.Dispatcher;
                if (dispatcher.CheckAccess()) _shell.TryResumeLastChannel();
                else dispatcher.BeginInvoke(new Action(() => _shell.TryResumeLastChannel()));
            }
            catch (Exception ex)
            {
                try { Logger.Debug("[Startup] resume last channel failed: " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// Runs the silent version check on every launch, in the background. It never prompts the user and
        /// never blocks startup; a newer release lights the title-bar badge. A daily throttle used to skip
        /// the check, which kept a release that appeared right after the previous check invisible until the
        /// next day, so the check is no longer gated by time.
        /// </summary>
        public void StartBackgroundUpdateCheck()
        {
            if (_updateCheckStarted) return;
            _updateCheckStarted = true;

            try
            {
                var service = ResolveUpdateService();
                var currentVersion = service.GetCurrentVersion();
                var channel = UpdateChannelOptions.Parse(AppSettings.Current.UpdateChannel);

                // R1: packages the running build has already caught up with are obsolete.
                try { UpdatePackageStore.Default.CleanupObsolete(currentVersion); } catch { }

                // An update found earlier stays visible: this launch's lookup may fail (offline, blocked,
                // rate limited) and must not hide a release the user has not installed yet.
                RestoreKnownUpdate(currentVersion, channel);

                _ = RunUpdateCheckAsync(service, channel, TimeSpan.FromSeconds(3));
            }
            catch (Exception ex)
            {
                try { Logger.Debug("[Update] 启动检查异常: " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// Re-runs the silent check after the saved channel changed. Any check in flight for the old
        /// channel is cancelled, and its late result is discarded by the generation guard.
        /// </summary>
        public void RecheckForChannelChange()
        {
            try
            {
                var service = ResolveUpdateService();
                var channel = UpdateChannelOptions.Parse(AppSettings.Current.UpdateChannel);
                _ = RunUpdateCheckAsync(service, channel, TimeSpan.FromMilliseconds(200));
            }
            catch (Exception ex)
            {
                try { Logger.Debug("[Update] 通道切换后重查异常: " + ex.Message); } catch { }
            }
        }

        /// <summary>
        /// Lights the badge from the release a previous session found or from a verified installer kept in
        /// the local package store, without any network call. Records belonging to the other channel are
        /// ignored: the dot always describes the currently saved channel.
        /// </summary>
        private void RestoreKnownUpdate(string currentVersion, UpdateChannel channel)
        {
            try
            {
                var channelTag = UpdateChannelOptions.ToTag(channel);
                var best = FindNewerCandidate(currentVersion, channelTag);
                if (best == null) return;

                _window.Dispatcher.Invoke(() =>
                {
                    try { _shell.UpdateBadge.ApplyKnownRelease(best); } catch { }
                });
            }
            catch { }
        }

        private static ReleaseInfo? FindNewerCandidate(string currentVersion, string channelTag)
        {
            ReleaseInfo? best = null;
            static void Consider(ref ReleaseInfo? current, ReleaseInfo? candidate, string currentVersion, string channelTag)
            {
                if (candidate == null || string.IsNullOrWhiteSpace(candidate.Version)) return;
                if (!string.Equals(UpdateChannelOptions.Normalize(candidate.Channel), channelTag, StringComparison.Ordinal)) return;
                if (!GithubUpdateService.IsNewerVersion(candidate.Version, currentVersion)) return;
                if (current == null || SemanticVersion.Compare(candidate.Version, current.Version) > 0)
                {
                    current = candidate;
                }
            }

            try { Consider(ref best, AppSettings.Current.KnownNewerRelease, currentVersion, channelTag); } catch { }
            try
            {
                var store = UpdatePackageStore.Default;
                var channel = UpdateChannelOptions.Parse(channelTag);
                Consider(ref best, store.FindLatestCompleted(channel, currentVersion)?.Release, currentVersion, channelTag);
            }
            catch { }
            return best;
        }

        private async System.Threading.Tasks.Task RunUpdateCheckAsync(IUpdateService service, UpdateChannel channel, TimeSpan initialDelay)
        {
            var generation = StartGeneration(out var cts);
            try
            {
                // Let the startup I/O settle (channel list, EPG download, logo warmup) before competing
                // with it: the check is invisible until it finds something, and the first seconds of a
                // launch are the busiest - a lookup squeezed into them used to time out.
                await System.Threading.Tasks.Task.Delay(initialDelay, cts.Token).ConfigureAwait(false);

                var result = await service.CheckForUpdatesAsync(channel, useMirrors: true, cts.Token).ConfigureAwait(false);

                // Drop answers that belong to a channel the user already left.
                lock (_updateCheckGate)
                {
                    if (generation != _updateCheckGeneration) return;
                }
                if (UpdateChannelOptions.Parse(AppSettings.Current.UpdateChannel) != channel) return;

                _window.Dispatcher.Invoke(() =>
                {
                    lock (_updateCheckGate)
                    {
                        if (generation != _updateCheckGeneration) return;
                    }
                    if (UpdateChannelOptions.Parse(AppSettings.Current.UpdateChannel) != channel) return;
                    try { UpdateCheckState.ApplyResult(result, channel, _shell.UpdateBadge); } catch { }
                });
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer check (channel switch): nothing to report.
            }
            catch (Exception ex)
            {
                try { Logger.Debug("[Update] 静默检查失败: " + ex.Message); } catch { }
            }
        }

        private int StartGeneration(out CancellationTokenSource cts)
        {
            lock (_updateCheckGate)
            {
                _updateCheckGeneration++;
                try { _updateCheckCts?.Cancel(); } catch { }
                try { _updateCheckCts?.Dispose(); } catch { }
                _updateCheckCts = new CancellationTokenSource();
                cts = _updateCheckCts;
                return _updateCheckGeneration;
            }
        }

        private static IUpdateService ResolveUpdateService()
        {
            try { return SrcBoxArchitectureHost.Kernel.Resolve<IUpdateService>(); }
            catch { return new GithubUpdateService(HttpClientService.Instance.Client); }
        }

        private void OnRecordingTriggered(object? sender, ScheduledRecordingTriggerArgs e)
        {
            try
            {
                _window.Dispatcher.Invoke(() =>
                {
                    try { _window.HandleScheduledRecordingTrigger(e); } catch { }
                });
            }
            catch { }
        }
    }
}
