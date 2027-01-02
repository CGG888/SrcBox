using System.Windows;
using System.Windows.Input;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Windows.Dialogs
{
    /// <summary>Detail dialog: sources, lines, episodes and the entry point of VOD playback.</summary>
    public partial class VodDetailWindow : Window
    {
        public VodDetailWindow(VodDetailViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = viewModel;
            InitializeComponent();
            // The custom title bar has to follow the app theme, like every other dialog.
            ThemeHelper.ApplyTitleBarByTheme(this);
            viewModel.PlayRequested += OnPlayRequested;
            PreviewKeyDown += OnPreviewKeyDown;
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 打开详情窗口 title={viewModel.Item.Title} site={viewModel.Item.SiteName} siteId={viewModel.Item.SiteId}");
        }

        public VodDetailViewModel ViewModel { get; }

        /// <summary>Set when the user confirmed a playback; the caller plays it after ShowDialog returns.</summary>
        public VodPlaybackRequest? Result { get; private set; }

        void OnPlayRequested(VodPlaybackRequest request)
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情窗口确认播放 title={request.Detail.Title} site={request.Source.SiteName} line={request.LineIndex + 1} episode={request.EpisodeIndex + 1} openInBrowser={request.OpenInBrowser}");
            Result = request;
            DialogResult = true;
        }

        void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情窗口关闭 title={ViewModel.Item.Title} reason=escape");
                DialogResult = false;
            }
        }

        void OnPlayClick(object sender, RoutedEventArgs e) => ViewModel.PlayCommand.Execute(null);

        void OnOpenBrowserClick(object sender, RoutedEventArgs e) => ViewModel.OpenInBrowserCommand.Execute(null);

        void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情窗口点击刷新 title={ViewModel.Item.Title}");
            ViewModel.RefreshCommand.Execute(null);
        }

        /// <summary>Single click on an episode starts playback immediately (no extra button press).</summary>
        void OnEpisodeClick(object sender, MouseButtonEventArgs e)
        {
            if (!(sender is System.Windows.Controls.ItemsControl list)) return;
            var source = e.OriginalSource as DependencyObject;
            if (!(System.Windows.Controls.ItemsControl.ContainerFromElement(list, source) is System.Windows.Controls.ListBoxItem row)) return;
            if (!(row.DataContext is VodDetailEpisode episode)) return;

            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情窗口单击剧集 title={ViewModel.Item.Title} episode={episode.Index + 1}");
            ViewModel.SelectedEpisode = episode;
            if (ViewModel.PlayCommand.CanExecute(null))
                ViewModel.PlayCommand.Execute(null);
            e.Handled = true;
        }

        void OnCloseClick(object sender, RoutedEventArgs e)
        {
            LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 详情窗口关闭 title={ViewModel.Item.Title} reason=close-button");
            DialogResult = false;
        }
    }
}
