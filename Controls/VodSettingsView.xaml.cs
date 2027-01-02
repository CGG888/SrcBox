using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Vod;
using UserControl = System.Windows.Controls.UserControl;

namespace LibmpvIptvClient.Controls
{
    /// <summary>
    /// 点播 (VOD) settings tab. The view model keeps a detached copy of the site list; the settings
    /// window pulls it back through <see cref="BuildSaveConfig"/> only when the user saves.
    /// </summary>
    public partial class VodSettingsView : UserControl
    {
        private readonly SettingsVodViewModel _viewModel = new SettingsVodViewModel();

        public VodSettingsView()
        {
            InitializeComponent();
            DataContext = _viewModel;
        }

        public SettingsVodViewModel ViewModel => _viewModel;

        public void LoadSettings(VodSettings? settings) => _viewModel.LoadFrom(settings);

        public VodSettings BuildSaveConfig() => _viewModel.BuildSaveConfig();

        /// <summary>Returns a validation error for the current draft, or null when it can be saved.</summary>
        public string? ValidateSettings() => _viewModel.Validate();

        private static VodSiteRow? ResolveRow(object sender) =>
            (sender as FrameworkElement)?.DataContext as VodSiteRow;

        private void OnAddClick(object sender, RoutedEventArgs e)
        {
            _viewModel.AddSite();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 设置添加采集站 count={_viewModel.Sites.Count}");
        }

        private void OnRemoveClick(object sender, RoutedEventArgs e)
        {
            var row = ResolveRow(sender);
            if (row != null)
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 设置移除采集站 site={row.Name} siteId={row.Id} api={row.Api} count={_viewModel.Sites.Count}");
            _viewModel.RemoveSite(row);
        }

        private void OnMoveUpClick(object sender, RoutedEventArgs e)
        {
            var row = ResolveRow(sender);
            if (row != null)
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 设置上移采集站 site={row.Name} siteId={row.Id}");
            _viewModel.MoveSite(row, -1);
        }

        private void OnMoveDownClick(object sender, RoutedEventArgs e)
        {
            var row = ResolveRow(sender);
            if (row != null)
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 设置下移采集站 site={row.Name} siteId={row.Id}");
            _viewModel.MoveSite(row, 1);
        }

        private async void OnTestClick(object sender, RoutedEventArgs e)
        {
            var row = ResolveRow(sender);
            if (row != null)
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 设置测试采集站 site={row.Name} siteId={row.Id} api={row.Api}");
            await _viewModel.TestSiteAsync(row);
            if (row != null)
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 站点测试完成 site={row.Name} siteId={row.Id} status={_viewModel.StatusText}");
        }

        private void OnPrimaryChecked(object sender, RoutedEventArgs e)
        {
            if (ResolveRow(sender) is { } row)
            {
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 设置主采集站 site={row.Name} siteId={row.Id}");
                _viewModel.SetPrimary(row);
            }
        }

        private void OnAdultFilterClick(object sender, RoutedEventArgs e)
        {
            if (AdultFilterCheck.IsChecked == true)
            {
                if (_viewModel.AdultFilterEnabled) return;
                var dialog = new VodAdultPasswordDialog(VodAdultPasswordDialog.PasswordAction.Enable,
                    (_, password, confirmation) => _viewModel.TryEnableAdultFilter(password, confirmation, out var error) ? null : error
                        ?? Localizer.S("Vod_Settings_ErrAdultPasswordRule", "密码不符合要求")) { Owner = Window.GetWindow(this) };
                var result = dialog.ShowDialog();
                if (result != true)
                {
                    AdultFilterCheck.IsChecked = false;
                    LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 启用成人保护已取消");
                }
                else
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 启用成人保护已确认");
                }
            }
            else
            {
                if (!_viewModel.AdultFilterEnabled) return;
                var dialog = new VodAdultPasswordDialog(VodAdultPasswordDialog.PasswordAction.Disable,
                    (password, _, _) => _viewModel.TryDisableAdultFilter(password, out var error) ? null : error
                        ?? Localizer.S("Vod_Settings_ErrAdultPasswordWrong", "当前密码不正确")) { Owner = Window.GetWindow(this) };
                var result = dialog.ShowDialog();
                if (result != true)
                {
                    AdultFilterCheck.IsChecked = true;
                    LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 关闭成人保护已取消");
                }
                else
                {
                    LibmpvIptvClient.Diagnostics.Logger.Info("[Vod] 关闭成人保护已确认");
                }
            }
            AdultFilterCheck.IsChecked = _viewModel.AdultFilterEnabled;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 成人保护状态已更新 enabled={_viewModel.AdultFilterEnabled}");
        }

        private void OnAdultPasswordClick(object sender, RoutedEventArgs e)
        {
            if (!_viewModel.AdultFilterConfigured) return;
            var dialog = new VodAdultPasswordDialog(VodAdultPasswordDialog.PasswordAction.Change,
                (current, next, confirmation) => _viewModel.TryChangeAdultPassword(current, next, confirmation, out var error) ? null : error
                    ?? Localizer.S("Vod_Settings_ErrAdultPasswordWrong", "当前密码不正确")) { Owner = Window.GetWindow(this) };
            var result = dialog.ShowDialog();
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 修改成人保护密码{(result == true ? "已确认" : "已取消")}");
        }
    }
}
