using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ChannelRefreshTests
    {
        string _tempDir = "";
        M3UCacheService _cache = null!;
        PlaybackSettings _originalSettings = null!;

        [TestInitialize]
        public void Initialize()
        {
            _originalSettings = AppSettings.Current;
            var settings = new PlaybackSettings { EnableM3uCache = true, M3uCacheTtlHours = 12 };
            AppSettings.Current = settings;
            _tempDir = Path.Combine(Path.GetTempPath(), "srcbox-refresh-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _cache = new M3UCacheService(_tempDir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            AppSettings.Current = _originalSettings;
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        static string Playlist(string channelName) =>
            "#EXTM3U\n" +
            $"#EXTINF:-1 tvg-id=\"{channelName}\",{channelName}\n" +
            $"http://example.test/{channelName}.m3u8\n";

        static ChannelService CreateService(M3UCacheService cache) =>
            new ChannelService(new M3UParser(), null!, cache);

        static void AssertSingleChannel(List<LibmpvIptvClient.Models.Channel> channels, string expectedName)
        {
            Assert.AreEqual(1, channels.Count);
            Assert.AreEqual(expectedName, channels[0].Name);
        }

        [TestMethod]
        public async Task ForceRefresh_RemotePlaylist_BypassesAndReplacesWarmCache()
        {
            var body = Playlist("Alpha");
            await using var server = new LoopbackPlaylistServer(() => (200, body));
            var service = CreateService(_cache);

            var first = await service.LoadChannelsAsync(server.Url, true);
            AssertSingleChannel(first.channels, "Alpha");
            Assert.AreEqual(1, server.Requests);

            body = Playlist("Bravo");
            var cached = await service.LoadChannelsAsync(server.Url, true);
            AssertSingleChannel(cached.channels, "Alpha");
            Assert.AreEqual(1, server.Requests, "a normal load inside the TTL must use the cache");

            var refreshed = await service.LoadChannelsAsync(server.Url, true, forceRefresh: true);
            AssertSingleChannel(refreshed.channels, "Bravo");
            Assert.AreEqual(2, server.Requests, "force refresh must download even when the cache is fresh");

            var restartedService = CreateService(new M3UCacheService(_tempDir));
            var persisted = await restartedService.LoadChannelsAsync(server.Url, true);
            AssertSingleChannel(persisted.channels, "Bravo");
            Assert.AreEqual(2, server.Requests, "the refreshed playlist must replace the persisted cache");
        }

        [TestMethod]
        public async Task ForceRefresh_LocalPlaylist_BypassesAndReplacesWarmCache()
        {
            var path = Path.Combine(_tempDir, "local-playlist.m3u");
            await File.WriteAllTextAsync(path, Playlist("LocalOne"));
            var service = CreateService(_cache);

            var first = await service.LoadChannelsAsync(path, true);
            AssertSingleChannel(first.channels, "LocalOne");

            await File.WriteAllTextAsync(path, Playlist("LocalTwo"));
            var cached = await service.LoadChannelsAsync(path, true);
            AssertSingleChannel(cached.channels, "LocalOne");

            var refreshed = await service.LoadChannelsAsync(path, true, forceRefresh: true);
            AssertSingleChannel(refreshed.channels, "LocalTwo");

            var restartedService = CreateService(new M3UCacheService(_tempDir));
            var persisted = await restartedService.LoadChannelsAsync(path, true);
            AssertSingleChannel(persisted.channels, "LocalTwo");
        }

        [TestMethod]
        public async Task ForceRefresh_FailedDownload_KeepsLastGoodCache()
        {
            var status = 200;
            var body = Playlist("Stable");
            await using var server = new LoopbackPlaylistServer(() => (status, body));
            var service = CreateService(_cache);

            var first = await service.LoadChannelsAsync(server.Url, true);
            AssertSingleChannel(first.channels, "Stable");
            Assert.AreEqual(1, server.Requests);

            status = 503;
            body = "Service unavailable";
            var failed = await service.LoadChannelsAsync(server.Url, true, forceRefresh: true);
            Assert.AreEqual(0, failed.channels.Count);
            Assert.AreEqual(2, server.Requests);

            var restartedService = CreateService(new M3UCacheService(_tempDir));
            var fallback = await restartedService.LoadChannelsAsync(server.Url, true);
            AssertSingleChannel(fallback.channels, "Stable");
            Assert.AreEqual(2, server.Requests, "a failed refresh must not invalidate the last good cache");
        }

        [TestMethod]
        public async Task ExpiredCache_WhenRefreshFails_FallsBackToLastGoodChannels()
        {
            var failGet = false;
            var body = Playlist("Stable");
            await using var server = new LoopbackPlaylistServer(
                method => method == "HEAD"
                    ? (200, "")
                    : failGet ? (404, "missing") : (200, body),
                method => method == "HEAD" ? "\"v2\"" : null);
            var service = CreateService(_cache);

            var first = await service.LoadChannelsAsync(server.Url, true);
            AssertSingleChannel(first.channels, "Stable");

            // Force the cached entry past its TTL so the next normal load performs HEAD + GET.
            AppSettings.Current.M3uCacheTtlHours = -1;
            failGet = true;
            var fallback = await service.LoadChannelsAsync(server.Url, true);

            AssertSingleChannel(fallback.channels, "Stable");
            var (lastGood, fromCache, _) = await _cache.LoadLastGoodCacheAsync(server.Url);
            Assert.IsTrue(fromCache);
            AssertSingleChannel(lastGood!, "Stable");
        }

        sealed class LoopbackPlaylistServer : IAsyncDisposable
        {
            readonly TcpListener _listener;
            readonly CancellationTokenSource _cts = new CancellationTokenSource();
            readonly Func<string, (int Status, string Body)> _responder;
            readonly Func<string, string?>? _etag;
            readonly Task _acceptLoop;
            int _requests;

            public int Requests => Volatile.Read(ref _requests);
            public string Url { get; }

            public LoopbackPlaylistServer(Func<(int Status, string Body)> responder)
                : this(_ => responder(), null)
            {
            }

            public LoopbackPlaylistServer(Func<string, (int Status, string Body)> responder, Func<string, string?>? etag = null)
            {
                _responder = responder;
                _etag = etag;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                Url = $"http://127.0.0.1:{port}/playlist.m3u";
                _acceptLoop = Task.Run(AcceptLoopAsync);
            }

            async Task AcceptLoopAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (SocketException) { break; }
                    catch (ObjectDisposedException) { break; }

                    using (client)
                    {
                        try { await RespondAsync(client).ConfigureAwait(false); }
                        catch (IOException) { }
                        catch (SocketException) { }
                        catch (OperationCanceledException) { }
                    }
                }
            }

            async Task RespondAsync(TcpClient client)
            {
                var stream = client.GetStream();
                var requestBuffer = new byte[4096];
                var received = 0;
                var headers = "";
                while (received < requestBuffer.Length)
                {
                    var read = await stream.ReadAsync(
                        requestBuffer.AsMemory(received, requestBuffer.Length - received),
                        _cts.Token).ConfigureAwait(false);
                    if (read == 0) return;
                    received += read;
                    headers = Encoding.ASCII.GetString(requestBuffer, 0, received);
                    if (headers.Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                }

                var firstLineEnd = headers.IndexOf("\r\n", StringComparison.Ordinal);
                var requestLine = firstLineEnd > 0 ? headers.Substring(0, firstLineEnd) : headers;
                var method = requestLine.Split(' ')[0];
                var (status, body) = _responder(method);
                var bodyBytes = Encoding.UTF8.GetBytes(body);
                var reason = status == 200 ? "OK" : status == 404 ? "Not Found" : "Service Unavailable";
                var etagLine = _etag?.Invoke(method);
                var headersText =
                    $"HTTP/1.1 {status} {reason}\r\n" +
                    "Content-Type: application/vnd.apple.mpegurl; charset=utf-8\r\n" +
                    (string.IsNullOrEmpty(etagLine) ? "" : $"ETag: {etagLine}\r\n") +
                    $"Content-Length: {bodyBytes.Length}\r\n" +
                    "Connection: close\r\n\r\n";
                var headerBytes = Encoding.ASCII.GetBytes(headersText);
                Interlocked.Increment(ref _requests);
                await stream.WriteAsync(headerBytes, _cts.Token).ConfigureAwait(false);
                await stream.WriteAsync(bodyBytes, _cts.Token).ConfigureAwait(false);
                await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
            }

            public async ValueTask DisposeAsync()
            {
                _cts.Cancel();
                _listener.Stop();
                try { await _acceptLoop.ConfigureAwait(false); } catch { }
                _cts.Dispose();
            }
        }
    }
}
