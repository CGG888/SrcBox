using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Update;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// State machine of the single update window: checks follow the given channel, cached releases skip
    /// the network, a completed installer is offered again without downloading, a partial download is
    /// resumed, failing checks fall back to a local package, and a download can be paused and resumed.
    /// </summary>
    [TestClass]
    public class UpdateWindowViewModelTests
    {
        private sealed class TempStore : IDisposable
        {
            public string Root { get; }
            public UpdatePackageStore Store { get; }
            public TempStore()
            {
                Root = Path.Combine(Path.GetTempPath(), "srcbox-updatevm-" + Guid.NewGuid().ToString("N"));
                Store = new UpdatePackageStore(Root);
            }
            public void Dispose()
            {
                try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
            }
        }

        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _handler;
            public SyncProgress(Action<T> handler) => _handler = handler;
            public void Report(T value) { lock (this) { _handler(value); } }
        }

        private sealed class FakeUpdateService : IUpdateService
        {
            public Func<UpdateChannel, UpdateCheckResult> Handler { get; set; } =
                _ => new UpdateCheckResult(false, "1.0.0", null, "");
            public int Calls;
            public string CurrentVersion { get; set; } = "1.0.0";
            public string GetCurrentVersion() => CurrentVersion;
            public Task<UpdateCheckResult> CheckForUpdatesAsync(UpdateChannel channel, bool useMirrors = true, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref Calls);
                return Task.FromResult(Handler(channel));
            }
        }

        private sealed class FakeDownloader : IUpdateDownloader
        {
            public Func<UpdateDownloadRequest, IProgress<UpdateDownloadProgress>?, CancellationToken, Task<UpdateDownloadResult>> Handler { get; set; } =
                (_, _, _) => Task.FromResult(new UpdateDownloadResult { Success = false, ErrorMessage = "not configured" });
            public int Calls;
            public Task<UpdateDownloadResult> DownloadAsync(UpdateDownloadRequest request, IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref Calls);
                return Handler(request, progress, cancellationToken);
            }
        }

        private static ReleaseInfo Release(string version, string channel = "stable")
        {
            return new ReleaseInfo
            {
                Version = version,
                FileName = $"SrcBox_Setup_v{version}.exe",
                DownloadUrl = $"https://github.com/CGG888/SrcBox/releases/download/v{version}/SrcBox_Setup_v{version}.exe",
                Channel = channel,
                IsPrerelease = channel == "preview",
                Notes = "# v" + version + " Release Notes\n\n> **说明：** 本次更新聚焦稳定性与界面优化。\n\n## Highlights\n\n1. **稳定性优化**：修复若干问题，提升体验。\n2. **界面优化**：全新升级窗口。\n",
                HtmlUrl = $"https://github.com/CGG888/SrcBox/releases/tag/v{version}",
                PublishedAt = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero),
            };
        }

        private static UpdateWindowViewModel CreateVm(UpdatePackageStore store, FakeUpdateService svc, FakeDownloader dl,
            UpdateChannel channel = UpdateChannel.Stable, ReleaseInfo? initial = null, List<UpdateCheckResult>? applied = null,
            Func<string, string?>? launch = null, IReadOnlyList<string>? mirrors = null, string current = "1.0.0")
        {
            return new UpdateWindowViewModel(svc, store, dl, channel, initial,
                onCheckResult: (result, _) => applied?.Add(result),
                currentVersion: current,
                readMirrors: () => mirrors ?? Array.Empty<string>(),
                launchInstaller: launch ?? (_ => null),
                progressFactory: handler => new SyncProgress<UpdateDownloadProgress>(handler));
        }

        private static void CompletePackage(UpdatePackageStore store, UpdateChannel channel, ReleaseInfo release, int size = 2048)
        {
            var meta = store.CreateMetadata(channel, release, release.FileName);
            var part = store.GetPartPath(channel, release.Version, release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, new byte[size]);
            meta.TotalBytes = size;
            store.SaveMetadata(channel, meta);
            Assert.IsNotNull(store.MarkCompleted(channel, release.Version, release.FileName, meta));
        }

        private static Task<UpdateDownloadResult> CompleteDownload(UpdatePackageStore store, UpdateDownloadRequest request, int size = 2048)
        {
            CompletePackage(store, request.Channel, request.Release, size);
            var package = store.TryGetCompleted(request.Channel, request.Release);
            return Task.FromResult(new UpdateDownloadResult { Success = package != null, Package = package, ErrorMessage = package == null ? "could not finalize" : "" });
        }

        [TestMethod]
        public async Task Check_NewerRelease_ShowsAvailableWithRoutesFromSavedCdnList()
        {
            using var temp = new TempStore();
            var svc = new FakeUpdateService { Handler = _ => new UpdateCheckResult(true, "1.0.0", Release("1.1.0"), "") };
            var dl = new FakeDownloader();
            var applied = new List<UpdateCheckResult>();
            var mirrors = new[] { "https://gh-proxy.org", "https://mirror.example" };
            var vm = CreateVm(temp.Store, svc, dl, applied: applied, mirrors: mirrors);

            await vm.CheckAsync();

            Assert.AreEqual(UpdateWindowState.UpdateAvailable, vm.State);
            Assert.AreEqual("1.1.0", vm.Release!.Version);
            Assert.AreEqual("v1.1.0", vm.NewVersionText);
            Assert.AreEqual(2, vm.Highlights.Count);
            Assert.IsFalse(vm.Summary.Contains("##"));
            Assert.AreEqual(4, vm.Routes.Count);
            Assert.AreEqual(UpdateRouteKind.Auto, vm.SelectedRoute!.Kind);
            Assert.IsTrue(vm.CanChangeRoute);
            Assert.AreEqual(UpdateWindowAction.Download, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.Close, vm.SecondaryAction);
            Assert.AreEqual(1, applied.Count);
            Assert.AreEqual(UpdateChannel.Stable, applied[0].ReleaseInfo!.Channel == "stable" ? UpdateChannel.Stable : UpdateChannel.Preview);
            Assert.AreEqual(0, dl.Calls);

            vm.SelectRoute(vm.Routes[2]);
            Assert.AreEqual(UpdateRouteKind.QuickLane, vm.SelectedRoute!.Kind);
            Assert.AreEqual(1, vm.SelectedRoute.LaneNumber);

            vm.RequestManageRoutes();
        }

        [TestMethod]
        public async Task Check_UpToDate_ShowsCloseOnly()
        {
            using var temp = new TempStore();
            var svc = new FakeUpdateService { Handler = _ => new UpdateCheckResult(false, "1.0.0", Release("1.0.0"), "") };
            var vm = CreateVm(temp.Store, svc, new FakeDownloader());

            await vm.CheckAsync();

            Assert.AreEqual(UpdateWindowState.UpToDate, vm.State);
            Assert.AreEqual(UpdateWindowAction.Close, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.None, vm.SecondaryAction);
            Assert.IsFalse(vm.HasRelease);
            Assert.IsTrue(vm.IsStatusState);
        }

        [TestMethod]
        public async Task Check_PreviewWithoutPrerelease_ShowsNoPreviewState()
        {
            using var temp = new TempStore();
            var svc = new FakeUpdateService { Handler = _ => new UpdateCheckResult(false, "1.0.0", null, "") };
            var vm = CreateVm(temp.Store, svc, new FakeDownloader(), channel: UpdateChannel.Preview);

            await vm.CheckAsync();

            Assert.AreEqual(UpdateWindowState.NoPreviewAvailable, vm.State);
            Assert.AreEqual(UpdateWindowAction.Close, vm.PrimaryAction);
            Assert.AreEqual(UpdateChannel.Preview, vm.Channel);
        }

        [TestMethod]
        public async Task Check_Failure_ShowsInlineError_AndRetryRunsAgain()
        {
            using var temp = new TempStore();
            var svc = new FakeUpdateService { Handler = _ => new UpdateCheckResult(false, "1.0.0", null, "offline") };
            var applied = new List<UpdateCheckResult>();
            var vm = CreateVm(temp.Store, svc, new FakeDownloader(), applied: applied);

            await vm.CheckAsync();

            Assert.AreEqual(UpdateWindowState.CheckFailed, vm.State);
            Assert.AreEqual("offline", vm.ErrorMessage);
            Assert.AreEqual(UpdateWindowAction.Retry, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.Close, vm.SecondaryAction);
            Assert.AreEqual(1, applied.Count);

            svc.Handler = _ => new UpdateCheckResult(true, "1.0.0", Release("1.1.0"), "");
            await vm.RetryAsync();

            Assert.AreEqual(UpdateWindowState.UpdateAvailable, vm.State);
            Assert.AreEqual(2, svc.Calls);
        }

        [TestMethod]
        public async Task CachedRelease_SkipsTheNetwork()
        {
            using var temp = new TempStore();
            var svc = new FakeUpdateService();
            var dl = new FakeDownloader();
            var vm = CreateVm(temp.Store, svc, dl, initial: Release("1.1.0"));

            await vm.InitializeAsync();

            Assert.AreEqual(UpdateWindowState.UpdateAvailable, vm.State);
            Assert.AreEqual(0, svc.Calls);
            Assert.AreEqual(0, dl.Calls);
            Assert.AreEqual(UpdateWindowAction.Download, vm.PrimaryAction);
            Assert.AreEqual(0, vm.ReceivedBytes);
        }

        [TestMethod]
        public async Task CachedRelease_WithCompletedInstaller_OpensDownloadedState()
        {
            using var temp = new TempStore();
            var release = Release("1.1.0");
            CompletePackage(temp.Store, UpdateChannel.Stable, release, 2048);
            var svc = new FakeUpdateService();
            var dl = new FakeDownloader();
            var vm = CreateVm(temp.Store, svc, dl, initial: release);

            await vm.InitializeAsync();

            Assert.AreEqual(UpdateWindowState.Downloaded, vm.State);
            Assert.AreEqual(UpdateWindowAction.Install, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.Close, vm.SecondaryAction);
            Assert.AreEqual(2048, vm.ReceivedBytes);
            Assert.AreEqual(2048, vm.TotalBytes);
            Assert.AreEqual(0, svc.Calls);
            Assert.AreEqual(0, dl.Calls);
            Assert.IsFalse(vm.CanChangeRoute);
        }

        [TestMethod]
        public async Task CachedRelease_WithPartialInstaller_ShowsResumeInsteadOfFreshDownload()
        {
            using var temp = new TempStore();
            var release = Release("1.1.0");
            var meta = temp.Store.CreateMetadata(UpdateChannel.Stable, release, release.FileName);
            meta.TotalBytes = 4096;
            temp.Store.SaveMetadata(UpdateChannel.Stable, meta);
            var part = temp.Store.GetPartPath(UpdateChannel.Stable, release.Version, release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, new byte[1024]);
            var vm = CreateVm(temp.Store, new FakeUpdateService(), new FakeDownloader(), initial: release);

            await vm.InitializeAsync();

            Assert.AreEqual(UpdateWindowState.UpdateAvailable, vm.State);
            Assert.AreEqual(1024, vm.ReceivedBytes);
            Assert.AreEqual(4096, vm.TotalBytes);
            Assert.AreEqual(UpdateWindowAction.Download, vm.PrimaryAction);
            Assert.IsTrue(vm.CanChangeRoute);
        }

        [TestMethod]
        public async Task OfflineCheckFailure_FallsBackToLocalCompletedInstaller()
        {
            using var temp = new TempStore();
            var release = Release("1.1.0");
            CompletePackage(temp.Store, UpdateChannel.Stable, release, 2048);
            var svc = new FakeUpdateService { Handler = _ => new UpdateCheckResult(false, "1.0.0", null, "offline") };
            var vm = CreateVm(temp.Store, svc, new FakeDownloader());

            await vm.CheckAsync();

            Assert.AreEqual(UpdateWindowState.Downloaded, vm.State);
            Assert.AreEqual(UpdateWindowAction.Install, vm.PrimaryAction);
            Assert.AreEqual(2048, vm.ReceivedBytes);
            Assert.AreEqual(1, svc.Calls);
        }

        [TestMethod]
        public async Task CompletedInstallerFromTheOtherChannel_IsNotReused()
        {
            using var temp = new TempStore();
            var preview = Release("1.1.0", "preview");
            CompletePackage(temp.Store, UpdateChannel.Preview, preview, 2048);
            var stable = Release("1.1.0");
            var vm = CreateVm(temp.Store, new FakeUpdateService(), new FakeDownloader(), initial: stable);

            await vm.InitializeAsync();

            Assert.AreEqual(UpdateWindowState.UpdateAvailable, vm.State);
            Assert.AreEqual(0, vm.ReceivedBytes);
        }

        [TestMethod]
        public async Task DownloadSuccess_CompletesPackage_AndInstallRequestsShutdown()
        {
            using var temp = new TempStore();
            var dl = new FakeDownloader();
            var vm = CreateVm(temp.Store, new FakeUpdateService(), dl, initial: Release("1.1.0"));
            await vm.InitializeAsync();

            dl.Handler = async (request, progress, ct) =>
            {
                progress?.Report(new UpdateDownloadProgress { Stage = UpdateDownloadStage.Downloading, ReceivedBytes = 1024, TotalBytes = 2048, BytesPerSecond = 1024 * 1024 });
                await Task.Yield();
                return await CompleteDownload(temp.Store, request, 2048);
            };

            await vm.StartOrResumeDownloadAsync();

            Assert.AreEqual(UpdateWindowState.Downloaded, vm.State);
            Assert.AreEqual(2048, vm.ReceivedBytes);
            Assert.AreEqual(2048, vm.TotalBytes);
            Assert.AreEqual(UpdateWindowAction.Install, vm.PrimaryAction);
            Assert.IsTrue(temp.Store.TryGetCompleted(UpdateChannel.Stable, vm.Release!) != null);

            var installRequests = 0;
            vm.InstallRequested += () => installRequests++;
            await vm.InstallAsync();

            Assert.AreEqual(UpdateWindowState.Launching, vm.State);
            Assert.AreEqual(1, installRequests);
            Assert.AreEqual(UpdateWindowAction.None, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.None, vm.SecondaryAction);
            Assert.IsFalse(vm.CanManageRoutes);
        }

        [TestMethod]
        public async Task InstallLaunchFailure_KeepsDownloadedState_WithInlineError()
        {
            using var temp = new TempStore();
            var release = Release("1.1.0");
            CompletePackage(temp.Store, UpdateChannel.Stable, release, 2048);
            var vm = CreateVm(temp.Store, new FakeUpdateService(), new FakeDownloader(), initial: release, launch: _ => "boom");
            await vm.InitializeAsync();
            Assert.AreEqual(UpdateWindowState.Downloaded, vm.State);

            await vm.InstallAsync();

            Assert.AreEqual(UpdateWindowState.Downloaded, vm.State);
            Assert.IsTrue(vm.ErrorMessage.Contains("boom"));
            Assert.AreEqual(UpdateWindowAction.Install, vm.PrimaryAction);
            Assert.IsTrue(vm.HasError);
        }

        [TestMethod]
        public async Task Pause_KeepsPartialAndLocksRoute_ResumeCompletes()
        {
            using var temp = new TempStore();
            var dl = new FakeDownloader();
            var vm = CreateVm(temp.Store, new FakeUpdateService(), dl, initial: Release("1.1.0"));
            await vm.InitializeAsync();
            vm.SelectRoute(vm.Routes[1]); // official line
            Assert.AreEqual(UpdateRouteKind.Official, vm.SelectedRoute!.Kind);

            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            dl.Handler = async (request, progress, ct) =>
            {
                started.TrySetResult(true);
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { }
                return new UpdateDownloadResult { Canceled = true };
            };

            var downloading = vm.StartOrResumeDownloadAsync();
            await started.Task;

            Assert.AreEqual(UpdateWindowState.Downloading, vm.State);
            Assert.AreEqual(UpdateWindowAction.None, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.Pause, vm.SecondaryAction);
            Assert.IsFalse(vm.CanChangeRoute);
            Assert.IsFalse(vm.CanManageRoutes);
            vm.SelectRoute(vm.Routes[0]);
            Assert.AreEqual(UpdateRouteKind.Official, vm.SelectedRoute!.Kind, "route must stay locked while downloading");
            Assert.AreEqual(1, dl.Calls);

            vm.PauseDownload();
            await downloading;

            Assert.AreEqual(UpdateWindowState.Paused, vm.State);
            Assert.AreEqual(UpdateWindowAction.Resume, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.Close, vm.SecondaryAction);
            Assert.IsTrue(vm.CanChangeRoute);
            Assert.IsTrue(vm.CanManageRoutes);
            Assert.AreEqual(UpdateRouteKind.Official, vm.SelectedRoute!.Kind);

            dl.Handler = (request, progress, ct) => CompleteDownload(temp.Store, request, 2048);
            await vm.StartOrResumeDownloadAsync();

            Assert.AreEqual(UpdateWindowState.Downloaded, vm.State);
            Assert.AreEqual(2, dl.Calls);
        }

        [TestMethod]
        public async Task DownloadFailure_KeepsPartialAndInlineError_RetryCompletes()
        {
            using var temp = new TempStore();
            var dl = new FakeDownloader();
            var vm = CreateVm(temp.Store, new FakeUpdateService(), dl, initial: Release("1.1.0"));
            await vm.InitializeAsync();

            dl.Handler = (request, progress, ct) =>
            {
                var meta = temp.Store.CreateMetadata(request.Channel, request.Release, request.Release.FileName);
                meta.TotalBytes = 2048;
                temp.Store.SaveMetadata(request.Channel, meta);
                var part = temp.Store.GetPartPath(request.Channel, request.Release.Version, request.Release.FileName);
                Directory.CreateDirectory(Path.GetDirectoryName(part)!);
                File.WriteAllBytes(part, new byte[700]);
                return Task.FromResult(new UpdateDownloadResult { Success = false, ErrorMessage = "line down" });
            };

            await vm.StartOrResumeDownloadAsync();

            Assert.AreEqual(UpdateWindowState.DownloadFailed, vm.State);
            Assert.AreEqual("line down", vm.ErrorMessage);
            Assert.AreEqual(UpdateWindowAction.Retry, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.Close, vm.SecondaryAction);
            Assert.IsTrue(vm.CanChangeRoute);
            Assert.AreEqual(700, vm.ReceivedBytes);
            Assert.AreEqual(2048, vm.TotalBytes);

            dl.Handler = (request, progress, ct) => CompleteDownload(temp.Store, request, 2048);
            await vm.RetryAsync();

            Assert.AreEqual(UpdateWindowState.Downloaded, vm.State);
            Assert.IsFalse(vm.HasError);
        }

        [TestMethod]
        public async Task ManageRoutesEvent_IsRaisedWhenAllowed()
        {
            using var temp = new TempStore();
            var vm = CreateVm(temp.Store, new FakeUpdateService(), new FakeDownloader(), initial: Release("1.1.0"));
            await vm.InitializeAsync();

            var raised = 0;
            vm.ManageRoutesRequested += () => raised++;
            vm.RequestManageRoutes();

            Assert.AreEqual(1, raised);
            Assert.IsTrue(vm.CanManageRoutes);
        }

        [TestMethod]
        public async Task BackgroundDownload_StartsTransfer_StaysAvailableWhileDownloading_AndSurvives()
        {
            using var temp = new TempStore();
            var release = Release("1.1.0");
            var dl = new FakeDownloader();
            var gate = new TaskCompletionSource<UpdateDownloadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            dl.Handler = (request, progress, ct) =>
            {
                CompletePackage(temp.Store, request.Channel, request.Release, 2048);
                return gate.Task;
            };
            var vm = CreateVm(temp.Store, new FakeUpdateService(), dl, initial: release);
            await vm.InitializeAsync();
            Assert.AreEqual(UpdateWindowAction.Background, vm.BackgroundAction);
            Assert.IsTrue(vm.CanBackgroundDownload);
            Assert.IsFalse(string.IsNullOrWhiteSpace(vm.BackgroundButtonText));

            // Clicking "download in background" starts the transfer; the window closes without calling
            // OnWindowClosing, so the download keeps running.
            Assert.IsTrue(vm.RequestBackgroundDownload());
            Assert.AreEqual(UpdateWindowState.Downloading, vm.State);
            Assert.AreEqual(UpdateWindowAction.Background, vm.BackgroundAction);

            var package = temp.Store.TryGetCompleted(UpdateChannel.Stable, release);
            Assert.IsNotNull(package);
            gate.SetResult(new UpdateDownloadResult { Success = true, Package = package });

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (vm.State != UpdateWindowState.Downloaded && DateTime.UtcNow < deadline) await Task.Delay(10);

            Assert.AreEqual(UpdateWindowState.Downloaded, vm.State);
            Assert.AreEqual(UpdateWindowAction.Install, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.None, vm.BackgroundAction, "already downloaded: no background button");
            Assert.IsFalse(vm.RequestBackgroundDownload());
        }

        [TestMethod]
        public async Task InitializeAsync_SecondCallAfterReopen_DoesNotResetState()
        {
            using var temp = new TempStore();
            var dl = new FakeDownloader();
            var vm = CreateVm(temp.Store, new FakeUpdateService(), dl, initial: Release("1.1.0"));
            await vm.InitializeAsync();

            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            dl.Handler = async (request, progress, ct) =>
            {
                started.TrySetResult(true);
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { }
                return new UpdateDownloadResult { Canceled = true };
            };
            var downloading = vm.StartOrResumeDownloadAsync();
            await started.Task;
            vm.PauseDownload();
            await downloading;
            Assert.AreEqual(UpdateWindowState.Paused, vm.State);

            // Re-showing the window after a background hand-over must render the current state instead of
            // starting a fresh check / resetting to "update available".
            await vm.InitializeAsync();
            Assert.AreEqual(UpdateWindowState.Paused, vm.State);
            Assert.AreEqual(UpdateWindowAction.Resume, vm.PrimaryAction);
            Assert.AreEqual(UpdateWindowAction.Background, vm.BackgroundAction, "a paused download can be continued in the background");
        }

        [TestMethod]
        public async Task BackgroundDownload_IsUnavailableOnStatusPages()
        {
            using var temp = new TempStore();
            var svc = new FakeUpdateService { Handler = _ => new UpdateCheckResult(false, "1.0.0", Release("1.0.0"), "") };
            var vm = CreateVm(temp.Store, svc, new FakeDownloader());
            await vm.CheckAsync();

            Assert.AreEqual(UpdateWindowState.UpToDate, vm.State);
            Assert.IsFalse(vm.CanBackgroundDownload);
            Assert.AreEqual(UpdateWindowAction.None, vm.BackgroundAction);
            Assert.IsFalse(vm.RequestBackgroundDownload());
        }
    }
}
