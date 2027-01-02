using System;
using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient
{
    public partial class AddM3uWindow : Window
    {
        public string SourceName { get; private set; } = "";
        public string SourceUrl { get; private set; } = "";
        /// <summary>EPG url bound to this playlist (empty = use the global EPG list).</summary>
        public string SourceEpgUrl { get; private set; } = "";

        public AddM3uWindow()
        {
            InitializeComponent();
        }

        public void HideNameField()
        {
            Logger.Debug("[Playlist] 添加源对话框隐藏名称字段 mode=url-only");
            LblName.Visibility = Visibility.Collapsed;
            TxtName.Visibility = Visibility.Collapsed;
            // Adjust row height if needed, but collapsed should work
            // The new grid structure is inside Border -> Grid -> Grid (row 1)
            var contentGrid = (System.Windows.Controls.Grid)((System.Windows.Controls.Grid)((System.Windows.Controls.Border)Content).Child).Children[1];
            contentGrid.RowDefinitions[0].Height = new GridLength(0);
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            SourceName = TxtName.Text.Trim();
            SourceUrl = TxtUrl.Text.Trim();
            SourceEpgUrl = TxtEpgUrl.Text.Trim();

            if (TxtName.Visibility == Visibility.Visible && string.IsNullOrEmpty(SourceName))
            {
                Logger.Warn("[Playlist] 添加源校验失败 field=name reason=empty");
                System.Windows.MessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Prompt_InputName", "请输入名称"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrEmpty(SourceUrl))
            {
                Logger.Warn("[Playlist] 添加源校验失败 field=url reason=empty");
                System.Windows.MessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Prompt_InputUrl", "请输入地址"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Logger.Debug($"[Playlist] 添加源对话框确认 name='{SourceName}' url={SourceUrl} epg={(string.IsNullOrEmpty(SourceEpgUrl) ? "none" : SourceEpgUrl)} action=confirm");
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Logger.Debug("[Playlist] 添加源对话框取消 action=cancel");
            DialogResult = false;
            Close();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                if (ResizeMode == ResizeMode.CanResize || ResizeMode == ResizeMode.CanResizeWithGrip)
                {
                    WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                }
            }
            else
            {
                DragMove();
            }
        }

        private void BtnCloseTitle_Click(object sender, RoutedEventArgs e)
        {
            Logger.Debug("[Playlist] 添加源对话框关闭 action=close");
            Close();
        }
    }
}
