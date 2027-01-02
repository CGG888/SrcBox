using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Update;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Loads the real update window XAML against app resources: the release page must show the curated
    /// headline and highlights (never the full notes), and the download card must keep the requested
    /// layout (route dropdown 1/3, live data 2/3, progress bar on the next full-width row).
    /// </summary>
    [TestClass]
    public class UpdateDialogSmokeTests
    {
        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _handler;
            public SyncProgress(Action<T> handler) => _handler = handler;
            public void Report(T value) { lock (this) { _handler(value); } }
        }

        private sealed class FakeService : IUpdateService
        {
            public UpdateCheckResult Result { get; set; } = new(false, "1.0.0", null, "");
            public string GetCurrentVersion() => "1.0.0";
            public Task<UpdateCheckResult> CheckForUpdatesAsync(UpdateChannel channel, bool useMirrors = true, CancellationToken cancellationToken = default)
                => Task.FromResult(Result);
        }

        private sealed class FakeDownloader : IUpdateDownloader
        {
            public Task<UpdateDownloadResult> DownloadAsync(UpdateDownloadRequest request, IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
                => Task.FromResult(new UpdateDownloadResult { Success = false, ErrorMessage = "not used" });
        }

        private static void EnsureResources()
        {
            WpfTestHost.EnsureAppResources();
            var app = Application.Current!;
            var dicts = app.Resources.MergedDictionaries;
            bool Has(string needle) => dicts.Any(d => (d.Source?.OriginalString ?? "").Contains(needle));
            if (!dicts.Any(d => d.GetType().Name.Contains("XamlControlsResources")))
                dicts.Add(new ModernWpf.Controls.XamlControlsResources());
            if (!Has("MenuStyles.xaml"))
                dicts.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SrcBox;component/Styles/MenuStyles.xaml") });
            if (!Has("RecordingUiStyles.xaml"))
                dicts.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SrcBox;component/Styles/RecordingUiStyles.xaml") });
            if (!Has("Resources/Colors."))
                dicts.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SrcBox;component/Resources/Colors.Light.xaml") });
            if (!Has("Resources/Strings."))
                dicts.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SrcBox;component/Resources/Strings.zh-CN.xaml") });
        }

        [TestMethod]
        public void UpdateDialog_LoadsWithRequestedDownloadLayout_AndCuratedHighlightsOnly()
        {
            WpfTestHost.Invoke(() =>
            {
                EnsureResources();
                var root = Path.Combine(Path.GetTempPath(), "srcbox-updatesmoke-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var store = new UpdatePackageStore(root);
                    var release = new ReleaseInfo
                    {
                        Version = "1.1.0",
                        FileName = "SrcBox_Setup_v1.1.0.exe",
                        DownloadUrl = "https://github.com/CGG888/SrcBox/releases/download/v1.1.0/SrcBox_Setup_v1.1.0.exe",
                        Channel = UpdateChannelOptions.StableTag,
                        Notes = "# v1.1.0 Release Notes\n\n> **说明：** 本次更新聚焦稳定性与界面优化。\n\n## Highlights\n\n1. **稳定性优化**：修复若干问题。\n2. **界面优化**：全新升级窗口。\n\n## 升级须知\n\n- 不应展示的迁移步骤。\n",
                        HtmlUrl = "https://github.com/CGG888/SrcBox/releases/tag/v1.1.0",
                        PublishedAt = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero),
                    };
                    var svc = new FakeService { Result = new UpdateCheckResult(true, "1.0.0", release, "") };
                    var vm = new UpdateWindowViewModel(svc, store, new FakeDownloader(), UpdateChannel.Stable,
                        currentVersion: "1.0.0",
                        readMirrors: () => new[] { "https://gh-proxy.org" },
                        progressFactory: handler => new SyncProgress<UpdateDownloadProgress>(handler));

                    var window = new UpdateDialog(vm);
                    var render = typeof(UpdateDialog).GetMethod("Render", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!;

                    render.Invoke(window, null);
                    Assert.AreEqual(Visibility.Visible, ((FrameworkElement)window.FindName("StatusPanel")).Visibility);
                    Assert.AreEqual(Visibility.Visible, ((FrameworkElement)window.FindName("PbChecking")).Visibility);

                    vm.CheckAsync().GetAwaiter().GetResult();
                    render.Invoke(window, null);

                    Assert.AreEqual(Visibility.Visible, ((FrameworkElement)window.FindName("ReleasePanel")).Visibility);
                    Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)window.FindName("StatusPanel")).Visibility);

                    var summary = (TextBlock)window.FindName("TxtSummary");
                    Assert.IsTrue(summary.Text.Length > 0);
                    Assert.IsFalse(summary.Text.Contains("##"));
                    Assert.IsFalse(summary.Text.Contains("升级须知"));

                    var highlights = (StackPanel)window.FindName("HighlightsPanel");
                    Assert.IsTrue(highlights.Children.Count >= 1 && highlights.Children.Count <= 5,
                        "only curated highlights may be rendered, never the full notes");
                    Assert.IsNull(window.FindName("BtnExpandNotes"), "the window must not expand full release notes");

                    var cbRoute = (ComboBox)window.FindName("CbRoute");
                    Assert.AreEqual(3, cbRoute.Items.Count, "Auto + Official + one custom CDN quick lane");
                    var routeGrid = (Grid)cbRoute.Parent;
                    Assert.AreEqual(1.0, routeGrid.ColumnDefinitions[0].Width.Value, 0.001, "route dropdown takes 1/3");
                    Assert.AreEqual(2.0, routeGrid.ColumnDefinitions[1].Width.Value, 0.001, "download data takes 2/3");

                    var card = (Border)window.FindName("DownloadCard");
                    var cardStack = (StackPanel)card.Child;
                    var progressHost = (Grid)window.FindName("ProgressHost");
                    Assert.AreEqual(0, cardStack.Children.IndexOf(routeGrid), "route + data row comes first");
                    Assert.AreEqual(1, cardStack.Children.IndexOf(progressHost), "progress bar sits below on its own row");

                    var btnPrimary = (Button)window.FindName("BtnPrimary");
                    var btnSecondary = (Button)window.FindName("BtnSecondary");
                    var btnBackground = (Button)window.FindName("BtnBackground");
                    Assert.AreEqual(Visibility.Visible, btnPrimary.Visibility);
                    Assert.AreEqual(Visibility.Visible, btnSecondary.Visibility);
                    Assert.IsTrue(!string.IsNullOrWhiteSpace(btnPrimary.Content as string));
                    Assert.IsNotNull(btnBackground, "the update window must offer a background-download button");
                    Assert.AreEqual(Visibility.Visible, btnBackground.Visibility);
                    Assert.AreEqual("后台下载", btnBackground.Content as string);

                    var channel = (TextBlock)window.FindName("TxtChannel");
                    Assert.AreEqual("稳定版", channel.Text);
                }
                finally
                {
                    try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
                }
            });
        }
    }
}
