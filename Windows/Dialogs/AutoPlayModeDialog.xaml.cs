using System.Windows;
using System.Windows.Controls;

namespace LibmpvIptvClient
{
    public partial class AutoPlayModeDialog : Window
    {
        public string Mode { get; private set; } = "default";

        public AutoPlayModeDialog(string mode = "default")
        {
            InitializeComponent();
            Mode = Normalize(mode);
            SelectMode(Mode);
            Loaded += (s, e) => { try { Helpers.ThemeHelper.ApplyTitleBarByTheme(this); } catch { } };
        }

        private static string Normalize(string? mode)
        {
            return mode is "window" or "fullscreen" ? mode : "default";
        }

        private void SelectMode(string mode)
        {
            BtnDefault.Style = (Style)FindResource(mode == "default" ? "UiPrimaryButton" : "UiSecondaryButton");
            BtnWindow.Style = (Style)FindResource(mode == "window" ? "UiPrimaryButton" : "UiSecondaryButton");
            BtnFullscreen.Style = (Style)FindResource(mode == "fullscreen" ? "UiPrimaryButton" : "UiSecondaryButton");
        }

        private void Finish(string mode)
        {
            Mode = mode;
            DialogResult = true;
        }

        void BtnDefault_Click(object sender, RoutedEventArgs e) => Finish("default");
        void BtnWindow_Click(object sender, RoutedEventArgs e) => Finish("window");
        void BtnFullscreen_Click(object sender, RoutedEventArgs e) => Finish("fullscreen");
    }
}
