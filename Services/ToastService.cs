using System;
using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public enum ToastKind
    {
        Appointment,
        ProgramStart,
        RecordStart,
        RecordStop,
        UploadSuccess,
        DownloadSuccess,
        DeleteLocal,
        DeleteRemote,
        DeleteBoth,
        UploadQueued,
        Error,
        UploadFailed,
        DownloadFailed,
        DeleteFailed,
        MetadataFailed,
        Info
    }
    public class ToastService
    {
        public static void Init()
        {
            try
            {
                AudioManager.Instance.PreloadDefaults();
                Logger.Info("[App] Toast 服务已初始化: audio_defaults_preloaded=true outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[App] Toast 服务初始化时预加载音频失败: reason={ex.Message} outcome=fallback");
            }
        }
        public static void ShowReminder(string channelId, string channelName, string program, DateTime startLocal, string? logoPath, bool isDue)
        {
            Logger.Debug($"[App] 提醒 Toast 已排队: kind=appointment is_due={isDue} channel_id={channelId} channel={channelName} program={program} start_local={startLocal:yyyy-MM-dd HH:mm}");
            System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
            {
                var owner = Helpers.OwnerWindowResolver.MainWindow as System.Windows.Window;
                var win = new ReminderToastWindow(channelId, channelName, program, startLocal, logoPath, isDue, null, null, false);
                try { if (owner != null) { win.Owner = owner; win.Topmost = true; } } catch { }
                ApplyKind(win, isDue ? ToastKind.ProgramStart : ToastKind.Appointment);
                win.Show();
                Logger.Info($"[App] 提醒 Toast 已显示: kind={(isDue ? "program_start" : "appointment")} channel_id={channelId} channel={channelName} program={program} start_local={startLocal:yyyy-MM-dd HH:mm} has_logo={!string.IsNullOrWhiteSpace(logoPath)} outcome=ok");
            });
        }
        public static void ShowPlayAppointment(string channelId, string channelName, string program, DateTime startLocal, string? logoPath, string? playMode = null, int? countdownSec = null)
        {
            Logger.Debug($"[App] 自动播放 Toast 已排队: kind=autoplay channel_id={channelId} channel={channelName} program={program} play_mode={playMode ?? "default"} countdown_sec={countdownSec}");
            System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
            {
                var owner = Helpers.OwnerWindowResolver.MainWindow as System.Windows.Window;
                var win = new ReminderToastWindow(channelId, channelName, program, startLocal, logoPath, true, null, null, true, playMode ?? "default", countdownSec, ReminderToastTaskKind.Autoplay);
                try { if (owner != null) { win.Owner = owner; win.Topmost = true; } } catch { }
                // Playback countdowns must stay visible until the countdown expires. Applying the
                // informational ProgramStart auto-hide here used to close the toast before autoplay.
                win.SetSound("program_start");
                try { win.EnableCountdownAutoplay(); } catch { }
                win.Show();
                Logger.Info($"[App] 自动播放 Toast 已显示: kind=autoplay channel_id={channelId} channel={channelName} program={program} play_mode={playMode ?? "default"} countdown_sec={countdownSec} outcome=ok");
            });
        }
        public static void ShowRecordingAppointment(string channelId, string channelName, string program, DateTime startLocal, string? logoPath, string recordType, string? playMode = null, int? countdownSec = null)
        {
            Logger.Debug($"[App] 预约录制 Toast 已排队: record_type={recordType} channel_id={channelId} channel={channelName} program={program} play_mode={playMode ?? "default"} countdown_sec={countdownSec}");
            System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
            {
                var owner = Helpers.OwnerWindowResolver.MainWindow as System.Windows.Window;
                var taskKind = ResolveRecordingToastTaskKind(recordType);
                var isRecordTask = taskKind != ReminderToastTaskKind.Notice;
                var win = new ReminderToastWindow(channelId, channelName, program, startLocal, logoPath, isRecordTask, null, null, true, playMode ?? "default", countdownSec, taskKind);
                try { if (owner != null) { win.Owner = owner; win.Topmost = true; } } catch { }
                ApplyKind(win, isRecordTask ? ToastKind.RecordStart : ToastKind.ProgramStart, null);
                if (isRecordTask) { try { win.EnableAutoPlayManualClose(); } catch { } }
                win.Show();
                Logger.Info($"[App] 预约录制 Toast 已显示: record_type={recordType} task_kind={taskKind} is_record_task={isRecordTask} channel_id={channelId} channel={channelName} program={program} play_mode={playMode ?? "default"} countdown_sec={countdownSec} outcome=ok");
            });
        }
        internal static ReminderToastTaskKind ResolveRecordingToastTaskKind(string? recordType)
        {
            return recordType?.Trim().ToLowerInvariant() switch
            {
                "front" => ReminderToastTaskKind.RecordFront,
                "back" => ReminderToastTaskKind.RecordBack,
                _ => ReminderToastTaskKind.Notice
            };
        }
        public static void ShowRecordingCompletion(string channelId, string channelName, string? program, string? logoPath, string recordType, string? filePath, string? sizeLabel)
        {
            Logger.Debug($"[App] 录制完成 Toast 已排队: record_type={recordType} channel_id={channelId} channel={channelName} program={program} file={filePath} size={sizeLabel}");
            System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
            {
                var owner = Helpers.OwnerWindowResolver.MainWindow as System.Windows.Window;
                bool isRecordBack = string.Equals(recordType, "back", StringComparison.OrdinalIgnoreCase);
                var statusText = isRecordBack
                    ? LibmpvIptvClient.Helpers.ResxLocalizer.Get("Recording_BackStopped", "后台录制已停止")
                    : LibmpvIptvClient.Helpers.ResxLocalizer.Get("Recording_FrontStopped", "前台录制已停止");
                var win = new ReminderToastWindow(channelId, channelName, program ?? "", DateTime.Now, logoPath, false, null, statusText, false);
                try { if (owner != null) { win.Owner = owner; win.Topmost = true; } } catch { }
                ApplyKind(win, ToastKind.RecordStop, null);
                win.SetCompletionMode(statusText, filePath, sizeLabel, !string.IsNullOrEmpty(filePath));
                win.Show();
                Logger.Info($"[App] 录制完成 Toast 已显示: record_type={recordType} channel_id={channelId} channel={channelName} program={program} file={filePath} size={sizeLabel} outcome=ok");
            });
        }
        public static void ShowSimple(ToastKind kind, string title, string? subtitle = null, string? logoPath = null, int? autoHideMs = null)
        {
            Logger.Debug($"[App] 通用 Toast 已排队: kind={kind} title={title} subtitle={subtitle} has_logo={!string.IsNullOrWhiteSpace(logoPath)} auto_hide_ms={autoHideMs}");
            System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
            {
                var now = DateTime.Now;
                string status = kind switch
                {
                    ToastKind.RecordStart => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Record_Start", "录播开始"),
                    ToastKind.RecordStop => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Record_Stop", "录播已停止"),
                    ToastKind.UploadSuccess => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Upload_Success", "上传成功"),
                    ToastKind.DownloadSuccess => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Download_Success", "下载成功"),
                    ToastKind.DeleteLocal => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Delete_Local", "本地删除"),
                    ToastKind.DeleteRemote => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Delete_Remote", "网络删除"),
                    ToastKind.DeleteBoth => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Delete_Both", "全部删除"),
                    ToastKind.UploadQueued => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Upload_Queued", "已加入上传"),
                    ToastKind.Error => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Operation_Failed", "操作失败"),
                    ToastKind.UploadFailed => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Upload_Failed", "上传失败"),
                    ToastKind.DownloadFailed => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Download_Failed", "下载失败"),
                    ToastKind.DeleteFailed => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Delete_Failed", "删除失败"),
                    ToastKind.MetadataFailed => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Metadata_Save_Failed", "录制信息保存失败"),
                    ToastKind.ProgramStart => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Reminder_Status_Start", "节目开播"),
                    ToastKind.Info => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Msg_Info", "提示"),
                    _ => LibmpvIptvClient.Helpers.ResxLocalizer.Get("Reminder_Status_Booked", "预约成功")
                };
                var win = new ReminderToastWindow("", title ?? "SrcBox", subtitle ?? "", now, logoPath, false, null, status, false);
                ApplyKind(win, kind, autoHideMs);
                win.Show();
                Logger.Info($"[App] 通用 Toast 已显示: kind={kind} title={title} subtitle={subtitle} status={status} auto_hide_ms={autoHideMs} outcome=ok");
            });
        }
        static void ApplyKind(ReminderToastWindow w, ToastKind kind, int? autoHideMs = null)
        {
            try
            {
                switch (kind)
                {
                    case ToastKind.Appointment:
                        w.SetAutoHide((autoHideMs ?? 3000));
                        w.SetSound("appointment");
                        break;
                    case ToastKind.ProgramStart:
                        w.SetAutoHide((autoHideMs ?? 10000));
                        w.SetSound("program_start");
                        break;
                    case ToastKind.RecordStart:
                        w.SetAutoHide((autoHideMs ?? 3000));
                        w.SetSound("record_start");
                        break;
                    case ToastKind.RecordStop:
                        w.SetAutoHide((autoHideMs ?? 3000));
                        w.SetSound("record_stop");
                        break;
                    case ToastKind.UploadSuccess:
                        w.SetAutoHide((autoHideMs ?? 10000));
                        w.SetSound("upload_done");
                        break;
                    case ToastKind.DownloadSuccess:
                        w.SetAutoHide((autoHideMs ?? 10000));
                        w.SetSound("download_done");
                        break;
                    case ToastKind.DeleteLocal:
                    case ToastKind.DeleteRemote:
                    case ToastKind.DeleteBoth:
                        w.SetAutoHide((autoHideMs ?? 3000));
                        w.SetSound("record_stop");
                        break;
                    case ToastKind.UploadQueued:
                        w.SetAutoHide((autoHideMs ?? 3000));
                        w.SetSound("upload_queued");
                        break;
                    case ToastKind.Error:
                    case ToastKind.UploadFailed:
                    case ToastKind.DownloadFailed:
                    case ToastKind.DeleteFailed:
                    case ToastKind.MetadataFailed:
                        w.SetAutoHide((autoHideMs ?? 8000));
                        break;
                    case ToastKind.Info:
                        w.SetAutoHide((autoHideMs ?? 3000));
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Debug($"[App] 应用 Toast 显示类型失败，沿用默认行为: kind={kind} reason={ex.Message} outcome=fallback");
            }
        }
    }
}
