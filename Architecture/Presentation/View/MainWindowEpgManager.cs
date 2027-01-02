using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Presentation.View
{
    public class MainWindowEpgManager
    {
        private readonly MainWindow _window;
        private readonly MainShellViewModel _shell;
        private readonly MainWindowOverlayManager _overlayManager;
        private readonly EpgService? _epgService;
        private bool _suppressAutoScroll;
        private string? _lastEpgChannelKey;
        private ScrollViewer? _epgScrollViewer;
        private bool _epgScrollEventsHooked;
        private bool _epgLoadedHooked;
        private bool _ignoreAutoScrollEvents;
        public bool IsAutoScrollSuppressed => _suppressAutoScroll;
        private string? _lastCenteredChannelKey;
        private DateTime _lastCenteredStart;
        private DateTime _lastCenteredEnd;
        private DateTime _lastLoggedEpgDate;
        private string? _lastLoggedEpgChannel;
        private int _lastEpgProgramCount;
        private int _lastEpgVisibleCount;

        public MainWindowEpgManager(MainWindow window, MainShellViewModel shell, MainWindowOverlayManager overlayManager, EpgService? epgService)
        {
            _window = window;
            _shell = shell;
            _overlayManager = overlayManager;
            _epgService = epgService;
        }

        public void UpdateEpgDisplay()
        {
            if (_epgService == null) return;
            _shell.EpgActions.SyncChannelCurrentProgramTitles(
                _shell.Channels,
                ch => _epgService.GetCurrentProgram(ch.TvgId, ch.TvgName, ch.Name));

            if (_window.EpgPanel.Visibility == Visibility.Visible && _shell.CurrentChannel != null)
            {
                if (AppSettings.Current.Epg.StrictMatchByPlaybackTime && (_shell.IsTimeshiftActive || _shell.CurrentPlayingProgram != null))
                {
                    var t = _shell.GetPlaybackLocalTime();
                    if (t.HasValue) { RefreshEpgListInternal(_shell.CurrentChannel, t.Value, false, true); return; }
                }
                RefreshEpgListInternal(_shell.CurrentChannel, null, false, true);
            }
        }

        public void SyncEpgReminderList()
        {
            try
            {
                if (_shell.CurrentChannel == null) return;
                if (_window.EpgPanel.Visibility != Visibility.Visible) return;
                if (_window.ListEpg.ItemsSource is IEnumerable<EpgProgram> items)
                {
                    var key = _shell.CurrentChannel.TvgId ?? _shell.CurrentChannel.Id ?? "";
                    // Rows raise PropertyChanged for IsBooked, so a changed flag repaints just that row.
                    _shell.EpgReminderSyncActions.SyncBookedFlags(items, key, AppSettings.Current.ScheduledReminders);
                }
            }
            catch { }
        }

        public void CbEpg_Click(object sender, RoutedEventArgs e)
        {
            var show = _shell.ViewToggleActions.ResolveEpgVisible(_window.CbEpg.IsChecked);
            if (_shell.WindowStateActions.IsFullscreen)
            {
                if (show) _window.ShowFullscreenEpg();
                else _window.CloseFullscreenEpg();
            }
            else
            {
                _window.EpgColumn.Width = new GridLength(show ? 320 : 0);
                _window.EpgPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }

            try { _overlayManager.OverlayWpf?.SetEpgVisible(show); } catch { }

            // Remember the layout so the next launch opens the same panels (not in fullscreen, where
            // the EPG is a floating window, and not in minimal mode, which hides it temporarily).
            if (!_shell.WindowStateActions.IsFullscreen && !_shell.IsMinimalMode && !_window.SuppressPanelLayoutPersistence)
            {
                try
                {
                    AppSettings.Current.ShowEpgPanel = show;
                    AppSettings.Current.Save();
                }
                catch { }
            }
            if (show) AttachEpgListInteractions();
            var plan = _shell.ViewToggleActions.BuildEpgRefreshPlan(
                show,
                _shell.CurrentChannel != null,
                AppSettings.Current.Epg.StrictMatchByPlaybackTime,
                _shell.IsTimeshiftActive || _shell.CurrentPlayingProgram != null,
                _shell.GetPlaybackLocalTime());
            if (plan.ShouldRefresh && _shell.CurrentChannel != null)
            {
                if (plan.PreferredTime.HasValue) RefreshEpgListInternal(_shell.CurrentChannel, plan.PreferredTime.Value, !_suppressAutoScroll, true);
                else RefreshEpgListInternal(_shell.CurrentChannel, null, !_suppressAutoScroll, true);
            }
        }

        public void BtnEpgCollapse_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _window.CbEpg.IsChecked = false;
                CbEpg_Click(_window.CbEpg, new RoutedEventArgs());
            }
            catch { }
        }

        public void RefreshEpgList(Channel ch)
        {
            RefreshEpgListInternal(ch, null, false, true);
        }

        public void RefreshEpgList(Channel ch, DateTime focusTime)
        {
            RefreshEpgListInternal(ch, focusTime, false, true);
        }

        public void RefreshEpgListWithFocus(Channel ch, DateTime focusTime, bool forceScroll)
        {
            RefreshEpgListInternal(ch, focusTime, forceScroll, true);
        }

        public void RefreshEpgListWithFocus(Channel ch, DateTime focusTime, bool forceScroll, bool allowAutoScroll)
        {
            RefreshEpgListInternal(ch, focusTime, forceScroll, allowAutoScroll);
        }

        public void UpdateEpgDateUI()
        {
            var state = _shell.EpgActions.BuildDateNavigationState(_shell.AvailableDates, _shell.CurrentEpgDate, DateTime.Today);
            _shell.CurrentEpgDate = state.CurrentDate;
            _window.TxtCurrentDate.Text = state.Label;
            _window.BtnPrevDay.IsEnabled = state.CanPrev;
            _window.BtnNextDay.IsEnabled = state.CanNext;
        }

        public void BtnPrevDay_Click(object sender, RoutedEventArgs e)
        {
            MarkUserEpgNavigation();
            var next = _shell.EpgActions.MoveToPrevDate(_shell.AvailableDates, _shell.CurrentEpgDate);
            if (next.HasValue)
            {
                _shell.CurrentEpgDate = next.Value;
                UpdateEpgDateUI();
                FilterEpgList();
            }
        }

        public void BtnNextDay_Click(object sender, RoutedEventArgs e)
        {
            MarkUserEpgNavigation();
            var next = _shell.EpgActions.MoveToNextDate(_shell.AvailableDates, _shell.CurrentEpgDate);
            if (next.HasValue)
            {
                _shell.CurrentEpgDate = next.Value;
                UpdateEpgDateUI();
                FilterEpgList();
            }
        }

        public void FilterEpgList()
        {
            if (_shell.CurrentChannel == null) return;
            var programs = _epgService?.GetPrograms(_shell.CurrentChannel.TvgId, _shell.CurrentChannel.TvgName, _shell.CurrentChannel.Name);
            if (programs == null || programs.Count == 0)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 频道无节目单数据，使用回退节目单 channel={_shell.CurrentChannel.Name} loading={_epgService?.IsLoading == true}"); } catch { }
                programs = GenerateFallbackEpg();
            }
            var filtered = _shell.EpgActions.FilterProgramsForDate(programs, _shell.CurrentEpgDate).Items.ToList();
            try
            {
                var key = _shell.CurrentChannel.TvgId ?? _shell.CurrentChannel.Id ?? "";
                var playbackTime = _shell.PlaybackMode switch
                {
                    PlaybackMode.Timeshift => _shell.PlaybackFocusTime ?? _shell.GetPlaybackLocalTime() ?? _shell.CurrentPlayingProgram?.Start,
                    PlaybackMode.Replay => _shell.PlaybackFocusTime ?? _shell.GetPlaybackLocalTime() ?? _shell.CurrentPlayingProgram?.Start,
                    PlaybackMode.RecordingPlayback => _shell.PlaybackFocusTime ?? _shell.GetPlaybackLocalTime() ?? _shell.CurrentPlayingProgram?.Start,
                    _ => null
                };
                _shell.EpgActions.ApplyProgramFlags(
                    filtered,
                    key,
                    AppSettings.Current.ScheduledReminders,
                    _shell.CurrentPlayingProgram,
                    DateTime.Now,
                    playbackTime);
            }
            catch { }
            _window.ListEpg.ItemsSource = filtered;
            if (!_suppressAutoScroll)
            {
                if (_shell.CurrentEpgDate == DateTime.Today)
                {
                    var now = DateTime.Now;
                    var current = _shell.EpgActions.ResolveScrollTargetForToday(filtered, now);
                    if (current != null) _window.ListEpg.ScrollIntoView(current);
                }
                else
                {
                    if (_window.ListEpg.Items.Count > 0) _window.ListEpg.ScrollIntoView(_window.ListEpg.Items[0]);
                }
            }
        }

        public void AttachEpgListInteractions()
        {
            if (_window.ListEpg == null) return;
            TryHookEpgScrollViewer();
            if (!_epgLoadedHooked)
            {
                _window.ListEpg.Loaded += OnEpgListLoaded;
                _epgLoadedHooked = true;
            }
        }

        private void OnEpgListLoaded(object sender, RoutedEventArgs e)
        {
            TryHookEpgScrollViewer();
        }

        private void TryHookEpgScrollViewer()
        {
            if (_epgScrollEventsHooked) return;
            _epgScrollViewer = FindScrollViewer(_window.ListEpg);
            if (_epgScrollViewer == null) return;
            _epgScrollViewer.PreviewMouseWheel += OnEpgUserScroll;
            _epgScrollViewer.PreviewMouseDown += OnEpgUserScroll;
            _epgScrollViewer.ScrollChanged += OnEpgScrollChanged;
            _epgScrollEventsHooked = true;
        }

        private void OnEpgUserScroll(object? sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_ignoreAutoScrollEvents) return;
            MarkUserEpgNavigation();
        }

        private void OnEpgScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            if (_ignoreAutoScrollEvents) return;
            if (Math.Abs(e.VerticalChange) > 0.1)
            {
                MarkUserEpgNavigation();
            }
        }

        private void MarkUserEpgNavigation()
        {
            _suppressAutoScroll = true;
        }

        public void ResetAutoScrollSuppression()
        {
            _suppressAutoScroll = false;
        }

        private void RefreshEpgListInternal(Channel ch, DateTime? focusTime, bool forceScroll, bool allowAutoScroll)
        {
            if (ch == null) return;
            var key = ch.TvgId ?? ch.Id ?? ch.Name ?? "";
            if (!string.Equals(_lastEpgChannelKey, key, StringComparison.OrdinalIgnoreCase))
            {
                _suppressAutoScroll = false;
                _lastEpgChannelKey = key;
            }

            _window.LblEpgChannel.Text = ch.Name;
            var programs = _epgService?.GetPrograms(ch.TvgId, ch.TvgName, ch.Name);
            if (!string.Equals(_lastLoggedEpgChannel, ch.Name, StringComparison.OrdinalIgnoreCase))
            {
                _lastLoggedEpgChannel = ch.Name;
                try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 渲染频道 {ch.Name} EPG 列表，数据条数={(programs?.Count ?? 0)}"); } catch { }
            }

            var suppressAutoScroll = _suppressAutoScroll || !allowAutoScroll;
            var useFocusDate = focusTime.HasValue && (!suppressAutoScroll || forceScroll);
            var focusDate = useFocusDate ? _shell.EpgActions.ResolveDateForFocus(focusTime.Value) : _shell.CurrentEpgDate;
            if (focusDate == default) focusDate = DateTime.Today;
            _shell.CurrentEpgDate = focusDate;
            _shell.AvailableDates.Clear();

            if (programs == null || programs.Count == 0)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 频道无节目单数据，使用回退节目单 channel={ch.Name} loading={_epgService?.IsLoading == true}"); } catch { }
                programs = GenerateFallbackEpg();
            }
            var dataSet = _shell.EpgActions.BuildEpgDataSet(programs, focusDate);
            _shell.AvailableDates = dataSet.AvailableDates.ToList();
            _shell.CurrentEpgDate = dataSet.CurrentDate;
            UpdateEpgDateUI();
            var filtered = dataSet.Items.ToList();
            try
            {
                var playbackTime = _shell.PlaybackMode switch
                {
                    PlaybackMode.Timeshift => focusTime ?? _shell.PlaybackFocusTime ?? _shell.GetPlaybackLocalTime() ?? _shell.CurrentPlayingProgram?.Start,
                    PlaybackMode.Replay => focusTime ?? _shell.PlaybackFocusTime ?? _shell.GetPlaybackLocalTime() ?? _shell.CurrentPlayingProgram?.Start,
                    PlaybackMode.RecordingPlayback => focusTime ?? _shell.PlaybackFocusTime ?? _shell.GetPlaybackLocalTime() ?? _shell.CurrentPlayingProgram?.Start,
                    _ => null
                };
                _shell.EpgActions.ApplyProgramFlags(
                    filtered,
                    key,
                    AppSettings.Current.ScheduledReminders,
                    _shell.CurrentPlayingProgram,
                    DateTime.Now,
                    playbackTime);
            }
            catch { }
            var priorOffset = suppressAutoScroll ? _epgScrollViewer?.VerticalOffset : null;
            _window.ListEpg.ItemsSource = filtered;
            var programDelta = programs.Count - _lastEpgProgramCount;
            var visibleDelta = filtered.Count - _lastEpgVisibleCount;
            if (programDelta != 0 || visibleDelta != 0)
            {
                _lastEpgProgramCount = programs.Count;
                _lastEpgVisibleCount = filtered.Count;
                try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 节目列表刷新 channel={ch.Name} date={_shell.CurrentEpgDate:yyyy-MM-dd} programs={programs.Count} visible={filtered.Count} programDelta={programDelta} visibleDelta={visibleDelta}"); } catch { }
            }
            if (_shell.CurrentEpgDate.Date != _lastLoggedEpgDate.Date)
            {
                _lastLoggedEpgDate = _shell.CurrentEpgDate.Date;
                try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 日期 {_shell.CurrentEpgDate:yyyy-MM-dd} 可见节目数 {filtered.Count}"); } catch { }
            }

            if (forceScroll || !suppressAutoScroll)
            {
                if (focusTime.HasValue)
                {
                    var target = _shell.EpgSelectionSyncActions.ResolveSelectionTarget(filtered, focusTime.Value);
                    if (target == null) target = filtered.FirstOrDefault(p => p.IsPlaying);
                    if (target != null && (forceScroll || ShouldCenterTarget(target, key))) ScrollItemIntoViewCentered(target);
                    else if (_window.ListEpg.Items.Count > 0) _window.ListEpg.ScrollIntoView(_window.ListEpg.Items[0]);
                }
                else if (_shell.CurrentEpgDate == DateTime.Today)
                {
                    var now = DateTime.Now;
                    var current = _shell.EpgActions.ResolveScrollTargetForToday(filtered, now);
                    if (current == null) current = filtered.FirstOrDefault(p => p.IsPlaying);
                    if (current != null && (forceScroll || ShouldCenterTarget(current, key))) ScrollItemIntoViewCentered(current);
                }
                else
                {
                    if (_window.ListEpg.Items.Count > 0) _window.ListEpg.ScrollIntoView(_window.ListEpg.Items[0]);
                }
            }
            else if (priorOffset.HasValue && _epgScrollViewer != null)
            {
                _window.ListEpg.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        _ignoreAutoScrollEvents = true;
                        var max = Math.Max(0, _epgScrollViewer.ExtentHeight - _epgScrollViewer.ViewportHeight);
                        var target = Math.Max(0, Math.Min(max, priorOffset.Value));
                        _epgScrollViewer.ScrollToVerticalOffset(target);
                    }
                    catch { }
                    finally { _ignoreAutoScrollEvents = false; }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private void ScrollItemIntoViewCentered(EpgProgram target)
        {
            if (target == null) return;
            if (_window.ListEpg == null) return;
            _ignoreAutoScrollEvents = true;
            _window.ListEpg.ScrollIntoView(target);
            _window.ListEpg.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    _window.ListEpg.ScrollIntoView(target);
                }
                catch { }
                finally { _ignoreAutoScrollEvents = false; }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private bool ShouldCenterTarget(EpgProgram target, string channelKey)
        {
            if (target == null) return false;
            if (!string.Equals(_lastCenteredChannelKey, channelKey ?? "", StringComparison.OrdinalIgnoreCase)
                || _lastCenteredStart != target.Start
                || _lastCenteredEnd != target.End)
            {
                _lastCenteredChannelKey = channelKey ?? "";
                _lastCenteredStart = target.Start;
                _lastCenteredEnd = target.End;
                return true;
            }
            return false;
        }

        private ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            if (root is ScrollViewer sv) return sv;
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var result = FindScrollViewer(child);
                if (result != null) return result;
            }
            return null;
        }

        public void ListEpg_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is System.Windows.Controls.ListBoxItem item && item.DataContext is EpgProgram prog)
            {
                if (prog.IsReplayableSlot && _shell.CurrentChannel != null)
                {
                    _shell.ChannelPlaybackActions.PlayCatchup(_shell.CurrentChannel, prog);
                    e.Handled = true;
                }
            }
        }

        public void EpgMenu_Remind_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_shell.CurrentChannel == null) return;
                var mi = sender as System.Windows.Controls.MenuItem;
                if (mi == null) return;
                var ctx = mi.DataContext as EpgProgram;
                if (ctx == null) return;
                var now = DateTime.Now;
                if (!_shell.EpgReminderActions.CanCreateReminder(ctx, now))
                {
                    try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 创建提醒跳过 channel={_shell.CurrentChannel?.Name} program={ctx.Title} reason=not-bookable"); } catch { }
                    return;
                }
                var dlg = new ReminderDialog(_shell.CurrentChannel.Name, ctx.Title, ctx.Start) { Owner = _window, WindowStartupLocation = WindowStartupLocation.CenterOwner, Topmost = _shell.WindowStateActions.IsFullscreen };
                if (dlg.ShowDialog() == true)
                {
                    var r = _shell.EpgReminderActions.BuildReminder(_shell.CurrentChannel, ctx, dlg.PreAlertSeconds, dlg.Action, null, dlg.RecordMode, dlg.RecordDurationMin);
                    _shell.EpgReminderActions.SaveReminder(r);
                    _shell.EpgReminderActions.NotifyReminder(r, _shell.CurrentChannel?.Logo);
                    try { LibmpvIptvClient.Diagnostics.Logger.Info($"[EPG] 提醒已创建 channel={_shell.CurrentChannel?.Name} program={ctx.Title} action={r.Action} start={r.StartAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} preAlert={r.PreAlertSeconds}s"); } catch { }
                }
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[EPG] 菜单创建提醒失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }

        public void EpgRemindButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is System.Windows.Controls.Button btn && btn.DataContext is EpgProgram ctx)
                    BookProgramme(_shell.CurrentChannel, ctx);
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[EPG] 按钮创建提醒失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }

        /// <summary>
        /// Books the programme a tap on the EPG timeline picked: the time row and the programme row of both bars
        /// hand their slot over here, so a tap on the timeline and a tap on the list's reminder button run the very
        /// same flow. The timeline only carries a light snapshot model, so the guide's own row is looked up by its
        /// slot first - that is what makes both surfaces mark the same <see cref="EpgProgram.IsBooked"/>.
        /// </summary>
        public void BookTimelineProgramme(Channel? channel, TimelineProgramme? programme)
        {
            if (channel == null || programme == null) return;
            var program = FindProgramme(channel, programme.Start, programme.End)
                          ?? new EpgProgram { Title = programme.Name, Start = programme.Start, End = programme.End };
            BookProgramme(channel, program);
        }

        /// <summary>
        /// The one booking flow: a future programme gets the reminder dialog (the only place the alert lead time and
        /// the record options are chosen), the reminder is saved and toasted, and a cancelled dialog rolls the
        /// marker back.
        /// </summary>
        internal void BookProgramme(Channel? channel, EpgProgram? program)
        {
            if (channel == null || program == null) return;
            if (!_shell.EpgReminderActions.CanCreateReminder(program, DateTime.Now))
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[EPG] 创建提醒跳过 channel={channel.Name} program={program.Title} reason=not-bookable"); } catch { }
                return;
            }
            var oldBooked = program.IsBooked;
            program.IsBooked = true;   // the row repaints itself through PropertyChanged
            var dlg = new ReminderDialog(channel.Name, program.Title, program.Start) { Owner = _window, WindowStartupLocation = WindowStartupLocation.CenterOwner, Topmost = _shell.WindowStateActions.IsFullscreen };
            if (dlg.ShowDialog() == true)
            {
                var r = _shell.EpgReminderActions.BuildReminder(channel, program, dlg.PreAlertSeconds, dlg.Action, dlg.PlayMode, dlg.RecordMode, dlg.RecordDurationMin);
                _shell.EpgReminderActions.SaveReminder(r);
                _shell.EpgReminderActions.NotifyReminder(r, channel.Logo);
                try { LibmpvIptvClient.Diagnostics.Logger.Info($"[EPG] 提醒已创建 channel={channel.Name} program={program.Title} action={r.Action} start={r.StartAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} preAlert={r.PreAlertSeconds}s"); } catch { }
            }
            else
            {
                program.IsBooked = oldBooked;
            }
        }

        /// <summary>The guide row behind a timeline slot, matched on the exact span first and on the start instant next.</summary>
        EpgProgram? FindProgramme(Channel channel, DateTime start, DateTime end)
        {
            try
            {
                var service = _shell.EpgService ?? _epgService;
                var programs = service?.GetPrograms(channel.TvgId, channel.TvgName, channel.Name);
                if (programs == null) return null;
                foreach (var p in programs) if (p.Start == start && p.End == end) return p;
                foreach (var p in programs) if (p.Start == start) return p;
            }
            catch { }
            return null;
        }

        private List<EpgProgram> GeneratePlaceholderEpg()
        {
            var list = new List<EpgProgram>();
            var today = DateTime.Today;
            for (int i = 0; i < 24; i++)
            {
                var start = today.AddHours(i);
                var end = today.AddHours(i + 1);
                list.Add(new EpgProgram
                {
                    Title = ResxLocalizer.Get("EPG_Featured", "精彩节目"),
                    Start = start,
                    End = end
                });
            }
            return list;
        }

        /// <summary>
        /// Fallback list for a channel the guide has no data for. While the guide is still downloading a
        /// single "loading" row is honest about what is happening; the 24 generic slots would look like
        /// real programmes and are therefore only used once the load has finished.
        /// </summary>
        private List<EpgProgram> GenerateFallbackEpg()
        {
            return _epgService?.IsLoading == true ? GenerateLoadingEpg() : GeneratePlaceholderEpg();
        }

        private static List<EpgProgram> GenerateLoadingEpg()
        {
            var now = DateTime.Now;
            return new List<EpgProgram>
            {
                new EpgProgram
                {
                    Title = ResxLocalizer.Get("EPG_Loading", "节目单加载中..."),
                    Start = now,
                    End = now.AddHours(1)
                }
            };
        }
    }
}
