using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Update;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;

namespace LibmpvIptvClient
{
    /// <summary>
    /// The only update window. Every update interaction (check result, curated release highlights,
    /// download route, resumable download progress, install) happens here; no other update dialog or
    /// confirmation box exists. The view binds itself to <see cref="UpdateWindowViewModel"/> by code.
    /// </summary>
    public partial class UpdateDialog : Window
    {
        private readonly UpdateWindowViewModel _vm;
        private bool _syncRoute;
        private double _progressPercent;

        /// <summary>True when the user followed the "manage CDN routes" link; the coordinator then opens settings.</summary>
        public bool ManageRoutesRequested { get; private set; }

        /// <summary>True when the user explicitly chose "download in background": the transfer keeps running after close.</summary>
        public bool BackgroundRequested { get; private set; }

        /// <summary>True when the installer was launched and the application is about to shut down.</summary>
        public bool InstallRequested { get; private set; }

        public UpdateDialog(UpdateWindowViewModel viewModel)
        {
            InitializeComponent();
            _vm = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _vm.StateChanged += OnStateChanged;
            _vm.InstallRequested += OnInstallRequested;
            _vm.ManageRoutesRequested += OnManageRoutesRequested;
            Loaded += OnLoaded;
            Closing += OnClosing;
            Closed += OnClosed;
            SizeChanged += (_, __) => Recenter();
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                Logger.Info($"[Update] 更新对话框已加载: channel={UpdateChannelOptions.ToTag(_vm.Channel)} current={_vm.CurrentVersionText} outcome=start");
                Render();
                await _vm.InitializeAsync();
                Render();
                Logger.Info($"[Update] 更新对话框初始化完成: channel={UpdateChannelOptions.ToTag(_vm.Channel)} state={_vm.State} version={_vm.Release?.Version ?? "none"} outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Error($"[Update] 更新对话框初始化失败: channel={UpdateChannelOptions.ToTag(_vm.Channel)} reason={ex.Message} outcome=failed");
            }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            try { _vm.StateChanged -= OnStateChanged; } catch { }
            try { _vm.InstallRequested -= OnInstallRequested; } catch { }
            try { _vm.ManageRoutesRequested -= OnManageRoutesRequested; } catch { }
            Logger.Info($"[Update] 更新对话框已关闭: channel={UpdateChannelOptions.ToTag(_vm.Channel)} state={_vm.State} version={_vm.Release?.Version ?? "none"} outcome=closed");
        }

        private void OnStateChanged()
        {
            try
            {
                if (Dispatcher.CheckAccess()) Render();
                else Dispatcher.BeginInvoke(new Action(Render));
            }
            catch { }
        }

        private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            // Closing never asks for confirmation. A normal close (X / "later") stops a running transfer
            // and keeps its partial file so the next open (or the next launch) continues where it stopped.
            // Only the explicit "download in background" action keeps the transfer alive after close.
            Logger.Info($"[Update] 更新对话框正在关闭: channel={UpdateChannelOptions.ToTag(_vm.Channel)} state={_vm.State} outcome=closing");
            if (!BackgroundRequested) _vm.OnWindowClosing();
        }

        private void OnInstallRequested()
        {
            InstallRequested = true;
            void CloseAndShutdown()
            {
                Logger.Info($"[Update] 安装已启动，关闭更新窗口并退出应用: version={_vm.Release?.Version} outcome=ok");
                try { Close(); } catch { }
                try { System.Windows.Application.Current?.Shutdown(); } catch { }
            }

            if (Dispatcher.CheckAccess()) CloseAndShutdown();
            else Dispatcher.BeginInvoke(new Action(CloseAndShutdown));
        }

        private void OnManageRoutesRequested()
        {
            ManageRoutesRequested = true;
            Logger.Info($"[Update] 用户从更新窗口请求管理下载线路: version={_vm.Release?.Version} outcome=ok");
            try { Close(); } catch { }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Logger.Info($"[Update] 用户点击关闭更新窗口: state={_vm.State} version={_vm.Release?.Version} outcome=close");
            Close();
        }

        private void BtnViewNotes_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var url = _vm.ReleasePageUrl;
                if (string.IsNullOrWhiteSpace(url))
                {
                    Logger.Debug("[Update] 打开发布说明被忽略: reason=empty_url outcome=noop");
                    return;
                }
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    Logger.Warn($"[Update] 打开发布说明失败: url={url} reason=invalid_url outcome=failed");
                    return;
                }
                if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                {
                    Logger.Warn($"[Update] 打开发布说明失败: url={url} reason=unsupported_scheme outcome=failed");
                    return;
                }
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                Logger.Info($"[Update] 打开发布说明: url={uri.AbsoluteUri} outcome=ok");
            }
            catch (Exception ex)
            {
                Logger.Error($"[Update] 打开发布说明异常: url={_vm.ReleasePageUrl} reason={ex.Message} outcome=failed");
            }
        }

        private void BtnManageRoutes_Click(object sender, RoutedEventArgs e)
        {
            try { _vm.RequestManageRoutes(); } catch { }
        }

        private void CbRoute_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncRoute) return;
            try
            {
                if (CbRoute.SelectedItem is UpdateRoute route) _vm.SelectRoute(route);
            }
            catch { }
        }

        private async void BtnPrimary_Click(object sender, RoutedEventArgs e)
        {
            Logger.Info($"[Update] 更新窗口主按钮点击: state={_vm.State} action={_vm.PrimaryAction} version={_vm.Release?.Version} outcome=click");
            try
            {
                switch (_vm.PrimaryAction)
                {
                    case UpdateWindowAction.Download:
                    case UpdateWindowAction.Resume:
                        await _vm.StartOrResumeDownloadAsync();
                        break;
                    case UpdateWindowAction.Retry:
                        await _vm.RetryAsync();
                        break;
                    case UpdateWindowAction.Install:
                        await _vm.InstallAsync();
                        break;
                    case UpdateWindowAction.Close:
                        Close();
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[Update] 更新窗口主按钮处理失败: action={_vm.PrimaryAction} state={_vm.State} reason={ex.Message} outcome=failed");
            }
        }

        private async void BtnSecondary_Click(object sender, RoutedEventArgs e)
        {
            Logger.Info($"[Update] 更新窗口次按钮点击: state={_vm.State} action={_vm.SecondaryAction} version={_vm.Release?.Version} outcome=click");
            try
            {
                switch (_vm.SecondaryAction)
                {
                    case UpdateWindowAction.Pause:
                        _vm.PauseDownload();
                        break;
                    case UpdateWindowAction.Retry:
                        await _vm.RetryAsync();
                        break;
                    case UpdateWindowAction.Close:
                        Close();
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[Update] 更新窗口次按钮处理失败: action={_vm.SecondaryAction} state={_vm.State} reason={ex.Message} outcome=failed");
            }
        }

        private void BtnBackground_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_vm.BackgroundAction != UpdateWindowAction.Background) return;
                if (!_vm.RequestBackgroundDownload()) return;
                BackgroundRequested = true;
                Logger.Info($"[Update] 用户选择后台下载: channel={UpdateChannelOptions.ToTag(_vm.Channel)} state={_vm.State} version={_vm.Release?.Version} outcome=background");
                Close();
            }
            catch (Exception ex)
            {
                Logger.Error($"[Update] 后台下载按钮处理失败: reason={ex.Message} outcome=failed");
            }
        }

        private void ProgressHost_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateProgressWidth();

        private void UpdateProgressWidth()
        {
            try
            {
                var width = ProgressHost.ActualWidth * Math.Clamp(_progressPercent, 0, 100) / 100.0;
                ProgressFill.Width = Math.Max(0, Math.Min(ProgressHost.ActualWidth, width));
            }
            catch { }
        }

        private void Recenter()
        {
            try
            {
                if (!IsLoaded || Owner == null) return;
                Left = Owner.Left + (Owner.ActualWidth - ActualWidth) / 2;
                Top = Owner.Top + (Owner.ActualHeight - ActualHeight) / 2;
            }
            catch { }
        }

        private void Render()
        {
            var vm = _vm;
            StatusPanel.Visibility = vm.IsStatusState ? Visibility.Visible : Visibility.Collapsed;
            ReleasePanel.Visibility = vm.IsReleaseState ? Visibility.Visible : Visibility.Collapsed;

            if (vm.IsStatusState) RenderStatus(vm);
            if (vm.IsReleaseState) RenderRelease(vm);
            RenderFooter(vm);

            try { Dispatcher.BeginInvoke(new Action(Recenter), DispatcherPriority.Loaded); } catch { }
        }

        private void RenderStatus(UpdateWindowViewModel vm)
        {
            TxtStatusTitle.Text = vm.StatusTitle;
            TxtStatusDetail.Text = vm.StatusDetail;
            PbChecking.Visibility = vm.IsIndeterminate ? Visibility.Visible : Visibility.Collapsed;

            switch (vm.State)
            {
                case UpdateWindowState.Checking:
                    TxtStatusGlyph.Visibility = Visibility.Collapsed;
                    break;
                case UpdateWindowState.UpToDate:
                    TxtStatusGlyph.Text = "\uE73E";
                    TxtStatusGlyph.Foreground = Brush("UpdateSuccessBrush", MediaColor.FromRgb(0x1E, 0x9E, 0x43));
                    TxtStatusGlyph.Visibility = Visibility.Visible;
                    break;
                case UpdateWindowState.NoPreviewAvailable:
                    TxtStatusGlyph.Text = "\uE946";
                    TxtStatusGlyph.Foreground = Brush("AccentBrush", MediaColor.FromRgb(0x35, 0xC7, 0x59));
                    TxtStatusGlyph.Visibility = Visibility.Visible;
                    break;
                case UpdateWindowState.CheckFailed:
                    TxtStatusGlyph.Text = "\uE7BA";
                    TxtStatusGlyph.Foreground = Brush("UpdateErrorBrush", MediaColor.FromRgb(0xC6, 0x28, 0x28));
                    TxtStatusGlyph.Visibility = Visibility.Visible;
                    break;
                default:
                    TxtStatusGlyph.Visibility = Visibility.Collapsed;
                    break;
            }
        }

        private void RenderRelease(UpdateWindowViewModel vm)
        {
            TxtFoundTitle.Text = ResxLocalizer.Get("Update_FoundTitle", "发现新版本");
            TxtNewVersion.Text = vm.NewVersionText;
            TxtCurrentVersionPill.Text = vm.CurrentVersionText;
            TxtNewVersionPill.Text = vm.NewVersionText;
            TxtChannel.Text = vm.ChannelName;

            PillChannel.Background = vm.IsPreview
                ? Brush("UpdatePreviewSubtleBrush", MediaColor.FromArgb(0x33, 0xF5, 0xA5, 0x24))
                : Brush("AccentSubtleBrush", MediaColor.FromArgb(0x33, 0x35, 0xC7, 0x59));
            TxtChannel.Foreground = vm.IsPreview
                ? Brush("UpdatePreviewBrush", MediaColor.FromRgb(0xB2, 0x6A, 0x00))
                : Brush("AccentBrush", MediaColor.FromRgb(0x35, 0xC7, 0x59));

            if (string.IsNullOrWhiteSpace(vm.ReleaseDateText))
            {
                TxtDate.Visibility = Visibility.Collapsed;
            }
            else
            {
                TxtDate.Text = string.Format(ResxLocalizer.Get("Update_PublishedOn", "发布于 {0}"), vm.ReleaseDateText);
                TxtDate.Visibility = Visibility.Visible;
            }

            TxtSummary.Text = vm.Summary;
            TxtSummary.Visibility = vm.HasSummary ? Visibility.Visible : Visibility.Collapsed;

            TxtHighlightsTitle.Text = ResxLocalizer.Get("Update_HighlightsTitle", "本次亮点");
            TxtHighlightsTitle.Visibility = vm.HasHighlights ? Visibility.Visible : Visibility.Collapsed;
            BtnViewNotes.Content = ResxLocalizer.Get("Update_ViewFullNotes", "查看完整更新说明 ↗");
            BtnViewNotes.Visibility = vm.HasReleasePageLink ? Visibility.Visible : Visibility.Collapsed;
            HighlightsHeader.Visibility = (vm.HasHighlights || vm.HasReleasePageLink) ? Visibility.Visible : Visibility.Collapsed;
            HighlightsPanel.Visibility = vm.HasHighlights ? Visibility.Visible : Visibility.Collapsed;
            BuildHighlights(vm);

            DownloadCard.Visibility = vm.ShowDownloadCard ? Visibility.Visible : Visibility.Collapsed;
            if (!vm.ShowDownloadCard) return;

            if (!ReferenceEquals(CbRoute.ItemsSource, vm.Routes))
            {
                _syncRoute = true;
                CbRoute.ItemsSource = vm.Routes;
                CbRoute.SelectedItem = vm.SelectedRoute;
                _syncRoute = false;
            }
            else if (!ReferenceEquals(CbRoute.SelectedItem, vm.SelectedRoute))
            {
                _syncRoute = true;
                CbRoute.SelectedItem = vm.SelectedRoute;
                _syncRoute = false;
            }
            CbRoute.IsEnabled = vm.CanChangeRoute;
            CbRoute.ToolTip = vm.RouteToolTip;

            TxtPercent.Text = vm.PercentText;
            TxtSize.Text = vm.SizeText;
            TxtRate.Text = vm.RateText;
            TxtRate.Visibility = string.IsNullOrWhiteSpace(vm.RateText) ? Visibility.Collapsed : Visibility.Visible;

            TxtRouteStatus.Text = vm.StatusMessage;
            TxtRouteStatus.Visibility = vm.HasStatusMessage ? Visibility.Visible : Visibility.Collapsed;

            TxtError.Text = vm.ErrorMessage;
            ErrorBanner.Visibility = vm.HasError ? Visibility.Visible : Visibility.Collapsed;

            _progressPercent = vm.ProgressPercent;
            UpdateProgressWidth();
        }

        private void BuildHighlights(UpdateWindowViewModel vm)
        {
            HighlightsPanel.Children.Clear();
            var primary = Brush("TextPrimaryBrush", MediaColor.FromRgb(0xEE, 0xEE, 0xEE));
            var accent = Brush("AccentBrush", MediaColor.FromRgb(0x35, 0xC7, 0x59));

            foreach (var highlight in vm.Highlights)
            {
                var title = (highlight.Title ?? "").Trim();
                var description = (highlight.Description ?? "").Trim();
                if (title.Length == 0 && description.Length == 0) continue;

                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var dot = new TextBlock
                {
                    Text = "\u25CF",
                    FontSize = 7,
                    Foreground = accent,
                    Margin = new Thickness(2, 6, 10, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                Grid.SetColumn(dot, 0);
                row.Children.Add(dot);

                var text = new TextBlock
                {
                    FontSize = 13,
                    LineHeight = 20,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = primary,
                };
                if (title.Length > 0)
                {
                    text.Inlines.Add(new Run(title) { FontWeight = FontWeights.SemiBold });
                    if (description.Length > 0) text.Inlines.Add(new Run("：" + description));
                }
                else
                {
                    text.Inlines.Add(new Run(description));
                }
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                HighlightsPanel.Children.Add(row);
            }
        }

        private void RenderFooter(UpdateWindowViewModel vm)
        {
            BtnManageRoutes.Visibility = vm.CanManageRoutes ? Visibility.Visible : Visibility.Collapsed;

            var primaryVisible = vm.PrimaryAction != UpdateWindowAction.None && !string.IsNullOrWhiteSpace(vm.PrimaryButtonText);
            BtnPrimary.Visibility = primaryVisible ? Visibility.Visible : Visibility.Collapsed;
            if (primaryVisible)
            {
                BtnPrimary.Content = vm.PrimaryButtonText;
                BtnPrimary.IsEnabled = true;
            }

            var secondaryVisible = vm.SecondaryAction != UpdateWindowAction.None && !string.IsNullOrWhiteSpace(vm.SecondaryButtonText);
            BtnSecondary.Visibility = secondaryVisible ? Visibility.Visible : Visibility.Collapsed;
            if (secondaryVisible)
            {
                BtnSecondary.Content = vm.SecondaryButtonText;
                BtnSecondary.IsEnabled = true;
            }

            var backgroundVisible = vm.BackgroundAction == UpdateWindowAction.Background && !string.IsNullOrWhiteSpace(vm.BackgroundButtonText);
            BtnBackground.Visibility = backgroundVisible ? Visibility.Visible : Visibility.Collapsed;
            if (backgroundVisible)
            {
                BtnBackground.Content = vm.BackgroundButtonText;
                BtnBackground.IsEnabled = true;
            }

            Footer.Visibility = (primaryVisible || secondaryVisible || backgroundVisible || vm.CanManageRoutes) ? Visibility.Visible : Visibility.Collapsed;
        }

        private MediaBrush Brush(string key, MediaColor fallback)
        {
            try
            {
                if (TryFindResource(key) is MediaBrush brush) return brush;
            }
            catch { }
            return new SolidColorBrush(fallback);
        }
    }
}
