using System;
using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient
{
    public partial class EditM3uWindow : Window
    {
        public string SourceName { get; private set; } = "";
        public string SourceUrl { get; private set; } = "";
        /// <summary>EPG url bound to this playlist (empty = use the global EPG list).</summary>
        public string SourceEpgUrl { get; private set; } = "";
        public bool IsDeleteRequested { get; private set; } = false;

        public EditM3uWindow(string name, string url, string? epgUrl = null)
        {
            InitializeComponent();
            TxtName.Text = name;
            TxtUrl.Text = url;
            TxtEpgUrl.Text = epgUrl ?? "";
            Logger.Debug($"[Playlist] 编辑源对话框打开 name='{name}' url={url} epg={(string.IsNullOrWhiteSpace(epgUrl) ? "none" : epgUrl)}");
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            SourceName = TxtName.Text.Trim();
            SourceUrl = TxtUrl.Text.Trim();
            SourceEpgUrl = TxtEpgUrl.Text.Trim();

            if (string.IsNullOrWhiteSpace(TxtName.Text))
            {
                Logger.Warn("[Playlist] 编辑源校验失败 field=name reason=empty");
                System.Windows.MessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Prompt_InputName", "请输入名称"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrWhiteSpace(TxtUrl.Text))
            {
                Logger.Warn("[Playlist] 编辑源校验失败 field=url reason=empty");
                System.Windows.MessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Prompt_InputUrl", "请输入地址"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Logger.Debug($"[Playlist] 编辑源对话框确认 name='{SourceName}' url={SourceUrl} epg={(string.IsNullOrEmpty(SourceEpgUrl) ? "none" : SourceEpgUrl)} action=edit");
            DialogResult = true;
            Close();
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (System.Windows.MessageBox.Show(this, LibmpvIptvClient.Helpers.ResxLocalizer.Get("Confirm_DeleteSource", "确定要删除这个源吗？"), LibmpvIptvClient.Helpers.ResxLocalizer.Get("Common_Tips", "提示"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                Logger.Debug($"[Playlist] 用户确认删除源 name='{TxtName.Text.Trim()}' url={TxtUrl.Text.Trim()} action=delete");
                IsDeleteRequested = true;
                DialogResult = true;
                Close();
            }
            else Logger.Debug("[Playlist] 用户取消删除源 action=delete-cancel");
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Logger.Debug("[Playlist] 编辑源对话框取消 action=cancel");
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
            Logger.Debug("[Playlist] 编辑源对话框关闭 action=close");
            Close();
        }
    }
}
