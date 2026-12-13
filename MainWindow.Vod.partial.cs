using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Windows.Dialogs;

namespace LibmpvIptvClient
{
    /// <summary>
    /// VOD glue: opens the detail dialog, resolves the playable URL through the coordinator and keeps
    /// the dock's now-playing strip in sync. Nothing here touches the live channel flow, except the
    /// explicit "back to live" action.
    /// </summary>
    public partial class MainWindow
    {
        VodPlaybackCoordinator? _vodCoordinator;
        readonly VodResumeStore _vodResumeStore = new();

        VodItem? _currentVodItem;
        VodSourceRef? _currentVodSource;
        Channel? _lastLiveChannelBeforeVod;
        int _currentVodLine;
        int _currentVodEpisode = 1;
        int _vodEpisodeCount;
        bool _vodIntroSeekApplied;
        bool _vodEndHandled;

        void InitVodPlayback()
        {
            _vodCoordinator = new VodPlaybackCoordinator(VodAggregator.Instance, _vodResumeStore);

            _shell.VodDock.OpenDetailRequested += card =>
            {
                try { Dispatcher.InvokeAsync(() => OpenVodDetail(card.Item)); } catch { }
            };
            _shell.VodDock.NextEpisodeRequested += () =>
            {
                try { Dispatcher.InvokeAsync(() => _ = PlayNextVodEpisodeAsync()); } catch { }
            };
            _shell.VodDock.BackToLiveRequested += () =>
            {
                try { Dispatcher.InvokeAsync(BackToLiveFromVod); } catch { }
            };
            _shell.VodDock.ShowNowPlayingDetailRequested += () =>
            {
                try
                {
                    Dispatcher.InvokeAsync(() =>
                    {
                        var item = _shell.VodDock.NowPlayingItem;
                        if (item != null) OpenVodDetail(item);
                    });
                }
                catch { }
            };

            _shell.VodPlaybackTick += OnVodPlaybackTick;
        }

        /// <summary>
        /// Per-tick VOD housekeeping: skip the intro once per episode, and treat "inside the outro"
        /// or mpv's eof as the end of the episode. Auto-next then reuses the normal "next" path, so
        /// resume bookkeeping and the now-playing strip stay in sync.
        /// </summary>
        void OnVodPlaybackTick(double? timePos, double? duration)
        {
            try
            {
                if (!_shell.VodDock.IsVodPlaying || _currentVodItem == null) return;
                var settings = AppSettings.Current?.Vod;
                if (settings == null) return;

                var pos = timePos ?? 0;
                var dur = duration ?? 0;
                if (dur <= 0 || pos < 0) return;

                if (!_vodIntroSeekApplied && settings.SkipIntroSeconds > 0)
                {
                    _vodIntroSeekApplied = true;
                    var target = Math.Min(settings.SkipIntroSeconds, Math.Max(0, dur - 5));
                    // Only jump forward, and only when the stream has just started: a user seek back
                    // into the intro must not be undone on the next tick.
                    if (pos < target - 1)
                    {
                        try { _shell.PlayerEngine?.SeekAbsolute(target); } catch { }
                    }
                    return;
                }

                if (_vodEndHandled) return;

                var skipOutro = Math.Clamp(settings.SkipOutroSeconds, 0, Services.Vod.VodSettings.MaxSkipSeconds);
                var inOutro = skipOutro > 0 && dur > skipOutro + 5 && pos >= dur - skipOutro;
                var eof = _shell.PlayerEngine?.IsEofReached() == true;
                if (!inOutro && !eof) return;

                _vodEndHandled = true;
                if (!settings.AutoNextEpisode) return;
                _ = PlayNextVodEpisodeAsync();
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Vod] playback tick failed: {ex.Message}");
            }
        }

        void OpenVodDetail(VodItem item)
        {
            try
            {
                var viewModel = new VodDetailViewModel(item, VodAggregator.Instance, _vodResumeStore);
                viewModel.Initialize();
                var dialog = new VodDetailWindow(viewModel) { Owner = this };
                if (dialog.ShowDialog() == true && dialog.Result != null)
                    _ = PlayVodRequestAsync(dialog.Result);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Vod] open detail failed: {ex.Message}");
            }
        }

        async Task PlayVodRequestAsync(VodPlaybackRequest request)
        {
            var coordinator = _vodCoordinator;
            if (coordinator == null) return;

            try
            {
                var result = await coordinator.PlayAsync(request).ConfigureAwait(true);
                ApplyVodPlaybackResult(result);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Vod] playback resolve failed: {ex.Message}");
                _shell.VodDock.Notify(string.Format(
                    Helpers.ResxLocalizer.Get("Vod_Playback_Failed", "点播失败：{0}"), ex.Message));
            }
        }

        void ApplyVodPlaybackResult(VodPlaybackResult result)
        {
            if (result.Outcome is VodPlayOutcome.Direct or VodPlayOutcome.Extracted &&
                !string.IsNullOrWhiteSpace(result.MediaUrl))
            {
                StartVodPlayback(result);
                return;
            }

            if (result.Outcome == VodPlayOutcome.BrowserOpened)
            {
                _shell.VodDock.Notify(Helpers.ResxLocalizer.Get("Vod_Playback_BrowserOpened", "已在浏览器打开播放页"));
                return;
            }

            _shell.VodDock.Notify(Helpers.ResxLocalizer.Get("Vod_Playback_Failed", "点播失败：没有可用的播放地址"));
        }

        void StartVodPlayback(VodPlaybackResult result)
        {
            // Keep the live channel from before the first episode only: switching episodes must not
            // overwrite it with null once the live selection has been cleared.
            if (!_shell.VodDock.IsVodPlaying) _lastLiveChannelBeforeVod = _shell.CurrentChannel;
            _currentVodItem = result.Detail;
            _currentVodSource = result.Source;
            _currentVodLine = result.LineIndex;
            _currentVodEpisode = result.EpisodeIndex + 1;
            _vodIntroSeekApplied = false;
            _vodEndHandled = false;

            try
            {
                var groups = VodPlayUrlParser.Parse(result.Detail.PlayUrl);
                _vodEpisodeCount = groups.Count > 0
                    ? groups[Math.Clamp(result.LineIndex, 0, groups.Count - 1)].Episodes.Count
                    : 0;
            }
            catch { _vodEpisodeCount = 0; }

            // A channel that was never played leaves PlaceholderPanel above the WinForms video
            // host: mpv would render audio but the picture stays hidden. Reveal the host first.
            try
            {
                PlaceholderPanel.Visibility = Visibility.Collapsed;
                VideoHost.Visibility = Visibility.Visible;
            }
            catch { }

            _shell.ChannelPlaybackActions.PlayVodUrl(result.MediaUrl!, result.Detail.Title, _currentVodEpisode);
            _shell.VodDock.SetNowPlaying(result.Detail, _currentVodEpisode, result.Source.SiteName);
        }

        async Task PlayNextVodEpisodeAsync()
        {
            var item = _currentVodItem;
            var source = _currentVodSource;
            var coordinator = _vodCoordinator;
            if (item == null || source == null || coordinator == null) return;

            if (_vodEpisodeCount > 0 && _currentVodEpisode >= _vodEpisodeCount)
            {
                _shell.VodDock.Notify(Helpers.ResxLocalizer.Get("Vod_Playback_LastEpisode", "已是最后一集"));
                return;
            }

            var request = new VodPlaybackRequest(
                item,
                source,
                _currentVodLine,
                _currentVodEpisode, // 0-based index of the next episode
                OpenInBrowser: false);

            try
            {
                var result = await coordinator.PlayAsync(request).ConfigureAwait(true);
                ApplyVodPlaybackResult(result);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Error($"[Vod] next episode failed: {ex.Message}");
            }
        }

        void BackToLiveFromVod()
        {
            _currentVodItem = null;
            _currentVodSource = null;
            _vodEpisodeCount = 0;
            _vodIntroSeekApplied = false;
            _vodEndHandled = false;
            _shell.VodDock.ClearNowPlaying();

            var channel = _lastLiveChannelBeforeVod ?? _shell.CurrentChannel;
            _lastLiveChannelBeforeVod = null;
            if (channel != null)
            {
                try { PlayChannel(channel); } catch (Exception ex) { Diagnostics.Logger.Warn($"[Vod] back to live failed: {ex.Message}"); }
                return;
            }

            try
            {
                _shell.PlayerEngine?.Stop();
                _shell.DispatchPlaybackEvent(new StopPlayback(IsAuto: false));
            }
            catch { }
        }
    }
}
