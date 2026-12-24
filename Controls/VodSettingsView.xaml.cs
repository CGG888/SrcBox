using System.Diagnostics;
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

        private void OnAddClick(object sender, RoutedEventArgs e) => _viewModel.AddSite();

        private void OnRemoveClick(object sender, RoutedEventArgs e) => _viewModel.RemoveSite(ResolveRow(sender));

        private void OnMoveUpClick(object sender, RoutedEventArgs e) => _viewModel.MoveSite(ResolveRow(sender), -1);

        private void OnMoveDownClick(object sender, RoutedEventArgs e) => _viewModel.MoveSite(ResolveRow(sender), 1);

        // Opens the public list of parse interfaces referenced by the hint, so users can copy one.
        private void OnOpenParseInterfaceListClick(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://www.yszzq.com/ziyuan/jiexi/",
                    UseShellExecute = true
                });
            }
            catch (System.Exception ex)
            {
                Diagnostics.Logger.Warn($"[VodParse] open parse interface list failed: {ex.Message}");
            }
        }

        private async void OnTestClick(object sender, RoutedEventArgs e) => await _viewModel.TestSiteAsync(ResolveRow(sender));

        private void OnPrimaryChecked(object sender, RoutedEventArgs e)
        {
            if (ResolveRow(sender) is { } row) _viewModel.SetPrimary(row);
        }

        private void OnAdultFilterClick(object sender, RoutedEventArgs e)
        {
            if (AdultFilterCheck.IsChecked == true)
            {
                if (_viewModel.AdultFilterEnabled) return;
                var dialog = new VodAdultPasswordDialog(VodAdultPasswordDialog.PasswordAction.Enable,
                    (_, password, confirmation) => _viewModel.TryEnableAdultFilter(password, confirmation, out var error) ? null : error
                        ?? Localizer.S("Vod_Settings_ErrAdultPasswordRule", "密码不符合要求")) { Owner = Window.GetWindow(this) };
                if (dialog.ShowDialog() != true) AdultFilterCheck.IsChecked = false;
            }
            else
            {
                if (!_viewModel.AdultFilterEnabled) return;
                var dialog = new VodAdultPasswordDialog(VodAdultPasswordDialog.PasswordAction.Disable,
                    (password, _, _) => _viewModel.TryDisableAdultFilter(password, out var error) ? null : error
                        ?? Localizer.S("Vod_Settings_ErrAdultPasswordWrong", "当前密码不正确")) { Owner = Window.GetWindow(this) };
                if (dialog.ShowDialog() != true) AdultFilterCheck.IsChecked = true;
            }
            AdultFilterCheck.IsChecked = _viewModel.AdultFilterEnabled;
        }

        private void OnAdultPasswordClick(object sender, RoutedEventArgs e)
        {
            if (!_viewModel.AdultFilterConfigured) return;
            var dialog = new VodAdultPasswordDialog(VodAdultPasswordDialog.PasswordAction.Change,
                (current, next, confirmation) => _viewModel.TryChangeAdultPassword(current, next, confirmation, out var error) ? null : error
                    ?? Localizer.S("Vod_Settings_ErrAdultPasswordWrong", "当前密码不正确")) { Owner = Window.GetWindow(this) };
            dialog.ShowDialog();
        }
    }
}
