using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient
{
    public partial class UploadQueueWindow : Window
    {
        public UploadQueueWindow()
        {
            InitializeComponent();
            try { Logger.Debug("[WebDAV] 上传队列窗口已打开"); } catch { }
        }
        void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            try { DragMove(); } catch { }
        }
        void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            try { Logger.Debug("[WebDAV] 上传队列窗口已关闭"); } catch { }
            try { Close(); } catch { }
        }
    }
}
