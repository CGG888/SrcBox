using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Architecture.Application.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// The downloader resumes across pause, failures and restarts with HTTP Range, can switch between
    /// the configured routes without losing the partial file, verifies the finished installer and only
    /// then renames it; a completed package is reused without any network call.
    /// </summary>
    [TestClass]
    public class ResumableUpdateDownloaderTests
    {
        private sealed class TempStore : IDisposable
        {
            public string Root { get; }
            public UpdatePackageStore Store { get; }
            public TempStore()
            {
                Root = Path.Combine(Path.GetTempPath(), "srcbox-downloader-" + Guid.NewGuid().ToString("N"));
                Store = new UpdatePackageStore(Root);
            }
            public void Dispose()
            {
                try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
            }
        }

        private sealed class CollectingProgress : IProgress<UpdateDownloadProgress>
        {
            public List<UpdateDownloadProgress> Items { get; } = new();
            public void Report(UpdateDownloadProgress value) { lock (Items) Items.Add(value); }
        }

        private sealed class RangeHandler : HttpMessageHandler
        {
            private readonly byte[] _payload;
            public Func<HttpRequestMessage, HttpResponseMessage?>? Intercept { get; set; }
            public List<(string Url, long? From)> Requests { get; } = new();

            public RangeHandler(byte[] payload) { _payload = payload; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                long? from = null;
                var range = request.Headers.Range;
                if (range != null && range.Ranges.Count > 0) from = range.Ranges.First().From;
                lock (Requests) Requests.Add((request.RequestUri!.AbsoluteUri, from));

                var intercepted = Intercept?.Invoke(request);
                if (intercepted != null) return Task.FromResult(intercepted);

                return Task.FromResult(BuildResponse(from));
            }

            public HttpResponseMessage BuildResponse(long? from)
            {
                if (from.HasValue)
                {
                    var start = (int)Math.Min(from.Value, _payload.Length);
                    var slice = new byte[_payload.Length - start];
                    Array.Copy(_payload, start, slice, 0, slice.Length);
                    var resp = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(slice) };
                    resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, _payload.Length - 1, _payload.Length);
                    resp.Content.Headers.ContentLength = slice.Length;
                    resp.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
                    return resp;
                }
                var full = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_payload) };
                full.Content.Headers.ContentLength = _payload.Length;
                full.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
                return full;
            }
        }

        private static ReleaseInfo Release(string version = "1.1.0", string channel = "stable", string? sha = null, string url = "https://github.com/CGG888/SrcBox/releases/download/v1.1.0/SrcBox_Setup_v1.1.0.exe")
        {
            return new ReleaseInfo
            {
                Version = version,
                FileName = $"SrcBox_Setup_v{version}.exe",
                DownloadUrl = url,
                Channel = channel,
                IsPrerelease = channel == "preview",
                Sha256 = sha ?? "",
                Notes = "notes",
            };
        }

        private static byte[] Payload(int size = 2048)
        {
            var data = new byte[size];
            for (var i = 0; i < size; i++) data[i] = (byte)(i % 251);
            return data;
        }

        private static ResumableUpdateDownloader Downloader(UpdatePackageStore store, HttpClient client, long freeSpace = long.MaxValue)
        {
            return new ResumableUpdateDownloader(store, client, client, ownsClients: false,
                freeSpace: _ => freeSpace, retryDelay: _ => TimeSpan.Zero, readIdleTimeout: TimeSpan.FromSeconds(5));
        }

        private static UpdateDownloadRequest Request(ReleaseInfo release, params string[] urls)
        {
            return new UpdateDownloadRequest
            {
                Channel = UpdateChannelOptions.Parse(release.Channel),
                Release = release,
                Sources = urls.Select(u => new UpdateDownloadSource { Url = u, Label = "line" }).ToArray(),
            };
        }

        [TestMethod]
        public async Task FreshDownload_WritesAndVerifiesCompletedPackage()
        {
            using var temp = new TempStore();
            var payload = Payload();
            var handler = new RangeHandler(payload);
            var client = new HttpClient(handler);
            var release = Release();
            var progress = new CollectingProgress();

            var result = await Downloader(temp.Store, client).DownloadAsync(Request(release, release.DownloadUrl), progress, CancellationToken.None);

            Assert.IsTrue(result.Success, result.ErrorMessage);
            Assert.IsNotNull(result.Package);
            CollectionAssert.AreEqual(payload, File.ReadAllBytes(result.Package!.FilePath));
            Assert.AreEqual(1, handler.Requests.Count);
            Assert.IsNull(handler.Requests[0].From);
            CollectionAssert.Contains(progress.Items.Select(p => p.Stage).ToList(), UpdateDownloadStage.Completed);
            var meta = temp.Store.TryReadMetadata(UpdateChannel.Stable, "1.1.0");
            Assert.AreEqual("completed", meta!.State);
            Assert.AreEqual(payload.Length, meta.TotalBytes);
        }

        [TestMethod]
        public async Task PartialDownload_ResumesWithRangeRequest()
        {
            using var temp = new TempStore();
            var payload = Payload();
            var release = Release();
            var content = payload;
            var meta = temp.Store.CreateMetadata(UpdateChannel.Stable, release, release.FileName);
            meta.TotalBytes = content.Length;
            temp.Store.SaveMetadata(UpdateChannel.Stable, meta);
            var part = temp.Store.GetPartPath(UpdateChannel.Stable, "1.1.0", release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, content.Take(500).ToArray());

            var handler = new RangeHandler(payload);
            var result = await Downloader(temp.Store, new HttpClient(handler)).DownloadAsync(Request(release, release.DownloadUrl), null, CancellationToken.None);

            Assert.IsTrue(result.Success, result.ErrorMessage);
            Assert.AreEqual(1, handler.Requests.Count);
            Assert.AreEqual(500L, handler.Requests[0].From);
            CollectionAssert.AreEqual(payload, File.ReadAllBytes(result.Package!.FilePath));
            Assert.IsFalse(File.Exists(part));
        }

        [TestMethod]
        public async Task ServerIgnoringRange_RestartsCleanlyFromZero()
        {
            using var temp = new TempStore();
            var payload = Payload();
            var release = Release();
            var meta = temp.Store.CreateMetadata(UpdateChannel.Stable, release, release.FileName);
            meta.TotalBytes = payload.Length;
            temp.Store.SaveMetadata(UpdateChannel.Stable, meta);
            var part = temp.Store.GetPartPath(UpdateChannel.Stable, "1.1.0", release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, payload.Take(500).ToArray());

            var handler = new RangeHandler(payload);
            handler.Intercept = _ =>
            {
                var full = handler.BuildResponse(null); // 200 OK ignoring the Range header
                return full;
            };

            var result = await Downloader(temp.Store, new HttpClient(handler)).DownloadAsync(Request(release, release.DownloadUrl), null, CancellationToken.None);

            Assert.IsTrue(result.Success, result.ErrorMessage);
            CollectionAssert.AreEqual(payload, File.ReadAllBytes(result.Package!.FilePath));
            Assert.AreEqual(payload.Length, new FileInfo(result.Package.FilePath).Length);
        }

        [TestMethod]
        public async Task AutoRoute_FallsBackToNextSource_AndResumesThePartialFile()
        {
            using var temp = new TempStore();
            var payload = Payload();
            var release = Release();
            var meta = temp.Store.CreateMetadata(UpdateChannel.Stable, release, release.FileName);
            meta.TotalBytes = payload.Length;
            temp.Store.SaveMetadata(UpdateChannel.Stable, meta);
            var part = temp.Store.GetPartPath(UpdateChannel.Stable, "1.1.0", release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, payload.Take(300).ToArray());

            const string bad = "https://bad.example/setup.exe";
            const string good = "https://good.example/setup.exe";
            var handler = new RangeHandler(payload);
            handler.Intercept = req =>
                req.RequestUri!.Host == "bad.example" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;
            var progress = new CollectingProgress();

            var result = await Downloader(temp.Store, new HttpClient(handler))
                .DownloadAsync(Request(release, bad, good), progress, CancellationToken.None);

            Assert.IsTrue(result.Success, result.ErrorMessage);
            CollectionAssert.AreEqual(payload, File.ReadAllBytes(result.Package!.FilePath));
            Assert.AreEqual(1 + ResumableUpdateDownloader.MaxRetriesPerSource, handler.Requests.Count(r => r.Url == bad));
            Assert.AreEqual(1, handler.Requests.Count(r => r.Url == good));
            Assert.AreEqual(300L, handler.Requests.First(r => r.Url == good).From);
            Assert.IsTrue(progress.Items.Any(p => p.Stage == UpdateDownloadStage.SwitchingSource && p.SourceIndex == 1));
        }

        [TestMethod]
        public async Task ChecksumMismatch_FailsAfterRetries_AndDiscardsPart()
        {
            using var temp = new TempStore();
            var payload = Payload();
            var release = Release(sha: new string('0', 64));
            var handler = new RangeHandler(payload);

            var result = await Downloader(temp.Store, new HttpClient(handler)).DownloadAsync(Request(release, release.DownloadUrl), null, CancellationToken.None);

            Assert.IsFalse(result.Success);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.AreEqual(1 + ResumableUpdateDownloader.MaxRetriesPerSource, handler.Requests.Count);
            Assert.IsNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, release));
            Assert.IsNull(temp.Store.TryGetPartial(UpdateChannel.Stable, release));
        }

        [TestMethod]
        public async Task InsufficientDiskSpace_AbortsWithoutTryingOtherSources()
        {
            using var temp = new TempStore();
            var payload = Payload();
            var release = Release();
            var handler = new RangeHandler(payload);

            var result = await Downloader(temp.Store, new HttpClient(handler), freeSpace: 0)
                .DownloadAsync(Request(release, release.DownloadUrl, "https://second.example/setup.exe"), null, CancellationToken.None);

            Assert.IsFalse(result.Success);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.AreEqual(1, handler.Requests.Count);
        }

        [TestMethod]
        public async Task SuccessfulNewPackage_RemovesPreviousVersionOnSameChannelOnly()
        {
            using var temp = new TempStore();
            var oldStable = Release("1.0.0");
            var oldPreview = Release("1.0.0", "preview");
            Complete(temp.Store, UpdateChannel.Stable, oldStable);
            Complete(temp.Store, UpdateChannel.Preview, oldPreview);

            var payload = Payload();
            var release = Release("1.1.0");
            var handler = new RangeHandler(payload);

            var result = await Downloader(temp.Store, new HttpClient(handler)).DownloadAsync(Request(release, release.DownloadUrl), null, CancellationToken.None);

            Assert.IsTrue(result.Success, result.ErrorMessage);
            Assert.IsNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, oldStable));
            Assert.IsNotNull(temp.Store.TryGetCompleted(UpdateChannel.Stable, release));
            Assert.IsNotNull(temp.Store.TryGetCompleted(UpdateChannel.Preview, oldPreview));
        }

        [TestMethod]
        public async Task CompletedPackage_IsReusedWithoutAnyNetworkCall()
        {
            using var temp = new TempStore();
            var payload = Payload();
            var release = Release();
            Complete(temp.Store, UpdateChannel.Stable, release);
            var handler = new RangeHandler(payload);

            var result = await Downloader(temp.Store, new HttpClient(handler)).DownloadAsync(Request(release, release.DownloadUrl), null, CancellationToken.None);

            Assert.IsTrue(result.Success, result.ErrorMessage);
            Assert.AreEqual(0, handler.Requests.Count);
            Assert.AreEqual("1.1.0", result.Package!.Release.Version);
        }

        [TestMethod]
        public async Task CanceledToken_ReturnsCanceledWithoutTouchingTheNetwork()
        {
            using var temp = new TempStore();
            var payload = Payload();
            var release = Release();
            var handler = new RangeHandler(payload);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var result = await Downloader(temp.Store, new HttpClient(handler)).DownloadAsync(Request(release, release.DownloadUrl), null, cts.Token);

            Assert.IsTrue(result.Canceled);
            Assert.IsFalse(result.Success);
            Assert.AreEqual(0, handler.Requests.Count);
        }

        private static void Complete(UpdatePackageStore store, UpdateChannel channel, ReleaseInfo release)
        {
            var content = new byte[] { 7, 7, 7 };
            var meta = store.CreateMetadata(channel, release, release.FileName);
            var part = store.GetPartPath(channel, release.Version, release.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllBytes(part, content);
            var pkg = store.MarkCompleted(channel, release.Version, release.FileName, meta);
            Assert.IsNotNull(pkg);
        }
    }
}
