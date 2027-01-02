using System;
using System.Globalization;
using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient
{
    public partial class ReminderDialog : Window
    {
        public string Action { get; private set; } = "notify";
        public int PreAlertSeconds { get; private set; } = 60;
        public string PlayMode { get; private set; } = "default";
        public string? RecordMode { get; private set; }
        public int? RecordDurationMin { get; private set; }
        private readonly string _channel;
        private readonly string _programTitle;
        private readonly DateTime _startLocal;
        private readonly DateTime _endLocal;

        public ReminderDialog(string channel, string title, DateTime startLocal)
            : this(channel, title, startLocal, startLocal.AddHours(1))
        {
        }

        public ReminderDialog(string channel, string title, DateTime startLocal, DateTime endLocal,
            int preAlertSeconds = 60, string action = "notify", string playMode = "default",
            string? recordMode = null, int? recordDurationMin = null)
        {
            InitializeComponent();
            _channel = channel ?? "";
            _programTitle = title ?? "";
            _startLocal = startLocal;
            _endLocal = endLocal > startLocal ? endLocal : startLocal.AddHours(1);
            PreAlertSeconds = Math.Max(0, preAlertSeconds);
            Action = string.IsNullOrWhiteSpace(action) ? "notify" : action;
            PlayMode = string.IsNullOrWhiteSpace(playMode) ? "default" : playMode;
            RecordMode = recordMode;
            RecordDurationMin = recordDurationMin;

            TxtTitle.Text = _channel + " - " + _programTitle;
            TxtTime.Text = _startLocal.ToString("yyyy-MM-dd HH:mm") + " - " + _endLocal.ToString("HH:mm");
            TbPreAlert.Text = PreAlertSeconds.ToString(CultureInfo.InvariantCulture);
            try { Logger.Debug($"[Reminder] 预约编辑对话框打开 ch={_channel} program={_programTitle} start={_startLocal:yyyy-MM-dd HH:mm:ss} end={_endLocal:yyyy-MM-dd HH:mm:ss} preAlertSeconds={PreAlertSeconds} action={Action} playMode={PlayMode} recordMode={RecordMode ?? ""} recordDurationMin={RecordDurationMin}"); } catch { }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try { Helpers.ThemeHelper.ApplyTitleBarByTheme(this); } catch { }
        }

        private void ReadPreAlert()
        {
            if (int.TryParse(TbPreAlert.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                PreAlertSeconds = Math.Max(0, value);
        }

        private void BtnNotify_Click(object sender, RoutedEventArgs e)
        {
            ReadPreAlert();
            Action = "notify";
            PlayMode = "default";
            RecordMode = null;
            RecordDurationMin = null;
            try { Logger.Info($"[Reminder] 预约方式选择 ch={_channel} program={_programTitle} action=notify preAlertSeconds={PreAlertSeconds}"); } catch { }
            DialogResult = true;
        }

        private void BtnAutoplay_Click(object sender, RoutedEventArgs e)
        {
            ReadPreAlert();
            var dlg = new AutoPlayModeDialog(PlayMode) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Topmost = Topmost };
            if (dlg.ShowDialog() == true)
            {
                Action = "play";
                PlayMode = dlg.Mode;
                RecordMode = null;
                RecordDurationMin = null;
                try { Logger.Info($"[Reminder] 预约方式选择 ch={_channel} program={_programTitle} action=play playMode={PlayMode} preAlertSeconds={PreAlertSeconds} start={_startLocal:yyyy-MM-dd HH:mm:ss}"); } catch { }
                DialogResult = true;
            }
            else
            {
                try { Logger.Debug($"[Reminder] 用户取消选择自动播放方式 ch={_channel}"); } catch { }
            }
        }

        private void BtnRecord_Click(object sender, RoutedEventArgs e)
        {
            ReadPreAlert();
            var initialMode = !string.IsNullOrWhiteSpace(RecordMode)
                ? RecordMode
                : Action == "record_back" ? "back" : "front";
            var dlg = new RecordModeDialog(_channel, _programTitle, _startLocal, _endLocal, initialMode, RecordDurationMin)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Topmost = Topmost
            };
            if (dlg.ShowDialog() == true)
            {
                RecordMode = dlg.RecordingType;
                Action = dlg.RecordingType == "back" ? "record_back" : "record_front";
                RecordDurationMin = dlg.UseCustomDuration ? dlg.CustomDurationMin : null;
                PlayMode = "default";
                try { Logger.Info($"[Reminder] 预约方式选择 ch={_channel} program={_programTitle} action={Action} recordMode={RecordMode ?? ""} customDuration={dlg.UseCustomDuration} durationMin={RecordDurationMin} preAlertSeconds={PreAlertSeconds} start={_startLocal:yyyy-MM-dd HH:mm:ss} end={_endLocal:yyyy-MM-dd HH:mm:ss}"); } catch { }
                DialogResult = true;
            }
            else
            {
                try { Logger.Debug($"[Reminder] 用户取消选择录制方式 ch={_channel}"); } catch { }
            }
        }
    }
}
