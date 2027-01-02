using System;
using System.Windows;
using System.Windows.Controls;
using UserControl = System.Windows.Controls.UserControl;

namespace LibmpvIptvClient.Controls
{
    public partial class TimeshiftDrawer : UserControl
    {
        private TimeshiftConfig _config;
        private bool _suppressPresetChange;

        public TimeshiftDrawer()
        {
            InitializeComponent();
            CatchupFormatPresetUi.Fill(CbPreset);
        }

        public void Load(TimeshiftConfig config)
        {
            _config = config;
            _suppressPresetChange = true;
            try
            {
                CbEnabled.IsChecked = config.Enabled;
                TbUrlFormat.Text = config.UrlFormat;
                SldDuration.Value = Math.Max(1, Math.Min(168, config.DurationHours));
                CatchupFormatPresetUi.SelectMatching(CbPreset, config.UrlFormat);
            }
            finally { _suppressPresetChange = false; }
            LibmpvIptvClient.Diagnostics.Logger.Debug(
                $"[Timeshift] 载入时移设置 enabled={config.Enabled} urlFormat={config.UrlFormat} durationHours={config.DurationHours}");
        }

        private void Preset_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPresetChange) return;
            if (CatchupFormatPresetUi.TemplateOf(CbPreset) is string template) TbUrlFormat.Text = template;
        }

        public void Save(TimeshiftConfig config)
        {
            config.Enabled = CbEnabled.IsChecked == true;
            config.UrlFormat = TbUrlFormat.Text;
            config.DurationHours = (int)SldDuration.Value;
            LibmpvIptvClient.Diagnostics.Logger.Info(
                $"[Timeshift] 保存时移设置 enabled={config.Enabled} urlFormat={config.UrlFormat} durationHours={config.DurationHours}");
        }

        public bool HasChanges(TimeshiftConfig original)
        {
            if (original.Enabled != (CbEnabled.IsChecked == true)) return true;
            if (original.UrlFormat != TbUrlFormat.Text) return true;
            if (original.DurationHours != (int)SldDuration.Value) return true;
            return false;
        }

        private void Hyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = e.Uri.AbsoluteUri,
                    UseShellExecute = true
                });
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Timeshift] 打开时移帮助链接 url={e.Uri.AbsoluteUri}");
                e.Handled = true;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Timeshift] 打开时移帮助链接失败 url={e.Uri.AbsoluteUri} error={ex.GetType().Name} message={ex.Message}");
            }
        }
    }
}
