using System.Windows;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        private bool _gatewayDiscoveryOpen;

        private void BtnGatewayDiscovery_Click(object sender, RoutedEventArgs e)
        {
            if (_gatewayDiscoveryOpen)
            {
                Logger.Debug("[Gateway] 发现窗口已打开，忽略重复打开请求");
                return;
            }
            _gatewayDiscoveryOpen = true;
            Logger.Info("[Gateway] 打开网关发现窗口 action=open");
            try
            {
                var window = new GatewayDiscoveryWindow(_shell) { Owner = this };
                window.ShowDialog();
            }
            finally
            {
                _gatewayDiscoveryOpen = false;
                Logger.Info("[Gateway] 网关发现窗口已关闭 action=closed");
            }
        }
    }
}
