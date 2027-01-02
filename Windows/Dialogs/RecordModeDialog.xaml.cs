using System.Globalization;
using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient
{
    public partial class RecordModeDialog : Window
    {
        public string RecordingType { get; private set; } = "front";
        public bool UseCustomDuration { get; private set; }
        public int CustomDurationMin { get; private set; } = 60;
        private readonly string _channel = "";
        private readonly string _title = "";

        public RecordModeDialog(string channel, string title, DateTime startLocal, DateTime endLocal,
            string? recordingType = null, int? durationMin = null)
        {
            InitializeComponent();
            _channel = channel ?? "";
            _title = title ?? "";
            TxtTitle.Text = channel + " - " + title;
            TxtTime.Text = $"{startLocal:yyyy-MM-dd HH:mm} - {endLocal:HH:mm}";

            var isBack = string.Equals(recordingType, "back", System.StringComparison.OrdinalIgnoreCase);
            RbFront.IsChecked = !isBack;
            RbBack.IsChecked = isBack;
            var availableDuration = Math.Max(1, (int)(endLocal - startLocal).TotalMinutes);
            if (durationMin.HasValue && durationMin.Value > 0)
            {
                CbCustomDuration.IsChecked = true;
                CustomDurationMin = durationMin.Value;
                TbDuration.Text = durationMin.Value.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                TbDuration.Text = availableDuration.ToString(CultureInfo.InvariantCulture);
            }
            try { Logger.Debug($"[Recording] 录制方式对话框打开 ch={_channel} program={_title} start={startLocal:yyyy-MM-dd HH:mm:ss} end={endLocal:yyyy-MM-dd HH:mm:ss} recordingType={(isBack ? "back" : "front")} customDuration={UseCustomDuration} durationMin={durationMin}"); } catch { }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try { Helpers.ThemeHelper.ApplyTitleBarByTheme(this); } catch { }
        }

        void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            RecordingType = RbFront.IsChecked == true ? "front" : "back";
            UseCustomDuration = CbCustomDuration.IsChecked == true;

            if (UseCustomDuration && int.TryParse(TbDuration.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var duration))
            {
                CustomDurationMin = Math.Max(1, duration);
            }
            try { Logger.Info($"[Recording] 录制方式已确认 ch={_channel} program={_title} recordingType={RecordingType} customDuration={UseCustomDuration} durationMin={CustomDurationMin}"); } catch { }

            DialogResult = true;
            Close();
        }

        void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            try { Logger.Debug($"[Recording] 用户取消选择录制方式 ch={_channel} program={_title}"); } catch { }
            DialogResult = false;
            Close();
        }
    }
}
