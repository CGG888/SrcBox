using System.Windows;
using System.Windows.Input;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;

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
            viewModel.PlayRequested += OnPlayRequested;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        public VodDetailViewModel ViewModel { get; }

        /// <summary>Set when the user confirmed a playback; the caller plays it after ShowDialog returns.</summary>
        public VodPlaybackRequest? Result { get; private set; }

        void OnPlayRequested(VodPlaybackRequest request)
        {
            Result = request;
            DialogResult = true;
        }

        void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
            }
        }

        void OnPlayClick(object sender, RoutedEventArgs e) => ViewModel.PlayCommand.Execute(null);

        void OnOpenBrowserClick(object sender, RoutedEventArgs e) => ViewModel.OpenInBrowserCommand.Execute(null);

        void OnRefreshClick(object sender, RoutedEventArgs e) => ViewModel.RefreshCommand.Execute(null);

        void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
