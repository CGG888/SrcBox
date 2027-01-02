using System;
using System.Collections.Generic;
using System.Linq;
using System.Timers;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public enum RecordingTriggerDisposition
    {
        Retry,
        Accepted,
        Rejected
    }

    public class ScheduledRecordingTriggerArgs : EventArgs
    {
        public string ReminderId { get; }
        public string Action { get; }
        public string ChannelId { get; }
        public string ChannelName { get; }
        public string? ChannelLogo { get; }
        public string ProgramTitle { get; }
        public DateTime ScheduledStart { get; }
        public DateTime ScheduledEnd { get; }
        public string? Url { get; }
        public string? RecordMode { get; }
        public int? RecordDurationMin { get; }
        public RecordingTriggerDisposition Disposition { get; private set; } = RecordingTriggerDisposition.Retry;
        public string? RejectionReason { get; private set; }

        public void Accept() => Disposition = RecordingTriggerDisposition.Accepted;

        public void Reject(string? reason = null)
        {
            Disposition = RecordingTriggerDisposition.Rejected;
            RejectionReason = reason;
        }

        public ScheduledRecordingTriggerArgs(string reminderId, string action, string channelId, string channelName, string? channelLogo,
            string programTitle, DateTime scheduledStart, DateTime scheduledEnd, string? url, string? recordMode, int? recordDurationMin)
        {
            ReminderId = reminderId;
            Action = action;
            ChannelId = channelId;
            ChannelName = channelName;
            ChannelLogo = channelLogo;
            ProgramTitle = programTitle;
            ScheduledStart = scheduledStart;
            ScheduledEnd = scheduledEnd;
            Url = url;
            RecordMode = recordMode;
            RecordDurationMin = recordDurationMin;
        }
    }

    public class ReminderService : IDisposable
    {
        private static readonly Lazy<ReminderService> _lazy = new Lazy<ReminderService>(() => new ReminderService());
        public static ReminderService Instance => _lazy.Value;
        private readonly System.Timers.Timer _timer = new System.Timers.Timer(1000) { AutoReset = false };
        private List<ScheduledReminder> _list = new List<ScheduledReminder>();
        private readonly HashSet<string> _preAlertsShown = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _recordingToastsShown = new HashSet<string>(StringComparer.Ordinal);

        public event EventHandler<ScheduledRecordingTriggerArgs>? RecordingTriggered;

        private ReminderService()
        {
            _timer.Elapsed += (_, __) => Tick();
        }

        public void Start()
        {
            try
            {
                _list = AppSettings.Current.ScheduledReminders ?? new List<ScheduledReminder>();
                try
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Reminder] 启动 loaded={_list.Count} enabled={_list.Count(x=>x.Enabled && !x.Completed)}");
                }
                catch { }
            }
            catch (Exception ex)
            {
                _list = new List<ScheduledReminder>();
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Reminder] 加载预约列表失败，使用空列表 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            // 先处理已经到点或刚过点（宽限内）的预约，然后再安排下一次
            ProcessDue();
            ScheduleNext();
            try { Logger.Debug($"[Reminder] 提醒服务已启动 loaded={_list.Count} enabled={_list.Count(x => x.Enabled && !x.Completed)}"); } catch { }
        }

        public void Import(IEnumerable<ScheduledReminder> items)
        {
            if (items == null) return;
            var map = _list.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            int imported = 0;
            int skipped = 0;
            foreach (var it in items)
            {
                if (it == null || string.IsNullOrWhiteSpace(it.Id)) { skipped++; continue; }
                map[it.Id] = it;
                imported++;
            }
            _list = map.Values.ToList();
            AppSettings.Current.ScheduledReminders = _list;
            AppSettings.Current.Save();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Reminder] 导入预约 imported={imported} total={_list.Count} skipped={skipped}");
            ScheduleNext();
        }

        void ScheduleNext()
        {
            try
            {
                var now = DateTime.UtcNow;
                var next = _list.Where(x => x.Enabled && !x.Completed)
                    .Select(x => new { Item = x, Due = ReminderSchedulePolicy.GetDueAtUtc(x, IsPreAlertShown(x)) })
                    .OrderBy(p => p.Due)
                    .FirstOrDefault();
                if (next == null)
                {
                    _timer.Stop();
                    try { Logger.Debug("[Reminder] 没有等待触发的预约，定时器已停止"); } catch { }
                    return;
                }
                var due = next.Due;
                // An overdue item here is waiting for its consumer (for example the channel
                // list is still loading). Retry once per second while it is inside the grace window.
                var remainingMs = (due - now).TotalMilliseconds;
                var ms = remainingMs >= int.MaxValue ? int.MaxValue : Math.Max(500, (int)remainingMs);
                _timer.Interval = ms;
                _timer.Start();
                try
                {
                    var act = next.Item?.Action ?? "";
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Reminder] 下次触发 at={due.ToLocalTime():yyyy-MM-dd HH:mm:ss} action={act} count={_list.Count(r=>r.Enabled && !r.Completed)}");
                }
                catch { }
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Reminder] 调度下一次触发失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        private static string ReminderKey(ScheduledReminder reminder)
        {
            return $"{reminder.Id}|{reminder.StartAtUtc.Ticks}|{reminder.Action}|{reminder.PreAlertSeconds}";
        }

        private bool IsPreAlertShown(ScheduledReminder reminder)
        {
            return !ReminderSchedulePolicy.IsRecordingAction(reminder.Action) ||
                   _preAlertsShown.Contains(ReminderKey(reminder));
        }

        /// <summary>
        /// Resolves the logo for a notification without ever blocking on the network. The cached file is
        /// used when it exists; otherwise a background download warms the cache for next time and the remote
        /// url is passed through (the toast shows its fallback icon for it).
        /// Blocking here used to freeze the UI: ProcessDue runs on the UI thread when a reminder is saved or
        /// the app starts, and the download's continuation is posted back to that same blocked dispatcher,
        /// so the two wait on each other forever.
        /// </summary>
        internal static string? ResolveLogoNonBlocking(string? channelName, string? logo)
        {
            if (string.IsNullOrWhiteSpace(logo)) return null;

            try
            {
                if (System.IO.File.Exists(logo)) return logo;

                var cached = LogoCacheService.Instance.GetCachedPath(logo);
                if (!string.IsNullOrWhiteSpace(cached) && System.IO.File.Exists(cached)) return cached;

                var url = logo;
                var name = channelName ?? "";
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try { await LogoCacheService.Instance.GetLogoPathAsync(name, url); }
                    catch (Exception ex) { try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[Reminder] 提醒台标预热失败 error={ex.GetType().Name} message={ex.Message}"); } catch { } }
                });

                return url;
            }
            catch (Exception oex)
            {
                try { Logger.Debug($"[Reminder] 提醒台标解析异常，回退原始地址 channel={channelName ?? ""} logo={logo} error={oex.GetType().Name} message={oex.Message}"); } catch { }
                return logo;
            }
        }

        private RecordingTriggerDisposition FireRecordingTrigger(ScheduledReminder r, string action, DateTime local, string? logoLocal)
        {
            var key = ReminderKey(r);
            if (_recordingToastsShown.Add(key))
            {
                try
                {
                    LibmpvIptvClient.Services.ToastService.ShowRecordingAppointment(
                        r.ChannelId ?? "", r.ChannelName ?? "", r.Note ?? "", local, logoLocal,
                        action == "record_front" ? "front" : "back",
                        r.PlayMode ?? "default", 0);
                    try { Logger.Debug($"[Reminder] 录制提醒提示已显示 id={r.Id} ch={r.ChannelName} action={action} mode={(action == "record_front" ? "front" : "back")} start={local:yyyy-MM-dd HH:mm:ss}"); } catch { }
                }
                catch (Exception ex)
                {
                    try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Reminder] 录制提醒提示显示失败 id={r.Id} ch={r.ChannelName} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                }
            }
            // Use custom duration if set, otherwise use EPG program end time
            var scheduledEnd = r.RecordDurationMin.HasValue
                ? r.StartAtUtc.ToLocalTime().AddMinutes(r.RecordDurationMin.Value)
                : r.EndTimeUtc.ToLocalTime();
            var args = new ScheduledRecordingTriggerArgs(
                r.Id, action, r.ChannelId ?? "", r.ChannelName ?? "", logoLocal,
                r.Note ?? "", r.StartAtUtc.ToLocalTime(), scheduledEnd,
                null, r.RecordMode, r.RecordDurationMin);
            try { Logger.Info($"[Reminder] 开始派发录制触发 id={r.Id} ch={r.ChannelName} program={r.Note} action={action} start={r.StartAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} end={scheduledEnd:yyyy-MM-dd HH:mm:ss} recordMode={r.RecordMode ?? ""} durationMin={r.RecordDurationMin}"); } catch { }
            try { RecordingTriggered?.Invoke(this, args); }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Reminder] 录制处理失败 id={r.Id} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }

            if (args.Disposition == RecordingTriggerDisposition.Accepted)
            {
                r.Completed = true;
                ForgetReminderKeys(r);
                try { LibmpvIptvClient.Diagnostics.Logger.Info($"[Reminder] 录制已接受 id={r.Id} ch={r.ChannelName} action={action}"); } catch { }
            }
            else if (args.Disposition == RecordingTriggerDisposition.Rejected)
            {
                r.Completed = true;
                ForgetReminderKeys(r);
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Reminder] 录制已拒绝 id={r.Id} ch={r.ChannelName} action={action} reason={args.RejectionReason}"); } catch { }
            }
            else
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Debug($"[Reminder] 录制等待处理 id={r.Id} action={action}"); } catch { }
            }
            return args.Disposition;
        }

        private void ForgetReminderKeys(ScheduledReminder reminder)
        {
            var key = ReminderKey(reminder);
            _preAlertsShown.Remove(key);
            _recordingToastsShown.Remove(key);
        }

        void Tick()
        {
            try
            {
                ProcessDue();
            }
            catch (Exception ex)
            {
                try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Reminder] 定时处理异常 error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            ScheduleNext();
        }

        void ProcessDue()
        {
            var now = DateTime.UtcNow;
            int ok = 0, miss = 0, rejected = 0, deferred = 0;
            bool changed = false;
            foreach (var r in _list.Where(x => x.Enabled && !x.Completed).OrderBy(x => x.StartAtUtc).ToList())
            {
                bool doPlay = ReminderSchedulePolicy.IsAutoplayAction(r.Action);
                bool doRecordFront = string.Equals(r.Action, "record_front", StringComparison.OrdinalIgnoreCase);
                bool doRecordBack = string.Equals(r.Action, "record_back", StringComparison.OrdinalIgnoreCase);
                bool isRecord = doRecordFront || doRecordBack;

                var preAt = ReminderSchedulePolicy.GetPreAlertAtUtc(r);

                if (doPlay && r.PreAlertSeconds > 0 && now >= preAt && now < r.StartAtUtc)
                {
                    try
                    {
                        var local = r.StartAtUtc.ToLocalTime();
                        string? logoLocal = null;
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(r.ChannelLogo))
                            {
                                if (System.IO.File.Exists(r.ChannelLogo)) logoLocal = r.ChannelLogo;
                                else logoLocal = ResolveLogoNonBlocking(r.ChannelName, r.ChannelLogo);
                            }
                        }
                        catch { }

                        try
                        {
                            LibmpvIptvClient.Services.ToastService.ShowPlayAppointment(
                                r.ChannelId ?? "", r.ChannelName ?? "", r.Note ?? "", local, logoLocal, r.PlayMode ?? "default",
                                ReminderSchedulePolicy.GetAutoplayCountdownSeconds(r, now));
                        }
                        catch (Exception ex)
                        {
                            try { Logger.Warn($"[Reminder] 播放预约预提醒提示显示失败 id={r.Id} ch={r.ChannelName} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                        }
                        r.Completed = true; changed = true; ok++;
                        try { LibmpvIptvClient.Diagnostics.Logger.Info($"[Reminder] pre-alert scheduled autoplay id={r.Id} ch={r.ChannelName} at={preAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}"); } catch { }
                    }
                    catch { }
                    continue;
                }

                // A recording pre-alert is informational only. Keep the reminder pending until
                // StartAtUtc, and remember that its notification was already shown.
                if (isRecord && ReminderSchedulePolicy.IsWithinPreAlertWindow(r, now))
                {
                    var key = ReminderKey(r);
                    if (_preAlertsShown.Add(key))
                    {
                        try
                        {
                            var local = r.StartAtUtc.ToLocalTime();
                            string? logoLocal = null;
                            try
                            {
                                if (!string.IsNullOrWhiteSpace(r.ChannelLogo))
                                {
                                    if (System.IO.File.Exists(r.ChannelLogo)) logoLocal = r.ChannelLogo;
                                    else logoLocal = ResolveLogoNonBlocking(r.ChannelName, r.ChannelLogo);
                                }
                            }
                            catch { }
                            LibmpvIptvClient.Services.ToastService.ShowReminder(
                                r.ChannelId ?? "", r.ChannelName ?? "", r.Note ?? "", local, logoLocal, false);
                            LibmpvIptvClient.Diagnostics.Logger.Info($"[Reminder] 录制预提醒 id={r.Id} ch={r.ChannelName} start={local:yyyy-MM-dd HH:mm:ss}");
                        }
                        catch (Exception ex)
                        {
                            try { Logger.Warn($"[Reminder] 录制预提醒提示显示失败 id={r.Id} ch={r.ChannelName} start={r.StartAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                        }
                    }
                    continue;
                }

                var triggerAt = doPlay || isRecord ? r.StartAtUtc : preAt;
                if (triggerAt <= now)
                {
                    var delta = (now - triggerAt).TotalSeconds;
                    if (!ReminderSchedulePolicy.IsWithinGrace(triggerAt, now))
                    {
                        r.Completed = true;
                        changed = true;
                        miss++;
                        ForgetReminderKeys(r);
                        try { LibmpvIptvClient.Diagnostics.Logger.Info($"[Reminder] 已错过触发 id={r.Id} ch={r.ChannelName} action={r.Action} due={triggerAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} delta={delta:F1}s"); } catch { }
                        continue;
                    }
                    try
                    {
                        var local = r.StartAtUtc.ToLocalTime();
                        string? logoLocal = null;
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(r.ChannelLogo))
                            {
                                if (System.IO.File.Exists(r.ChannelLogo)) logoLocal = r.ChannelLogo;
                                else logoLocal = ResolveLogoNonBlocking(r.ChannelName, r.ChannelLogo);
                            }
                        }
                        catch { }

                        var disposition = RecordingTriggerDisposition.Retry;
                        if (doPlay)
                        {
                            try
                            {
                                LibmpvIptvClient.Services.ToastService.ShowPlayAppointment(
                                    r.ChannelId ?? "", r.ChannelName ?? "", r.Note ?? "", local, logoLocal, r.PlayMode ?? "default",
                                    ReminderSchedulePolicy.GetAutoplayCountdownSeconds(r, now));
                            }
                            catch (Exception ex)
                            {
                                try { Logger.Warn($"[Reminder] 播放预约提示显示失败，回退普通通知 id={r.Id} ch={r.ChannelName} playMode={r.PlayMode ?? "default"} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                                NotificationService.Instance.ShowWithLogo(r.ChannelName ?? "", r.Note ?? "", local, logoLocal, 8000);
                            }
                        }
                        else if (doRecordFront)
                        {
                            disposition = FireRecordingTrigger(r, "record_front", local, logoLocal);
                        }
                        else if (doRecordBack)
                        {
                            disposition = FireRecordingTrigger(r, "record_back", local, logoLocal);
                        }
                        else
                        {
                            LibmpvIptvClient.Services.ToastService.ShowReminder(r.ChannelId ?? "", r.ChannelName ?? "", r.Note ?? "", local, logoLocal, true);
                        }
                        if (!isRecord)
                        {
                            r.Completed = true;
                            changed = true;
                            ok++;
                            try
                            {
                                LibmpvIptvClient.Diagnostics.Logger.Info($"[Reminder] fired id={r.Id} ch={r.ChannelName} action={r.Action} local={local:yyyy-MM-dd HH:mm:ss}");
                            }
                            catch { }
                        }
                        else if (disposition != RecordingTriggerDisposition.Retry)
                        {
                            changed = true;
                            if (disposition == RecordingTriggerDisposition.Accepted) ok++;
                            else rejected++;
                        }
                        else
                        {
                            deferred++;
                        }
                    }
                    catch (Exception ex)
                    {
                        try { LibmpvIptvClient.Diagnostics.Logger.Warn($"[Reminder] 触发失败 id={r.Id} ch={r.ChannelName} action={r.Action} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    }
                }
                else
                {
                    try
                    {
                        LibmpvIptvClient.Diagnostics.Logger.Debug($"[Reminder] 等待触发 id={r.Id} action={r.Action} due={triggerAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
                    }
                    catch { }
                }
            }
            try
            {
                if (ok + miss + rejected + deferred > 0)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Reminder] 处理汇总 ok={ok} missed={miss} rejected={rejected} deferred={deferred}");
                }
            }
            catch { }
            if (changed)
            {
                AppSettings.Current.ScheduledReminders = _list;
                AppSettings.Current.Save();
                try { Logger.Debug($"[Reminder] 预约状态已保存 count={_list.Count} ok={ok} missed={miss} rejected={rejected} deferred={deferred}"); } catch { }
            }
        }

        public void Dispose()
        {
            try { _timer.Stop(); _timer.Dispose(); } catch { }
            try { Logger.Debug("[Reminder] 提醒服务已释放"); } catch { }
        }
    }
}
