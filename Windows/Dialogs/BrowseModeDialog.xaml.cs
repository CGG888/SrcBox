using System.Windows;
using System.Windows.Input;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient
{
    /// <summary>Asks for the browse grid size before entering the in-player rotation.</summary>
    public partial class BrowseModeDialog : Window
    {
        public int SelectedGridSize { get; private set; }

        public BrowseModeDialog()
        {
            InitializeComponent();
            string S(string key, string fallback) => Localizer.S(key, fallback);
            Title = S("Browse_DialogTitle", "浏览频道");
            TxtDialogTitle.Text = Title;
            TxtDialogSubtitle.Text = S("Browse_DialogSubtitle", "选择宫格布局，从第 1 个频道开始依次预览");
            TxtSixTitle.Text = S("Browse_SixTitle", "六宫格");
            TxtSixDesc.Text = S("Browse_SixDesc", "2 行 × 3 列，每个画面更大");
            TxtNineTitle.Text = S("Browse_NineTitle", "九宫格");
            TxtNineDesc.Text = S("Browse_NineDesc", "3 行 × 3 列，一次看更多");
            BtnCancel.Content = S("Browse_Cancel", "取消");
            Loaded += (_, _) =>
            {
                try { ThemeHelper.ApplyTitleBarByTheme(this); } catch { }
                try { BtnNine.Focus(); } catch { }
            };
        }

        private void BtnSix_Click(object sender, RoutedEventArgs e) => Choose(6);
        private void BtnNine_Click(object sender, RoutedEventArgs e) => Choose(9);
        private void BtnCancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; }
        private void Choose(int size)
        {
            SelectedGridSize = size;
            DialogResult = true;
        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
            }
        }

        private void DialogCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.Button)
            {
                try { DragMove(); } catch { }
            }
        }
    }
}
