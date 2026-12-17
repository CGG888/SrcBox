using System.Windows;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        private bool _gatewayDiscoveryOpen;

        private void BtnGatewayDiscovery_Click(object sender, RoutedEventArgs e)
        {
            if (_gatewayDiscoveryOpen) return;
            _gatewayDiscoveryOpen = true;
            try
            {
                var window = new GatewayDiscoveryWindow(_shell) { Owner = this };
                window.ShowDialog();
            }
            finally
            {
                _gatewayDiscoveryOpen = false;
            }
        }
    }
}
