using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Linq;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient
{
    public enum ReminderToastTaskKind
    {
        Notice,
        Autoplay,
        RecordFront,
        RecordBack
    }

    public partial class ReminderToastWindow : Window
    {
        private readonly string _channelId;
        private readonly string _channelName;
        private readonly DispatcherTimer _autoClose = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _reposition = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private int _remainSec = 10;
        private readonly bool _isDue;
        private readonly Func<System.Windows.Rect>? _anchorProvider;
        private string? _soundKey;
        private bool _fadeClosing;
        private int _autoHideMs = -1;
            private bool _autoPlayOnCountdown = false;
            private bool _autoPlayed = false;
            private string? _playMode = "default";
            private readonly ReminderToastTaskKind _taskKind;
            private bool _isCompletionMode = false;
            private string? _completionFilePath;
            private string? _completionSizeLabel;
        public ReminderToastWindow(string channelId, string channelName, string program, DateTime startLocal, string? logoPath, bool isDue = false, Func<System.Windows.Rect>? anchorProvider = null, string? statusOverride = null, bool showCountdown = true, string? playMode = null, int? countdownSec = null, ReminderToastTaskKind taskKind = ReminderToastTaskKind.Notice)
        {
            InitializeComponent();
            _channelId = channelId ?? "";
            _channelName = channelName ?? "";
            _isDue = isDue;
            _anchorProvider = anchorProvider;
            _playMode = string.IsNullOrWhiteSpace(playMode) ? "default" : playMode;
            _taskKind = taskKind;
            if (countdownSec.HasValue) _remainSec = Math.Max(0, countdownSec.Value);
            TxtChannel.Text = channelName ?? "";
            TxtProgram.Text = program ?? "";
            TxtTime.Text = startLocal.ToString("yyyy-MM-dd HH:mm");
            try
            {
                var lblRemain = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Reminder_RemainFmt", "剩余 {0} 秒");
                TxtCountdown.Text = string.Format(lblRemain, _remainSec.ToString("00"));
                StatusResourceKey = ResolveStatusResourceKey(_taskKind, isDue);
                TxtStatus.Text = statusOverride ?? LibmpvIptvClient.Helpers.ResxLocalizer.Get(
                    StatusResourceKey, ResolveStatusFallback(_taskKind, isDue));
                var lblPlayNow = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_PlayNow", "立即播放");
                var lblDismiss = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Close", "关闭");
                try { BtnPlay.Content = lblPlayNow; } catch { }
                try { BtnDismiss.Content = lblDismiss; } catch { }
                if (!showCountdown) { try { TxtCountdown.Visibility = Visibility.Collapsed; } catch { } }
            }
            catch
            {
                TxtCountdown.Text = $"剩余 {_remainSec:00} 秒";
                StatusResourceKey = ResolveStatusResourceKey(_taskKind, isDue);
                TxtStatus.Text = statusOverride ?? ResolveStatusFallback(_taskKind, isDue);
            }
            // The action button jumps to live playback, so recording toasts must never show it.
            try { BtnPlay.Visibility = isDue && _taskKind == ReminderToastTaskKind.Notice ? Visibility.Visible : Visibility.Collapsed; } catch { }
            try
            {
                if (!string.IsNullOrWhiteSpace(logoPath) && File.Exists(logoPath))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(logoPath, UriKind.Absolute);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    bmp.Freeze();
                    ImgLogo.Source = bmp;
                }
            }
            catch { }
            Loaded += (s, e) =>
            {
                try
                {
                    CenterToAnchor();
                    // Sound immediately on render
                    if (!string.IsNullOrWhiteSpace(_soundKey))
                    {
                        try { LibmpvIptvClient.Services.AudioManager.Instance.Play(_soundKey!); } catch { }
                    }
                    _autoClose.Tick += (s2, e2) =>
                    {
                        try
                        {
                            if (_autoHideMs > 0)
                            {
                                _autoHideMs -= 1000;
                                if (_autoHideMs <= 0) { BeginFadeAndClose(); return; }
                            }
                            _remainSec = Math.Max(0, _remainSec - 1);
                            try
                            {
                                var lblRemain2 = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Reminder_RemainFmt", "剩余 {0} 秒");
                                TxtCountdown.Text = string.Format(lblRemain2, _remainSec.ToString("00"));
                            }
                            catch
                            {
                                TxtCountdown.Text = $"剩余 {_remainSec:00} 秒";
                            }
                                if (_remainSec <= 0 && _autoHideMs < 0)
                                {
                                    if (TryAutoPlayFromCountdown()) return;
                                    BeginFadeAndClose();
                                }
                        }
                        catch { }
                    };
                    if (!TryAutoPlayFromCountdown()) _autoClose.Start();
                    _reposition.Tick += (s3, e3) => { try { CenterToAnchor(); } catch { } };
                    _reposition.Start();
                    try { Logger.Debug($"[Reminder] 提醒弹窗已显示 taskKind={_taskKind} ch={_channelName} chId={_channelId} program={TxtProgram.Text} due={_isDue} countdownSec={_remainSec} playMode={_playMode ?? "default"} statusKey={StatusResourceKey ?? ""}"); } catch { }
                }
                catch { }
            };
        }
        internal ReminderToastTaskKind TaskKind => _taskKind;

        internal string? StatusResourceKey { get; private set; }

        internal static string ResolveStatusResourceKey(ReminderToastTaskKind taskKind, bool isDue)
        {
            if (!isDue) return "Reminder_Status_Booked";
            return taskKind switch
            {
                ReminderToastTaskKind.Autoplay => "Reminder_Autoplay",
                ReminderToastTaskKind.RecordFront => "Recording_StartFront",
                ReminderToastTaskKind.RecordBack => "Recording_StartBack",
                _ => "Reminder_Status_Start"
            };
        }

        private static string ResolveStatusFallback(ReminderToastTaskKind taskKind, bool isDue)
        {
            if (!isDue) return "预约成功";
            return taskKind switch
            {
                ReminderToastTaskKind.Autoplay => "自动播放",
                ReminderToastTaskKind.RecordFront => "开始前台录制",
                ReminderToastTaskKind.RecordBack => "开始后台录制",
                _ => "节目开播"
            };
        }

        public void SetSound(string key) { _soundKey = key; }

        public void SetCompletionMode(string statusText, string? filePath, string? sizeLabel, bool showPlayButton)
        {
            _isCompletionMode = true;
            _completionFilePath = filePath;
            _completionSizeLabel = sizeLabel;

            TxtStatus.Text = statusText;
            TxtCountdown.Visibility = Visibility.Collapsed;
            TxtTime.Text = sizeLabel ?? "";

            // Hide all buttons - just show status and auto-hide
            BtnPlay.Visibility = Visibility.Collapsed;
            BtnDismiss.Visibility = Visibility.Collapsed;

            // Auto hide after 5 seconds for completion mode
            _autoHideMs = 5000;
            _autoPlayOnCountdown = false;
            _autoClose.Stop();
            _reposition.Stop();
            try { Logger.Debug($"[Reminder] 提醒弹窗进入录制完成模式 ch={_channelName} status={statusText} file={filePath ?? ""} size={sizeLabel ?? ""} showPlayButton={showPlayButton}"); } catch { }
        }
        public void SetAutoHide(int milliseconds)
        {
            _autoHideMs = Math.Max(0, milliseconds);
            try { TxtCountdown.Visibility = Visibility.Collapsed; } catch { }
        }
            [DllImport("user32.dll")]
            private static extern bool SetForegroundWindow(IntPtr hWnd);
            [DllImport("user32.dll")]
            private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
            const int SW_RESTORE = 9;
            static void BringToFront(Window w)
            {
                try
                {
                    w.ShowInTaskbar = true;
                    w.Show();
                    if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        ShowWindow(hwnd, SW_RESTORE);
                        SetForegroundWindow(hwnd);
                    }
                    w.Topmost = true;
                    w.Topmost = false;
                    w.Activate();
                    w.Focus();
                }
                catch { }
            }
            static void ApplyPlayMode(MainWindow mw, string mode)
            {
                try
                {
                    if (string.Equals(mode, "window", StringComparison.OrdinalIgnoreCase)) mw.SetFullscreenMode(false);
                    else if (string.Equals(mode, "fullscreen", StringComparison.OrdinalIgnoreCase)) mw.SetFullscreenMode(true);
                }
                catch { }
            }
            /// <summary>
            /// Arms scheduled playback for the end of the visible countdown. The countdown owns
            /// dismissal here; informational toasts use EnableAutoPlayManualClose instead.
            /// </summary>
            public void EnableCountdownAutoplay()
            {
                if (_taskKind != ReminderToastTaskKind.Autoplay) return;
                _autoPlayOnCountdown = true;
                _autoPlayed = false;
                _autoHideMs = -1;
                try { BtnPlay.Visibility = Visibility.Collapsed; } catch { }
                try { BtnDismiss.Visibility = Visibility.Collapsed; } catch { }
                try { Logger.Debug($"[Reminder] 提醒弹窗已启用倒计时结束自动播放 ch={_channelName} program={TxtProgram.Text} countdownSec={_remainSec}"); } catch { }
            }

            /// <summary>Informational recording reminders still dismiss themselves after five seconds.</summary>
            public void EnableAutoPlayManualClose()
            {
                _autoPlayOnCountdown = false;
                _autoHideMs = 5000;
                try { BtnPlay.Visibility = Visibility.Collapsed; } catch { }
                try { BtnDismiss.Visibility = Visibility.Collapsed; } catch { }
                try { TxtCountdown.Visibility = Visibility.Collapsed; } catch { }
                try { Logger.Debug($"[Reminder] 提醒弹窗已启用自动关闭 ch={_channelName} program={TxtProgram.Text} autoHideMs=5000"); } catch { }
            }

            internal bool IsCountdownAutoplayArmed => _autoPlayOnCountdown && _autoHideMs < 0 && !_autoPlayed;

            internal bool IsAutoplayCompleted => _autoPlayed;

            internal int RemainingSeconds => _remainSec;

            bool TryAutoPlayFromCountdown()
            {
                if (!_autoPlayOnCountdown || _taskKind != ReminderToastTaskKind.Autoplay || _autoPlayed || _remainSec > 0) return false;
                _autoPlayed = true;
                try
                {
                    var mw = System.Windows.Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();
                    try { Logger.Info($"[Reminder] 提醒倒计时结束自动播放 ch={_channelName} chId={_channelId} program={TxtProgram.Text} playMode={_playMode ?? "default"} mainWindowFound={mw != null}"); } catch { }
                    try
                    {
                        if (mw != null)
                        {
                            BringToFront(mw);
                            ApplyPlayMode(mw, _playMode ?? "default");
                            mw.JumpToChannelByIdOrName(_channelId, _channelName);
                        }
                        else
                        {
                            try { Logger.Warn($"[Reminder] 自动播放失败：未找到主窗口 ch={_channelName} chId={_channelId}"); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        try { Logger.Warn($"[Reminder] 自动播放跳转频道失败 ch={_channelName} chId={_channelId} playMode={_playMode ?? "default"} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    }
                    var started = LibmpvIptvClient.Helpers.ResxLocalizer.Get("Reminder_Status_AutoPlayed", "已开始播放");
                    try { TxtStatus.Text = started; } catch { }
                    try { BtnPlay.IsEnabled = false; } catch { }
                }
                catch { }
                try { _autoClose.Stop(); } catch { }
                return true;
            }
        void BeginFadeAndClose()
        {
            if (_fadeClosing) return;
            _fadeClosing = true;
            try { Logger.Debug($"[Reminder] 提醒弹窗开始淡出关闭 ch={_channelName} program={TxtProgram.Text}"); } catch { }
            try
            {
                var ani = new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.0, new Duration(TimeSpan.FromMilliseconds(300)));
                ani.Completed += (s, e) => { try { Close(); } catch { } };
                this.BeginAnimation(Window.OpacityProperty, ani);
            }
            catch { Close(); }
        }
        void CenterToAnchor()
        {
            if (_anchorProvider != null)
            {
                var r = _anchorProvider();
                if (r.Width > 0 && r.Height > 0)
                {
                    Left = r.Left + (r.Width - Width) / 2;
                    Top = r.Top + (r.Height - Height) / 2;
                    return;
                }
            }
            // Default: bottom-right of workarea
            Left = SystemParameters.WorkArea.Right - Width - 16;
            Top = SystemParameters.WorkArea.Bottom - Height - 16;
        }
        void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isCompletionMode && !string.IsNullOrEmpty(_completionFilePath) && System.IO.File.Exists(_completionFilePath))
                {
                    // Play the recorded file
                    try
                    {
                        var psi = new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = _completionFilePath,
                            UseShellExecute = true
                        };
                        System.Diagnostics.Process.Start(psi);
                        try { Logger.Info($"[Reminder] 用户从完成提示打开录制文件 file={_completionFilePath}"); } catch { }
                    }
                    catch (Exception ex)
                    {
                        try { Logger.Warn($"[Reminder] 从完成提示打开录制文件失败 file={_completionFilePath} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    }
                }
                else
                {
                    // The button only starts live playback for an informational program reminder.
                    if (_taskKind != ReminderToastTaskKind.Notice || !_isDue) return;
                    var mw = System.Windows.Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();
                    try { Logger.Info($"[Reminder] 用户点击立即播放 ch={_channelName} chId={_channelId} program={TxtProgram.Text} playMode={_playMode ?? "default"} mainWindowFound={mw != null}"); } catch { }
                    try
                    {
                        if (mw != null)
                        {
                            BringToFront(mw);
                            ApplyPlayMode(mw, _playMode ?? "default");
                            mw.JumpToChannelByIdOrName(_channelId, _channelName);
                        }
                        else
                        {
                            try { Logger.Warn($"[Reminder] 立即播放失败：未找到主窗口 ch={_channelName} chId={_channelId}"); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        try { Logger.Warn($"[Reminder] 立即播放跳转频道失败 ch={_channelName} chId={_channelId} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    }
                }
            }
            catch { }
            Close();
        }
        void BtnDismiss_Click(object sender, RoutedEventArgs e)
        {
            try { Logger.Debug($"[Reminder] 用户关闭提醒弹窗 ch={_channelName} program={TxtProgram.Text}"); } catch { }
            Close();
        }
        protected override void OnClosed(EventArgs e)
        {
            try { _autoClose.Stop(); } catch { }
            try { _reposition.Stop(); } catch { }
            try { if (!string.IsNullOrWhiteSpace(_soundKey)) LibmpvIptvClient.Services.AudioManager.Instance.Stop(_soundKey!); } catch { }
            try { Logger.Debug($"[Reminder] 提醒弹窗已关闭 ch={_channelName} chId={_channelId} program={TxtProgram.Text} taskKind={_taskKind}"); } catch { }
            base.OnClosed(e);
        }
    }
}
