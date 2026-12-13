using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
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

        private async void OnTestClick(object sender, RoutedEventArgs e) => await _viewModel.TestSiteAsync(ResolveRow(sender));

        private void OnPrimaryChecked(object sender, RoutedEventArgs e)
        {
            if (ResolveRow(sender) is { } row) _viewModel.SetPrimary(row);
        }
    }
}
