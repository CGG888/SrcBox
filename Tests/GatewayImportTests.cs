using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class GatewayPlaylistClientTests
    {
        private const string Origin = "http://192.168.1.10:5140";
        private const string OmniOrigin = "http://192.168.1.10:8080";
        private static readonly Uri Playlist = new Uri(Origin + "/playlist.m3u");
        private static readonly Uri OmniPlaylist = new Uri(OmniOrigin + "/iptv.m3u");

        private const string RtpPlaylistBody =
            "#EXTM3U x-tvg-url=\"http://192.168.1.10:5140/epg.xml?v=3&x=a%3Db&r2h-token=leak\"\n" +
            "#EXTINF:-1 tvg-id=\"one\" group-title=\"News\" catchup=\"default\" catchup-source=\"http://192.168.1.10:5140/playback?playseek={utc:YmdHMS}-{utcend:YmdHMS}&r2h-token=leak&fcc=1\",One\n" +
            "http://192.168.1.10:5140/rtp/239.0.0.1:5000?r2h-token=leak&fcc=1\n" +
            "#EXTINF:-1,Third Party\n" +
            "http://cdn.example/live?r2h-token=third&x=1\n";

        private const string OmniPlaylistBody =
            "#EXTM3U x-tvg-url=\"http://192.168.1.10:8080/epg.xml?v=42&admin_token=leak&r2h-token=leak2\"\n" +
            "#EXTINF:-1 tvg-id=\"one\" group-title=\"Omni\",One\n" +
            "http://192.168.1.10:8080/http/239.0.0.1:5000?admin_token=leak&r2h-token=leak2&x=1\n" +
            "#EXTINF:-1,Third Party\n" +
            "http://cdn.example/live?admin_token=third&r2h-token=third&x=1\n";

        private static GatewayBinding RtpBinding(string? protectedToken = null, string origin = Origin, bool requiresCredential = false)
            => new GatewayBinding
            {
                Type = GatewayType.Rtp2Httpd,
                Origin = origin,
                ProtectedToken = protectedToken,
                RequiresCredential = requiresCredential
            };

        private static (GatewayPlaylistClient Client, StubHttpMessageHandler Handler, GatewayHttpClient Http) Create(
            Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            var handler = new StubHttpMessageHandler(responder);
            var http = new GatewayHttpClient(handler);
            return (new GatewayPlaylistClient(http), handler, http);
        }

        private static (GatewayPlaylistClient Client, StubHttpMessageHandler Handler, GatewayHttpClient Http) CreateAsync(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            var handler = new StubHttpMessageHandler(responder);
            var http = new GatewayHttpClient(handler);
            return (new GatewayPlaylistClient(http), handler, http);
        }

        [TestMethod]
        public async Task FetchAsync_WithoutBinding_SendsUnsignedRequestAndSanitizesParsedPlaylist()
        {
            var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(RtpPlaylistBody));
            using var _ = client;
            using var __ = http;

            var fetch = await client.FetchAsync(null, Playlist, CancellationToken.None);

            Assert.IsTrue(fetch.Success);
            Assert.AreEqual(GatewayPlaylistFailure.None, fetch.Failure);
            CollectionAssert.AreEqual(new[] { Origin + "/playlist.m3u" }, handler.RequestedUris);
            Assert.AreEqual(2, fetch.Channels.Count);
            Assert.AreEqual("http://192.168.1.10:5140/epg.xml?v=3&x=a%3Db", fetch.SafeTvgUrl);
            Assert.IsFalse(fetch.SafeTvgUrl.Contains("r2h-token"), fetch.SafeTvgUrl);
            Assert.IsFalse(fetch.SafeTvgUrl.Contains("leak"), fetch.SafeTvgUrl);

            var first = fetch.Channels[0];
            Assert.AreEqual("One", first.Name);
            Assert.AreEqual(Origin + "/rtp/239.0.0.1:5000?fcc=1", first.Sources[0].Url);
            Assert.AreSame(first.Tag, first.Sources[0]);
            Assert.AreEqual(Origin + "/rtp/239.0.0.1:5000?fcc=1", first.Tag!.Url);
            Assert.AreEqual(
                Origin + "/playback?playseek={utc:YmdHMS}-{utcend:YmdHMS}&fcc=1",
                first.CatchupSource);
            Assert.AreEqual("default", first.Catchup);
            Assert.IsFalse(first.CatchupSource.Contains("r2h-token"), first.CatchupSource);
            Assert.IsFalse(first.Sources[0].Url.Contains("leak"), first.Sources[0].Url);

            var thirdParty = fetch.Channels[1];
            Assert.AreEqual("Third Party", thirdParty.Name);
            Assert.AreEqual("http://cdn.example/live?r2h-token=third&x=1", thirdParty.Sources[0].Url);
            Assert.AreEqual("http://cdn.example/live?r2h-token=third&x=1", thirdParty.Sources[0].Url);
            Assert.AreSame(thirdParty.Tag, thirdParty.Sources[0]);
        }

        [TestMethod]
        public async Task FetchAsync_WithProtectedToken_SignsEncodedTokenIntoRequest()
        {
            const string token = "a&b=c#d e中";
            var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(
                "#EXTM3U\n#EXTINF:-1,Same Origin\nhttp://192.168.1.10:5140/live?r2h-token=old&x=1\n"));
            using var _ = client;
            using var __ = http;

            var fetch = await client.FetchAsync(
                RtpBinding(GatewayCredentialCodec.Protect(token), requiresCredential: true),
                Playlist,
                CancellationToken.None);

            Assert.IsTrue(fetch.Success);
            Assert.AreEqual(1, handler.RequestedUris.Count);
            Assert.AreEqual(Origin + "/playlist.m3u?r2h-token=" + Uri.EscapeDataString(token), handler.RequestedUris[0]);
            Assert.IsFalse(handler.RequestedUris[0].Contains(token), handler.RequestedUris[0]);
            Assert.IsFalse(handler.RequestedUris[0].Contains("#d"), handler.RequestedUris[0]);
            Assert.AreEqual(Origin + "/live?x=1", fetch.Channels[0].Sources[0].Url);
            Assert.AreEqual("", fetch.SafeTvgUrl);
        }

        [TestMethod]
        public async Task FetchAsync_WithOptionalMissingToken_ProceedsAnonymously()
        {
            var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(
                "#EXTM3U\n#EXTINF:-1,One\nhttp://192.168.1.10:5140/live?x=1\n"));
            using var _ = client;
            using var __ = http;

            var fetch = await client.FetchAsync(RtpBinding(protectedToken: null), Playlist, CancellationToken.None);

            Assert.IsTrue(fetch.Success);
            CollectionAssert.AreEqual(new[] { Origin + "/playlist.m3u" }, handler.RequestedUris);
            Assert.AreEqual(Origin + "/live?x=1", fetch.Channels[0].Sources[0].Url);
        }

        [TestMethod]
        public async Task FetchAsync_WithRequiredButMissingToken_ReturnsCredentialMissingWithoutRequest()
        {
            var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(RtpPlaylistBody));
            using var _ = client;
            using var __ = http;

            foreach (var missing in new[] { null, "" })
            {
                var fetch = await client.FetchAsync(RtpBinding(missing, requiresCredential: true), Playlist, CancellationToken.None);
                Assert.AreEqual(GatewayPlaylistFailure.CredentialMissing, fetch.Failure);
                Assert.IsFalse(fetch.Success);
                Assert.AreEqual(0, fetch.Channels.Count);
                Assert.AreEqual("", fetch.SafeTvgUrl);
            }
            Assert.AreEqual(0, handler.RequestedUris.Count);
        }

        [TestMethod]
        public async Task FetchAsync_WithInvalidCiphertextOrMismatchedBindingOrigin_FailsBeforeRequest()
        {
            var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(RtpPlaylistBody));
            using var _ = client;
            using var __ = http;

            var invalid = await client.FetchAsync(RtpBinding("sb-gw-v1:AAAA"), Playlist, CancellationToken.None);
            Assert.AreEqual(GatewayPlaylistFailure.CredentialInvalid, invalid.Failure);
            Assert.IsFalse(invalid.Success);

            var plaintextToken = await client.FetchAsync(RtpBinding("raw-plain-token"), Playlist, CancellationToken.None);
            Assert.AreEqual(GatewayPlaylistFailure.CredentialInvalid, plaintextToken.Failure);

            foreach (var wrongOrigin in new[] { "http://192.168.1.10:5141", "https://192.168.1.10:5140", "http://example.com", "not-an-origin", "" })
            {
                var mismatch = await client.FetchAsync(
                    RtpBinding(GatewayCredentialCodec.Protect("valid-token"), origin: wrongOrigin),
                    Playlist,
                    CancellationToken.None);
                Assert.AreEqual(GatewayPlaylistFailure.CredentialInvalid, mismatch.Failure, wrongOrigin);
                Assert.IsFalse(mismatch.Success, wrongOrigin);
            }

            Assert.AreEqual(0, handler.RequestedUris.Count);
        }

        [TestMethod]
        public async Task FetchAsync_RejectsNullUriAndOmniBinding()
        {
            var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(RtpPlaylistBody));
            using var _ = client;
            using var __ = http;

            await Assert.ThrowsExceptionAsync<ArgumentNullException>(
                () => client.FetchAsync(null, null!, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => client.FetchAsync(
                    new GatewayBinding { Type = GatewayType.OmniIptvEngine, Origin = Origin },
                    Playlist,
                    CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => client.FetchAsync(
                    new GatewayBinding { Type = (GatewayType)999, Origin = Origin },
                    Playlist,
                    CancellationToken.None));

            Assert.AreEqual(0, handler.RequestedUris.Count);
        }

        [TestMethod]
        public async Task FetchAsync_MapsHttpAccessAndContentFailures()
        {
            var token = GatewayCredentialCodec.Protect("valid-token");
            var cases = new List<(HttpStatusCode Status, string Body, string MediaType, GatewayBinding? Binding, GatewayPlaylistFailure Expected)>
            {
                (HttpStatusCode.Unauthorized, "", "text/plain", null, GatewayPlaylistFailure.CredentialMissing),
                (HttpStatusCode.Forbidden, "", "text/plain", null, GatewayPlaylistFailure.CredentialMissing),
                (HttpStatusCode.Unauthorized, "", "text/plain", RtpBinding(token), GatewayPlaylistFailure.CredentialRejected),
                (HttpStatusCode.Forbidden, "", "text/plain", RtpBinding(token), GatewayPlaylistFailure.CredentialRejected),
                (HttpStatusCode.Unauthorized, "", "text/plain", RtpBinding(requiresCredential: true), GatewayPlaylistFailure.CredentialMissing),
                (HttpStatusCode.InternalServerError, "error", "text/plain", null, GatewayPlaylistFailure.HttpError),
                (HttpStatusCode.NotFound, "not found", "text/plain", RtpBinding(token), GatewayPlaylistFailure.HttpError),
                (HttpStatusCode.BadGateway, "", "text/plain", null, GatewayPlaylistFailure.HttpError),
                (HttpStatusCode.OK, "<html>login</html>", "text/html", null, GatewayPlaylistFailure.InvalidPlaylist),
                (HttpStatusCode.OK, "", "audio/x-mpegurl", null, GatewayPlaylistFailure.InvalidPlaylist),
                (HttpStatusCode.OK, "#EXTM3U\n#EXTINF:-1,NoUrl\n", "audio/x-mpegurl", null, GatewayPlaylistFailure.EmptyPlaylist),
                (HttpStatusCode.OK, "just some plain text\n", "audio/x-mpegurl", null, GatewayPlaylistFailure.InvalidPlaylist)
            };

            foreach (var c in cases)
            {
                var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(c.Body, c.Status, c.MediaType));
                using var _ = client;
                using var __ = http;

                var fetch = await client.FetchAsync(c.Binding, Playlist, CancellationToken.None);

                Assert.AreEqual(c.Expected, fetch.Failure, c.Status + " " + c.MediaType);
                Assert.IsFalse(fetch.Success);
                Assert.AreEqual(0, fetch.Channels.Count, "Failure results must not leak channels: " + c.Expected);
                Assert.AreEqual("", fetch.SafeTvgUrl);
                Assert.AreEqual(c.Binding?.RequiresCredential == true ? 0 : 1, handler.RequestedUris.Count,
                    c.Status + " token present=" + (c.Binding?.ProtectedToken != null));
            }
        }

        [TestMethod]
        public async Task FetchAsync_MapsTransportTimeoutCancellationAndSizeLimitFailures()
        {
            using (var offline = new GatewayHttpClient(new StubHttpMessageHandler(_ => throw new HttpRequestException("offline"))))
            using (var client = new GatewayPlaylistClient(offline))
            {
                var fetch = await client.FetchAsync(null, Playlist, CancellationToken.None);
                Assert.AreEqual(GatewayPlaylistFailure.Unreachable, fetch.Failure);
            }

            using (var io = new GatewayHttpClient(new StubHttpMessageHandler(_ => throw new IOException("reset"))))
            using (var client = new GatewayPlaylistClient(io))
            {
                var fetch = await client.FetchAsync(null, Playlist, CancellationToken.None);
                Assert.AreEqual(GatewayPlaylistFailure.Unreachable, fetch.Failure);
            }

            var (timeoutClient, timeoutHandler, timeoutHttp) = CreateAsync(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return StubHttpMessageHandler.Text(RtpPlaylistBody);
            });
            using (timeoutClient)
            using (timeoutHttp)
            {
                var fetch = await timeoutClient.FetchAsync(null, Playlist, CancellationToken.None, timeoutMs: 80);
                Assert.AreEqual(GatewayPlaylistFailure.Timeout, fetch.Failure, string.Join(",", timeoutHandler.RequestedUris));
            }

            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var (cancelClient, cancelHandler, cancelHttp) = CreateAsync(async (_, ct) =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return StubHttpMessageHandler.Text(RtpPlaylistBody);
            });
            using (cancelClient)
            using (cancelHttp)
            using (var cts = new CancellationTokenSource())
            {
                var pending = cancelClient.FetchAsync(null, Playlist, cts.Token, timeoutMs: 5000);
                await started.Task;
                cts.Cancel();
                var fetch = await pending;
                Assert.AreEqual(GatewayPlaylistFailure.Cancelled, fetch.Failure);
                Assert.AreEqual(1, cancelHandler.RequestedUris.Count);
            }

            var (largeClient, largeHandler, largeHttp) = Create(_ =>
            {
                var response = StubHttpMessageHandler.Text(RtpPlaylistBody);
                response.Content.Headers.ContentLength = 9L * 1024 * 1024;
                return response;
            });
            using (largeClient)
            using (largeHttp)
            {
                var fetch = await largeClient.FetchAsync(null, Playlist, CancellationToken.None);
                Assert.AreEqual(GatewayPlaylistFailure.ResponseTooLarge, fetch.Failure);
                Assert.AreEqual(1, largeHandler.RequestedUris.Count);
            }
        }

        [TestMethod]
        public async Task FetchOmniAsync_NeverSendsCredentialsAndStripsBothTokenNamesOnItsOrigin()
        {
            var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(OmniPlaylistBody));
            using var _ = client;
            using var __ = http;

            var fetch = await client.FetchOmniAsync(OmniPlaylist, CancellationToken.None);

            Assert.IsTrue(fetch.Success);
            CollectionAssert.AreEqual(new[] { OmniOrigin + "/iptv.m3u" }, handler.RequestedUris);
            Assert.AreEqual("http://192.168.1.10:8080/epg.xml?v=42", fetch.SafeTvgUrl);
            Assert.AreEqual(2, fetch.Channels.Count);

            var first = fetch.Channels[0];
            Assert.AreEqual("http://192.168.1.10:8080/http/239.0.0.1:5000?x=1", first.Sources[0].Url);
            Assert.AreSame(first.Tag, first.Sources[0]);
            Assert.AreEqual("http://192.168.1.10:8080/http/239.0.0.1:5000?x=1", first.Tag!.Url);

            var thirdParty = fetch.Channels[1];
            Assert.AreEqual("http://cdn.example/live?admin_token=third&r2h-token=third&x=1", thirdParty.Sources[0].Url);
            Assert.AreEqual("http://cdn.example/live?admin_token=third&r2h-token=third&x=1", thirdParty.Sources[0].Url);
        }

        [TestMethod]
        public async Task FetchOmniAsync_MapsHttpAndContentFailures()
        {
            var cases = new List<(HttpStatusCode Status, string Body, string MediaType, GatewayPlaylistFailure Expected)>
            {
                (HttpStatusCode.Unauthorized, "", "text/plain", GatewayPlaylistFailure.AccessDenied),
                (HttpStatusCode.Forbidden, "", "text/plain", GatewayPlaylistFailure.AccessDenied),
                (HttpStatusCode.InternalServerError, "error", "text/plain", GatewayPlaylistFailure.HttpError),
                (HttpStatusCode.NotFound, "not found", "text/plain", GatewayPlaylistFailure.HttpError),
                (HttpStatusCode.OK, "<html>login</html>", "text/html", GatewayPlaylistFailure.InvalidPlaylist),
                (HttpStatusCode.OK, "", "audio/x-mpegurl", GatewayPlaylistFailure.InvalidPlaylist),
                (HttpStatusCode.OK, "#EXTM3U\n#EXTINF:-1,NoUrl\n", "audio/x-mpegurl", GatewayPlaylistFailure.EmptyPlaylist)
            };

            foreach (var c in cases)
            {
                var (client, handler, http) = Create(_ => StubHttpMessageHandler.Text(c.Body, c.Status, c.MediaType));
                using var _ = client;
                using var __ = http;

                var fetch = await client.FetchOmniAsync(OmniPlaylist, CancellationToken.None);

                Assert.AreEqual(c.Expected, fetch.Failure, c.Status + " " + c.MediaType);
                Assert.IsFalse(fetch.Success);
                Assert.AreEqual(0, fetch.Channels.Count);
                Assert.AreEqual("", fetch.SafeTvgUrl);
                Assert.AreEqual(OmniOrigin + "/iptv.m3u", handler.RequestedUris.Single());
            }
        }

        [TestMethod]
        public async Task FetchOmniAsync_MapsTransportAndSizeFailures()
        {
            using (var offline = new GatewayHttpClient(new StubHttpMessageHandler(_ => throw new HttpRequestException("offline"))))
            using (var offlineClient = new GatewayPlaylistClient(offline))
            {
                Assert.AreEqual(GatewayPlaylistFailure.Unreachable,
                    (await offlineClient.FetchOmniAsync(OmniPlaylist, CancellationToken.None)).Failure);
            }

            var (timeoutClient, _, timeoutHttp) = CreateAsync(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return StubHttpMessageHandler.Text(OmniPlaylistBody);
            });
            using (timeoutClient)
            using (timeoutHttp)
            {
                Assert.AreEqual(GatewayPlaylistFailure.Timeout,
                    (await timeoutClient.FetchOmniAsync(OmniPlaylist, CancellationToken.None, timeoutMs: 80)).Failure);
            }

            var (largeClient, _, largeHttp) = Create(_ =>
            {
                var response = StubHttpMessageHandler.Text(OmniPlaylistBody);
                response.Content.Headers.ContentLength = 9L * 1024 * 1024;
                return response;
            });
            using (largeClient)
            using (largeHttp)
            {
                Assert.AreEqual(GatewayPlaylistFailure.ResponseTooLarge,
                    (await largeClient.FetchOmniAsync(OmniPlaylist, CancellationToken.None)).Failure);
            }

            var (nullClient, _, nullHttp) = Create(_ => StubHttpMessageHandler.Text(OmniPlaylistBody));
            using var _ = nullClient;
            using var __ = nullHttp;
            await Assert.ThrowsExceptionAsync<ArgumentNullException>(
                () => nullClient.FetchOmniAsync(null!, CancellationToken.None));
        }
    }

    [TestClass]
    public class GatewaySourceImportServiceTests
    {
        private const string Origin = "http://192.168.1.10:5140";
        private const string OmniOrigin = "http://192.168.1.10:8080";
        private static readonly Uri RtpPlaylist = new Uri(Origin + "/playlist.m3u");
        private static readonly Uri OmniPlaylist = new Uri(OmniOrigin + "/iptv.m3u");

        private const string ValidRtpBody =
            "#EXTM3U x-tvg-url=\"http://192.168.1.10:5140/epg.xml?token=r2h-token&v=1\"\n" +
            "#EXTINF:-1,One\n" +
            "http://192.168.1.10:5140/live?x=1\n";

        private static async Task<T> WithFreshSettings<T>(Action<PlaybackSettings>? configure, Func<PlaybackSettings, Task<T>> action)
        {
            var original = AppSettings.Current;
            var settings = new PlaybackSettings();
            configure?.Invoke(settings);
            AppSettings.Current = settings;
            try
            {
                return await action(settings);
            }
            finally
            {
                AppSettings.Current = original;
            }
        }

        private static (GatewaySourceImportService Service, StubHttpMessageHandler Handler, GatewayHttpClient Http, GatewayPlaylistClient Client) Create(
            Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            var handler = new StubHttpMessageHandler(responder);
            var http = new GatewayHttpClient(handler);
            var client = new GatewayPlaylistClient(http);
            return (new GatewaySourceImportService(client), handler, http, client);
        }

        private static (GatewaySourceImportService Service, StubHttpMessageHandler Handler, GatewayHttpClient Http, GatewayPlaylistClient Client) CreateAsync(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            var handler = new StubHttpMessageHandler(responder);
            var http = new GatewayHttpClient(handler);
            var client = new GatewayPlaylistClient(http);
            return (new GatewaySourceImportService(client), handler, http, client);
        }

        private static M3uSource ExistingRtpSource() => new M3uSource
        {
            Id = "existing-rtp",
            Name = "Existing",
            Url = RtpPlaylist.AbsoluteUri,
            Gateway = new GatewayBinding { Type = GatewayType.Rtp2Httpd, Origin = Origin },
            IsSelected = false
        };

        private static M3uSource ExistingOmniSource() => new M3uSource
        {
            Id = "existing-omni",
            Name = "Existing Omni",
            Url = OmniPlaylist.AbsoluteUri,
            Gateway = new GatewayBinding { Type = GatewayType.OmniIptvEngine, Origin = OmniOrigin },
            IsSelected = false
        };

        [TestMethod]
        public async Task ImportAsync_NameRequired_ReturnsBeforeAnyRequestOrSettingsAccess()
        {
            var (service, handler, http, client) = Create(_ => StubHttpMessageHandler.Text(ValidRtpBody));
            using var _ = client;
            using var __ = http;

            await WithFreshSettings<int>(null, async settings =>
            {
                foreach (var name in new[] { null, "", "   ", "\t\r\n" })
                {
                    var result = await service.ImportAsync(GatewayType.Rtp2Httpd, RtpPlaylist, name, null, CancellationToken.None);
                    Assert.AreEqual(GatewayImportOutcome.NameRequired, result.Outcome);
                    Assert.IsFalse(result.Success);
                    Assert.IsNull(result.Source);
                    Assert.AreEqual(0, result.ChannelCount);
                }
                Assert.AreEqual(0, settings.SavedSources.Count);
                return 0;
            });

            Assert.AreEqual(0, handler.RequestedUris.Count);
        }

        [TestMethod]
        public async Task ImportAsync_InvalidRequest_RejectsUnsafeOrMismatchedPlaylistUrisBeforeRequest()
        {
            var (service, handler, http, client) = Create(_ => StubHttpMessageHandler.Text(ValidRtpBody));
            using var _ = client;
            using var __ = http;

            await WithFreshSettings<int>(null, async settings =>
            {
                var invalidCases = new (GatewayType Type, Uri? Uri)[ ]
                {
                    (GatewayType.Rtp2Httpd, null),
                    (GatewayType.Rtp2Httpd, OmniPlaylist),
                    (GatewayType.OmniIptvEngine, RtpPlaylist),
                    (GatewayType.Rtp2Httpd, new Uri(Origin + "/playlist.m3u?x=1")),
                    (GatewayType.Rtp2Httpd, new Uri(Origin + "/playlist.m3u#frag")),
                    (GatewayType.Rtp2Httpd, new Uri("http://192.168.1.10:5140/other.m3u")),
                    (GatewayType.Rtp2Httpd, new Uri("http://192.168.1.10:5140/PLAYLIST.M3U")),
                    (GatewayType.Rtp2Httpd, new Uri("https://192.168.1.10:5140/playlist.m3u/")),
                    (GatewayType.OmniIptvEngine, new Uri(OmniOrigin + "/iptv.m3u?admin_token=x")),
                    (GatewayType.OmniIptvEngine, new Uri(OmniOrigin + "/index.m3u")),
                    (GatewayType.Rtp2Httpd, new Uri("ftp://192.168.1.10:5140/playlist.m3u")),
                    (GatewayType.Rtp2Httpd, new Uri("http://user:pass@192.168.1.10:5140/playlist.m3u")),
                    (GatewayType.Rtp2Httpd, new Uri("http://user@192.168.1.10:5140/playlist.m3u")),
                    ((GatewayType)999, OmniPlaylist)
                };

                foreach (var c in invalidCases)
                {
                    var result = await service.ImportAsync(c.Type, c.Uri!, "Valid Name", "token", CancellationToken.None);
                    Assert.AreEqual(GatewayImportOutcome.InvalidRequest, result.Outcome,
                        c.Type + " " + (c.Uri == null ? "<null>" : c.Uri.OriginalString));
                    Assert.IsFalse(result.Success);
                    Assert.IsNull(result.Source);
                    Assert.AreEqual(0, result.ChannelCount);
                }
                Assert.AreEqual(0, settings.SavedSources.Count);
                return 0;
            });

            Assert.AreEqual(0, handler.RequestedUris.Count);
        }

        [TestMethod]
        public async Task ImportAsync_AlreadyImported_ReturnsExistingSourceWithoutNetworkOrDisk()
        {
            var existing = ExistingRtpSource();
            var existingOmni = ExistingOmniSource();
            var (service, handler, http, client) = Create(_ => throw new InvalidOperationException("No HTTP request is expected"));
            using var _ = client;
            using var __ = http;

            await WithFreshSettings<int>(settings =>
            {
                settings.SavedSources.Add(existing);
                settings.SavedSources.Add(existingOmni);
            }, async settings =>
            {
                var rtp = await service.ImportAsync(GatewayType.Rtp2Httpd, RtpPlaylist, "Name", "transient-token", CancellationToken.None);
                Assert.AreEqual(GatewayImportOutcome.AlreadyImported, rtp.Outcome);
                Assert.IsFalse(rtp.Success);
                Assert.AreSame(existing, rtp.Source);
                Assert.AreEqual(0, rtp.ChannelCount);

                var omni = await service.ImportAsync(GatewayType.OmniIptvEngine, OmniPlaylist, "Name", "transient-token", CancellationToken.None);
                Assert.AreEqual(GatewayImportOutcome.AlreadyImported, omni.Outcome);
                Assert.IsFalse(omni.Success);
                Assert.AreSame(existingOmni, omni.Source);
                Assert.AreEqual(0, omni.ChannelCount);

                Assert.AreEqual(2, settings.SavedSources.Count);
                return 0;
            });

            Assert.AreEqual(0, handler.RequestedUris.Count);
        }

        [TestMethod]
        public async Task ImportAsync_ManualSourceWithSameUrl_IsUpgradedAndCanRollback()
        {
            var manual = new M3uSource
            {
                Id = "manual-existing", Name = "My manual source",
                Url = RtpPlaylist.AbsoluteUri, EpgUrl = "http://epg.example/guide.xml",
                IsSelected = true, LastChannelKey = "channel-7"
            };
            var (service, _, http, client) = Create(_ => StubHttpMessageHandler.Text(ValidRtpBody));
            using var _ = client;
            using var __ = http;

            await WithFreshSettings<int>(settings => settings.SavedSources.Add(manual), async settings =>
            {
                var result = await service.ImportAsync(GatewayType.Rtp2Httpd, RtpPlaylist, "Ignored new name", "transient-token", CancellationToken.None);

                Assert.AreEqual(GatewayImportOutcome.Imported, result.Outcome);
                Assert.AreSame(manual, result.Source);
                Assert.AreEqual(1, settings.SavedSources.Count);
                Assert.AreEqual("manual-existing", manual.Id);
                Assert.AreEqual("My manual source", manual.Name);
                Assert.AreEqual(RtpPlaylist.AbsoluteUri, manual.Url);
                Assert.AreEqual("http://192.168.1.10:5140/epg.xml?token=r2h-token&v=1", manual.EpgUrl);
                Assert.IsTrue(manual.IsSelected);
                Assert.AreEqual("channel-7", manual.LastChannelKey);
                Assert.AreEqual(GatewayType.Rtp2Httpd, manual.Gateway!.Type);
                Assert.IsTrue(manual.Gateway.RequiresCredential);
                Assert.IsFalse(string.IsNullOrEmpty(manual.Gateway.ProtectedToken));

                Assert.IsTrue(service.Rollback(manual));
                Assert.AreEqual(1, settings.SavedSources.Count);
                Assert.AreSame(manual, settings.SavedSources[0]);
                Assert.IsNull(manual.Gateway);
                Assert.AreEqual("My manual source", manual.Name);
                return 0;
            });
        }

        [TestMethod]
        public async Task ImportAsync_AlreadyImported_MatchesCanonicalEquivalentSavedUrlWithLegacyToken()
        {
            var (service, handler, http, client) = Create(_ => throw new InvalidOperationException("No HTTP request is expected"));
            using var _ = client;
            using var __ = http;

            foreach (var savedUrl in new[]
            {
                Origin + "/playlist.m3u?r2h-token=legacy-secret",
                "HTTP://192.168.1.10:5140/playlist.m3u"
            })
            {
                Assert.AreEqual(
                    GatewaySourceImportService.CanonicalSourceKey(RtpPlaylist.AbsoluteUri),
                    GatewaySourceImportService.CanonicalSourceKey(savedUrl),
                    "Canonical key mismatch for " + savedUrl);
                await WithFreshSettings<int>(settings =>
                {
                    settings.SavedSources.Add(new M3uSource
                    {
                        Id = "existing", Name = "Existing", Url = savedUrl,
                        Gateway = new GatewayBinding { Type = GatewayType.Rtp2Httpd, Origin = Origin }
                    });
                }, async settings =>
                {
                    var result = await service.ImportAsync(GatewayType.Rtp2Httpd, RtpPlaylist, "Name", null, CancellationToken.None);
                    Assert.AreEqual(GatewayImportOutcome.AlreadyImported, result.Outcome, savedUrl);
                    Assert.AreEqual("existing", result.Source!.Id);
                    Assert.AreEqual(1, settings.SavedSources.Count);
                    return 0;
                });
            }

            Assert.AreEqual(0, handler.RequestedUris.Count);
        }

        [TestMethod]
        public void CanonicalSourceKey_KeepsNonCredentialQueryAndPathCaseButIgnoresGatewayTokens()
        {
            const string baseUrl = Origin + "/playlist.m3u";

            Assert.AreEqual(baseUrl + "?v=1",
                GatewaySourceImportService.CanonicalSourceKey(baseUrl + "?v=1&r2h-token=secret"));
            Assert.AreEqual(baseUrl + "?v=1",
                GatewaySourceImportService.CanonicalSourceKey(baseUrl + "?r2h-token=secret&v=1"));
            Assert.AreEqual(baseUrl + "?v=1",
                GatewaySourceImportService.CanonicalSourceKey(baseUrl + "?admin_token=legacy&v=1"));
            Assert.AreEqual(baseUrl,
                GatewaySourceImportService.CanonicalSourceKey(baseUrl + "?r2h-token=secret&admin_token=legacy"));

            Assert.AreNotEqual(
                GatewaySourceImportService.CanonicalSourceKey(baseUrl),
                GatewaySourceImportService.CanonicalSourceKey(baseUrl + "?v=1"));
            Assert.AreNotEqual(
                GatewaySourceImportService.CanonicalSourceKey(baseUrl + "?v=1"),
                GatewaySourceImportService.CanonicalSourceKey(baseUrl + "?v=2"));
            Assert.AreNotEqual(
                GatewaySourceImportService.CanonicalSourceKey(baseUrl),
                GatewaySourceImportService.CanonicalSourceKey(Origin + "/Playlist.m3u"));
            Assert.AreEqual(
                GatewaySourceImportService.CanonicalSourceKey(baseUrl),
                GatewaySourceImportService.CanonicalSourceKey("HTTP://192.168.1.10:5140/playlist.m3u"));
        }

        [TestMethod]
        public async Task FindExisting_RequiresSameNonCredentialQueryAndPathCase()
        {
            var saved = new M3uSource { Id = "v1", Name = "Version 1", Url = Origin + "/playlist.m3u?v=1" };
            await WithFreshSettings<int>(settings => settings.SavedSources.Add(saved), async settings =>
            {
                Assert.AreSame(saved, GatewaySourceImportService.FindExisting(Origin + "/playlist.m3u?v=1&r2h-token=secret"));
                Assert.AreSame(saved, GatewaySourceImportService.FindExisting(Origin + "/playlist.m3u?v=1&admin_token=legacy"));
                Assert.IsNull(GatewaySourceImportService.FindExisting(Origin + "/playlist.m3u"));
                Assert.IsNull(GatewaySourceImportService.FindExisting(Origin + "/playlist.m3u?v=2"));
                Assert.IsNull(GatewaySourceImportService.FindExisting(Origin + "/Playlist.m3u?v=1"));
                await Task.CompletedTask;
                return 0;
            });
        }

        [TestMethod]
        public async Task ImportAsync_AlreadyImported_IsRecheckedAfterValidPlaylistDownload()
        {
            var existing = ExistingRtpSource();
            var (service, _, http, client) = Create(_ => StubHttpMessageHandler.Text(
                "#EXTM3U\n#EXTINF:-1,One\nhttp://192.168.1.10:5140/live?r2h-token=secret&x=1\n"));
            using var _ = client;
            using var __ = http;

            await WithFreshSettings<int>(null, async settings =>
            {
                settings.SavedSources.Clear();
                var handlerWithRace = new StubHttpMessageHandler(_ =>
                {
                    // The user adds the same source while this import's validation request is in flight.
                    settings.SavedSources.Add(existing);
                    return StubHttpMessageHandler.Text(
                        "#EXTM3U\n#EXTINF:-1,One\nhttp://192.168.1.10:5140/live?r2h-token=secret&x=1\n");
                });
                using var raceHttp = new GatewayHttpClient(handlerWithRace);
                using var raceClient = new GatewayPlaylistClient(raceHttp);
                var raceService = new GatewaySourceImportService(raceClient);

                var result = await raceService.ImportAsync(GatewayType.Rtp2Httpd, RtpPlaylist, "Name", null, CancellationToken.None);

                Assert.AreEqual(GatewayImportOutcome.AlreadyImported, result.Outcome);
                Assert.IsFalse(result.Success);
                Assert.AreSame(existing, result.Source);
                Assert.AreEqual(0, result.ChannelCount);
                Assert.AreEqual(1, settings.SavedSources.Count);
                Assert.AreSame(existing, settings.SavedSources[0]);
                Assert.AreEqual(RtpPlaylist.AbsoluteUri, handlerWithRace.RequestedUris.Single());
                return 0;
            });
        }

        [TestMethod]
        public async Task ImportAsync_RtpHttpFailures_MapToImportOutcomesWithoutSaving()
        {
            var protectedToken = GatewayCredentialCodec.Protect("valid&token");
            var cases = new List<(HttpStatusCode Status, string? Token, GatewayImportOutcome Expected)>
            {
                (HttpStatusCode.Unauthorized, null, GatewayImportOutcome.CredentialInvalid),
                (HttpStatusCode.Forbidden, null, GatewayImportOutcome.CredentialInvalid),
                (HttpStatusCode.Unauthorized, "valid&token", GatewayImportOutcome.CredentialRejected),
                (HttpStatusCode.Forbidden, "valid&token", GatewayImportOutcome.CredentialRejected),
                (HttpStatusCode.Unauthorized, "wrong&token", GatewayImportOutcome.CredentialRejected),
                (HttpStatusCode.Forbidden, "wrong&token", GatewayImportOutcome.CredentialRejected),
                (HttpStatusCode.InternalServerError, null, GatewayImportOutcome.InvalidPlaylist),
                (HttpStatusCode.InternalServerError, "valid&token", GatewayImportOutcome.InvalidPlaylist),
                (HttpStatusCode.NotFound, null, GatewayImportOutcome.InvalidPlaylist)
            };

            foreach (var c in cases)
            {
                var (service, handler, http, client) = Create(_ => StubHttpMessageHandler.Text("error", c.Status, "text/plain"));
                using var _ = client;
                using var __ = http;

                await WithFreshSettings<int>(null, async settings =>
                {
                    var result = await service.ImportAsync(
                        GatewayType.Rtp2Httpd, RtpPlaylist, "Name", c.Token, CancellationToken.None);

                    Assert.AreEqual(c.Expected, result.Outcome, c.Status + " token=" + (c.Token ?? "<null>"));
                    Assert.IsFalse(result.Success);
                    Assert.AreEqual(0, result.ChannelCount);
                    Assert.IsNull(result.Source);
                    Assert.AreEqual(0, settings.SavedSources.Count);

                    var requested = handler.RequestedUris.Single();
                    if (c.Token == null)
                    {
                        Assert.AreEqual(RtpPlaylist.AbsoluteUri, requested);
                    }
                    else
                    {
                        Assert.AreEqual(Origin + "/playlist.m3u?r2h-token=" + Uri.EscapeDataString(c.Token), requested);
                        Assert.IsFalse(requested.Contains(c.Token), requested);
                    }
                    return 0;
                });
            }
        }

        [TestMethod]
        public async Task ImportAsync_RtpContentAndTransportFailures_NeverPersistOrCache()
        {
            var cases = new (Func<HttpRequestMessage, HttpResponseMessage> Responder, GatewayImportOutcome Expected)[]
            {
                (_ => StubHttpMessageHandler.Text("<html>not a playlist</html>", mediaType: "text/html"), GatewayImportOutcome.InvalidPlaylist),
                (_ => StubHttpMessageHandler.Text("#EXTM3U\n#EXTINF:-1,NoUrl\n"), GatewayImportOutcome.EmptyPlaylist),
                (_ => throw new HttpRequestException("offline"), GatewayImportOutcome.Unreachable),
                (_ => throw new IOException("reset"), GatewayImportOutcome.Unreachable),
                (_ =>
                {
                    var response = StubHttpMessageHandler.Text(ValidRtpBody);
                    response.Content.Headers.ContentLength = 9L * 1024 * 1024;
                    return response;
                }, GatewayImportOutcome.InvalidPlaylist)
            };

            foreach (var c in cases)
            {
                var (service, handler, http, client) = Create(c.Responder);
                using var _ = client;
                using var __ = http;

                await WithFreshSettings<int>(null, async settings =>
                {
                    var result = await service.ImportAsync(GatewayType.Rtp2Httpd, RtpPlaylist, "Name", null, CancellationToken.None);
                    Assert.AreEqual(c.Expected, result.Outcome);
                    Assert.IsFalse(result.Success);
                    Assert.IsNull(result.Source);
                    Assert.AreEqual(0, result.ChannelCount);
                    Assert.AreEqual(0, settings.SavedSources.Count);
                    Assert.AreEqual(1, handler.RequestedUris.Count);
                    return 0;
                });
            }
        }

        [TestMethod]
        public async Task ImportAsync_RtpCallerCancellationDuringDownload_MapsToInvalidRequestWithoutSaving()
        {
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var (service, handler, http, client) = CreateAsync(async (_, ct) =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return StubHttpMessageHandler.Text(ValidRtpBody);
            });
            using var _ = client;
            using var __ = http;
            using var cts = new CancellationTokenSource();

            await WithFreshSettings<int>(null, async settings =>
            {
                var pending = service.ImportAsync(GatewayType.Rtp2Httpd, RtpPlaylist, "Name", null, cts.Token);
                await started.Task;
                cts.Cancel();
                var result = await pending;

                Assert.AreEqual(GatewayImportOutcome.InvalidRequest, result.Outcome);
                Assert.IsFalse(result.Success);
                Assert.IsNull(result.Source);
                Assert.AreEqual(0, settings.SavedSources.Count);
                Assert.AreEqual(1, handler.RequestedUris.Count);
                Assert.AreEqual(RtpPlaylist.AbsoluteUri, handler.RequestedUris[0]);
                return 0;
            });
        }

        [TestMethod]
        public async Task ImportAsync_OmniNeverSendsTransientTokenAndMapsFailuresWithoutSaving()
        {
            var cases = new (HttpStatusCode Status, string Body, string MediaType, GatewayImportOutcome Expected)[]
            {
                (HttpStatusCode.Unauthorized, "", "text/plain", GatewayImportOutcome.AccessDenied),
                (HttpStatusCode.Forbidden, "", "text/plain", GatewayImportOutcome.AccessDenied),
                (HttpStatusCode.InternalServerError, "error", "text/plain", GatewayImportOutcome.InvalidPlaylist),
                (HttpStatusCode.NotFound, "missing", "text/plain", GatewayImportOutcome.InvalidPlaylist),
                (HttpStatusCode.OK, "<html>login</html>", "text/html", GatewayImportOutcome.InvalidPlaylist),
                (HttpStatusCode.OK, "#EXTM3U\n#EXTINF:-1,NoUrl\n", "audio/x-mpegurl", GatewayImportOutcome.EmptyPlaylist)
            };

            foreach (var c in cases)
            {
                var (service, handler, http, client) = Create(_ => StubHttpMessageHandler.Text(c.Body, c.Status, c.MediaType));
                using var _ = client;
                using var __ = http;

                await WithFreshSettings<int>(null, async settings =>
                {
                    const string transientToken = "admin&secret#value";
                    var result = await service.ImportAsync(
                        GatewayType.OmniIptvEngine, OmniPlaylist, "Omni Name", transientToken, CancellationToken.None);

                    Assert.AreEqual(c.Expected, result.Outcome, c.Status + " " + c.MediaType);
                    Assert.IsFalse(result.Success);
                    Assert.IsNull(result.Source);
                    Assert.AreEqual(0, result.ChannelCount);
                    Assert.AreEqual(0, settings.SavedSources.Count);

                    var requested = handler.RequestedUris.Single();
                    Assert.AreEqual(OmniPlaylist.AbsoluteUri, requested);
                    Assert.IsFalse(requested.Contains(transientToken), requested);
                    Assert.IsFalse(requested.Contains("admin_token"), requested);
                    Assert.IsFalse(requested.Contains("r2h-token"), requested);
                    return 0;
                });
            }
        }

        [TestMethod]
        public async Task ImportAsync_OmniTransportFailures_MapToUnreachableWithoutSaving()
        {
            foreach (var responder in new Func<HttpRequestMessage, HttpResponseMessage>[]
            {
                _ => throw new HttpRequestException("offline"),
                _ => throw new IOException("reset")
            })
            {
                var (service, handler, http, client) = Create(responder);
                using var _ = client;
                using var __ = http;

                await WithFreshSettings<int>(null, async settings =>
                {
                    var result = await service.ImportAsync(
                        GatewayType.OmniIptvEngine, OmniPlaylist, "Omni Name", "ignored", CancellationToken.None);

                    Assert.AreEqual(GatewayImportOutcome.Unreachable, result.Outcome);
                    Assert.IsFalse(result.Success);
                    Assert.IsNull(result.Source);
                    Assert.AreEqual(0, result.ChannelCount);
                    Assert.AreEqual(0, settings.SavedSources.Count);
                    Assert.AreEqual(OmniPlaylist.AbsoluteUri, handler.RequestedUris.Single());
                    return 0;
                });
            }
        }
    }

    [TestClass]
    public class GatewayPlaybackPolicyTests
    {
        private const string Origin = "http://192.168.1.10:5140";
        private const string OmniOrigin = "http://192.168.1.10:8080";
        private static readonly Uri RtpPlaylist = new Uri(Origin + "/playlist.m3u");
        private static readonly Uri OmniPlaylist = new Uri(OmniOrigin + "/iptv.m3u");

        private static M3uSource ManualSource(string? url = null) => new M3uSource
        {
            Id = "manual",
            Name = "Manual",
            Url = url ?? "http://cdn.example/list.m3u"
        };

        private static M3uSource RtpSource(string id = "rtp", string? plainToken = "secret-token", bool requiresCredential = true, string origin = Origin)
            => new M3uSource
            {
                Id = id,
                Name = "RTP Source",
                Url = origin.TrimEnd('/') + "/playlist.m3u",
                Gateway = new GatewayBinding
                {
                    Type = GatewayType.Rtp2Httpd,
                    Origin = origin,
                    ProtectedToken = plainToken == null ? null : GatewayCredentialCodec.Protect(plainToken),
                    RequiresCredential = requiresCredential
                }
            };

        private static M3uSource OmniSource(string id = "omni") => new M3uSource
        {
            Id = id,
            Name = "Omni Source",
            Url = OmniPlaylist.AbsoluteUri,
            Gateway = new GatewayBinding { Type = GatewayType.OmniIptvEngine, Origin = OmniOrigin }
        };

        private static T WithFreshSettings<T>(Action<PlaybackSettings>? configure, Func<T> action)
        {
            var original = AppSettings.Current;
            var settings = new PlaybackSettings();
            configure?.Invoke(settings);
            AppSettings.Current = settings;
            try
            {
                return action();
            }
            finally
            {
                AppSettings.Current = original;
            }
        }

        [TestMethod]
        public void IsProtectedRtp_IsTrueOnlyForRtpWithCredentialOrProtectedToken()
        {
            Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedRtp(null));
            Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedRtp(ManualSource()));
            Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedRtp(OmniSource()));

            var unprotectedRtp = RtpSource(plainToken: null, requiresCredential: false);
            Assert.IsNull(unprotectedRtp.Gateway!.ProtectedToken);
            Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedRtp(unprotectedRtp));

            var withToken = RtpSource();
            Assert.IsTrue(GatewayPlaybackPolicy.IsProtectedRtp(withToken));

            var missingTokenButRequired = RtpSource(plainToken: null, requiresCredential: true);
            Assert.IsTrue(GatewayPlaybackPolicy.IsProtectedRtp(missingTokenButRequired));

            var tokenWithoutFlag = new M3uSource
            {
                Id = "legacy",
                Url = RtpPlaylist.AbsoluteUri,
                Gateway = new GatewayBinding
                {
                    Type = GatewayType.Rtp2Httpd,
                    Origin = Origin,
                    ProtectedToken = GatewayCredentialCodec.Protect("legacy-token"),
                    RequiresCredential = false
                }
            };
            Assert.IsTrue(GatewayPlaybackPolicy.IsProtectedRtp(tokenWithoutFlag));
        }

        [TestMethod]
        public void Resolve_OrdinaryManualUnprotectedAndOmniSources_LeaveUrlUnchanged()
        {
            const string rawWithToken = "http://192.168.1.10:5140/live?r2h-token=existing&x=1#frag";
            const string thirdParty = "http://cdn.example/live?r2h-token=upstream&x=1#frag";

            foreach (var source in new M3uSource?[]
            {
                null,
                ManualSource(),
                RtpSource(plainToken: null, requiresCredential: false),
                OmniSource()
            })
            {
                foreach (var raw in new[] { rawWithToken, thirdParty })
                {
                    var resolved = GatewayPlaybackPolicy.Resolve(source, raw);
                    Assert.IsFalse(resolved.IsBlocked, source?.Id ?? "<null>");
                    Assert.AreEqual(raw, resolved.Url, source?.Id ?? "<null>");
                    Assert.AreEqual(raw, GatewayPlaybackPolicy.Apply(source, raw), source?.Id ?? "<null>");
                }
                Assert.AreEqual("", GatewayPlaybackPolicy.Apply(source, null));
                Assert.AreEqual("", GatewayPlaybackPolicy.Resolve(source, null).Url);
            }
        }

        [TestMethod]
        public void Resolve_ProtectedRtpSource_SignsSameOriginReplacingOldTokenAndPreservingQueryEncodingAndFragment()
        {
            const string token = "a&b=c#d e中";
            var source = RtpSource(plainToken: token);
            const string raw = Origin + "/rtp/239.0.0.1:5000?fcc=1&x=a%3Db%20c&r2h-token=old#frag";

            var resolved = GatewayPlaybackPolicy.Resolve(source, raw);

            Assert.IsFalse(resolved.IsBlocked);
            Assert.AreEqual(Origin + "/rtp/239.0.0.1:5000?fcc=1&x=a%3Db%20c&r2h-token=" + Uri.EscapeDataString(token) + "#frag", resolved.Url);
            Assert.AreEqual(resolved.Url, GatewayPlaybackPolicy.Apply(source, raw));
            Assert.IsFalse(resolved.Url.Contains(token), resolved.Url);

            const string template = Origin + "/live?playseek={utc:YmdHMS}-{utcend:YmdHMS}&token=ok";
            var templated = GatewayPlaybackPolicy.Resolve(source, template);
            Assert.IsFalse(templated.IsBlocked);
            Assert.AreEqual(template + "&r2h-token=" + Uri.EscapeDataString(token), templated.Url);
        }

        [TestMethod]
        public void Resolve_ProtectedRtpSource_BlocksEveryNonBoundOriginAndEveryInvalidCredential()
        {
            const string token = "secret-token";
            var valid = RtpSource(plainToken: token);
            var blockedUrls = new[]
            {
                "http://cdn.example/live?x=1",
                "http://192.168.1.10:5141/live?x=1",
                "https://192.168.1.10:5140/live?x=1",
                "http://user@192.168.1.10:5140/live?x=1",
                "http://user:pass@192.168.1.10:5140/live?x=1",
                "rtsp://192.168.1.10:5140/live",
                "/relative/live",
                "",
                null
            };

            foreach (var raw in blockedUrls)
            {
                var resolved = GatewayPlaybackPolicy.Resolve(valid, raw);
                Assert.IsTrue(resolved.IsBlocked, raw ?? "<null>");
                Assert.AreEqual("", resolved.Url, raw ?? "<null>");
                Assert.AreEqual("", GatewayPlaybackPolicy.Apply(valid, raw), raw ?? "<null>");
            }

            const string sameOrigin = Origin + "/live?r2h-token=old&x=1";

            var missingRequired = RtpSource(plainToken: null, requiresCredential: true);
            foreach (var raw in new[] { sameOrigin, "http://cdn.example/live?x=1" })
            {
                var missing = GatewayPlaybackPolicy.Resolve(missingRequired, raw);
                Assert.IsTrue(missing.IsBlocked);
                Assert.AreEqual("", missing.Url);
            }

            var invalidCiphertext = RtpSource();
            invalidCiphertext.Gateway!.ProtectedToken = "sb-gw-v1:AAAA";
            Assert.IsTrue(GatewayPlaybackPolicy.Resolve(invalidCiphertext, sameOrigin).IsBlocked);

            var plaintextNotProtected = RtpSource();
            plaintextNotProtected.Gateway!.ProtectedToken = "plain-unprotected-token";
            Assert.IsTrue(GatewayPlaybackPolicy.Resolve(plaintextNotProtected, sameOrigin).IsBlocked);
        }

        [TestMethod]
        public void ResolveForChannel_FollowsOwnerPolicyAndBlocksUnresolvedOwnerClaims()
        {
            var protectedSource = RtpSource(id: "rtp-protected", plainToken: "owner-secret");
            var openRtp = RtpSource(id: "rtp-open", plainToken: null, requiresCredential: false);
            var omni = OmniSource(id: "omni");
            var badBinding = RtpSource(id: "bad-binding", plainToken: "never-used", origin: "http://192.168.1.10:5141");
            // The saved URL is on 5140 while the binding is pinned to 5141, so the owner cannot be resolved.
            badBinding.Url = RtpPlaylist.AbsoluteUri;

            WithFreshSettings<int>(settings =>
            {
                settings.SavedSources.Add(protectedSource);
                settings.SavedSources.Add(openRtp);
                settings.SavedSources.Add(omni);
                settings.SavedSources.Add(badBinding);
            }, () =>
            {
                const string raw = Origin + "/live?r2h-token=old&x=1&y=a%3Db#frag";
                var owned = new Channel { Name = "Owned", OwnerSourceId = "rtp-protected" };

                var signed = GatewayPlaybackPolicy.ResolveForChannel(owned, raw);
                Assert.IsFalse(signed.IsBlocked);
                Assert.AreEqual(Origin + "/live?x=1&y=a%3Db&r2h-token=owner-secret#frag", signed.Url);
                Assert.AreEqual(signed.Url, GatewayPlaybackPolicy.ApplyForChannel(owned, raw));
                Assert.IsTrue(GatewayPlaybackPolicy.IsProtectedChannel(owned));

                var openOwned = new Channel { Name = "Open", OwnerSourceId = "rtp-open" };
                const string openRaw = "http://192.168.1.10:5140/live?x=1&r2h-token=existing";
                Assert.IsFalse(GatewayPlaybackPolicy.ResolveForChannel(openOwned, openRaw).IsBlocked);
                Assert.AreEqual(openRaw, GatewayPlaybackPolicy.ApplyForChannel(openOwned, openRaw));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedChannel(openOwned));

                var omniOwned = new Channel { Name = "Omni", OwnerSourceId = "omni" };
                const string omniRaw = OmniOrigin + "/live?x=1";
                Assert.IsFalse(GatewayPlaybackPolicy.ResolveForChannel(omniOwned, omniRaw).IsBlocked);
                Assert.AreEqual(omniRaw, GatewayPlaybackPolicy.ApplyForChannel(omniOwned, omniRaw));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedChannel(omniOwned));

                foreach (var unknownOwner in new[] { "missing", "bad-binding" })
                {
                    var blockedChannel = new Channel { Name = "Blocked", OwnerSourceId = unknownOwner };
                    foreach (var maybeRaw in new[] { raw, omniRaw, "http://cdn.example/live?x=1", null })
                    {
                        var result = GatewayPlaybackPolicy.ResolveForChannel(blockedChannel, maybeRaw);
                        Assert.IsTrue(result.IsBlocked, unknownOwner + " " + (maybeRaw ?? "<null>"));
                        Assert.AreEqual("", result.Url);
                        Assert.AreEqual("", GatewayPlaybackPolicy.ApplyForChannel(blockedChannel, maybeRaw));
                    }
                    Assert.IsNull(GatewayPlaybackPolicy.ResolveOwner(blockedChannel));
                    Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedChannel(blockedChannel));
                }

                Assert.IsNull(GatewayPlaybackPolicy.ResolveOwner(null));
                Assert.IsNull(GatewayPlaybackPolicy.ResolveOwner(new Channel { Name = "Unowned" }));
                Assert.IsNull(GatewayPlaybackPolicy.ResolveOwner(new Channel { Name = "BlankOwner", OwnerSourceId = "   " }));
                Assert.AreSame(protectedSource, GatewayPlaybackPolicy.ResolveOwner(owned));
                return 0;
            });
        }

        [TestMethod]
        public void ResolveForChannel_WithoutOwnerMarker_BlocksUrlsOnProtectedOriginButLeavesOrdinaryUrlsAlone()
        {
            WithFreshSettings<int>(settings =>
            {
                settings.SavedSources.Add(RtpSource(id: "rtp-protected", plainToken: "owner-secret"));
            }, () =>
            {
                const string protectedOriginUrl = Origin + "/rtp/239.0.0.1:5000?x=1";
                foreach (var channel in new Channel?[] { null, new Channel { Name = "Unowned" } })
                {
                    var blocked = GatewayPlaybackPolicy.ResolveForChannel(channel, protectedOriginUrl);
                    Assert.IsTrue(blocked.IsBlocked);
                    Assert.AreEqual("", blocked.Url);
                    Assert.AreEqual("", GatewayPlaybackPolicy.ApplyForChannel(channel, protectedOriginUrl));
                }

                foreach (var allowedRaw in new[]
                {
                    "http://cdn.example/live?r2h-token=upstream&x=1",
                    "http://192.168.1.10:5141/live?x=1",
                    "https://192.168.1.10:5140/live?x=1",
                    OmniOrigin + "/live?x=1"
                })
                {
                    var allowed = GatewayPlaybackPolicy.ResolveForChannel(null, allowedRaw);
                    Assert.IsFalse(allowed.IsBlocked, allowedRaw);
                    Assert.AreEqual(allowedRaw, allowed.Url, allowedRaw);
                    Assert.AreEqual(allowedRaw, GatewayPlaybackPolicy.ApplyForChannel(new Channel { Name = "Unowned" }, allowedRaw), allowedRaw);
                }

                var unowned = new Channel { Name = "Unowned" };
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedChannel(unowned));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedChannel(null));
                Assert.IsTrue(GatewayPlaybackPolicy.IsProtectedOriginUrl(protectedOriginUrl));
                Assert.IsTrue(GatewayPlaybackPolicy.IsProtectedOriginUrl(Origin + "/rtp/239.0.0.2:5000"));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedOriginUrl("http://cdn.example/live"));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedOriginUrl("http://192.168.1.10:5141/live"));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedOriginUrl(null));
                return 0;
            });
        }

        [TestMethod]
        public void IsProtectedOriginUrl_IgnoresManualUnprotectedRtpAndOmniSources()
        {
            var rtpOriginUrl = Origin + "/live?x=1";
            WithFreshSettings<int>(settings =>
            {
                settings.SavedSources.Add(ManualSource());
                settings.SavedSources.Add(OmniSource());
                settings.SavedSources.Add(RtpSource(id: "rtp-open", plainToken: null, requiresCredential: false));
            }, () =>
            {
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedOriginUrl(rtpOriginUrl));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedOriginUrl(OmniOrigin + "/live?x=1"));
                var result = GatewayPlaybackPolicy.ResolveForChannel(null, rtpOriginUrl);
                Assert.IsFalse(result.IsBlocked);
                Assert.AreEqual(rtpOriginUrl, result.Url);
                return 0;
            });
        }

        [TestMethod]
        public void GetSafeDisplayUrl_StripsBoundOriginTokensOnlyAndKeepsOrdinaryUrlsIntact()
        {
            var rtp = RtpSource();
            var omni = OmniSource();
            const string rtpOnOrigin = "http://192.168.1.10:5140/live?r2h-token=secret-value&x=1&y=a%3Db#frag";
            const string rtpThirdParty = "http://cdn.example/live?r2h-token=upstream&x=1#frag";
            const string omniOnOrigin = "http://192.168.1.10:8080/live?admin_token=admin-secret&x=1#frag";

            Assert.AreEqual(Origin + "/live?x=1&y=a%3Db#frag", GatewayPlaybackPolicy.GetSafeDisplayUrl(rtp, rtpOnOrigin));
            Assert.AreEqual(rtpThirdParty, GatewayPlaybackPolicy.GetSafeDisplayUrl(rtp, rtpThirdParty));
            Assert.AreEqual("http://192.168.1.10:5141/live?r2h-token=other-port&x=1",
                GatewayPlaybackPolicy.GetSafeDisplayUrl(rtp, "http://192.168.1.10:5141/live?r2h-token=other-port&x=1"));
            Assert.AreEqual("", GatewayPlaybackPolicy.GetSafeDisplayUrl(rtp, null));

            Assert.AreEqual(OmniOrigin + "/live?x=1#frag", GatewayPlaybackPolicy.GetSafeDisplayUrl(omni, omniOnOrigin));
            Assert.AreEqual("http://cdn.example/live?admin_token=upstream&x=1",
                GatewayPlaybackPolicy.GetSafeDisplayUrl(omni, "http://cdn.example/live?admin_token=upstream&x=1"));

            Assert.AreEqual(rtpOnOrigin, GatewayPlaybackPolicy.GetSafeDisplayUrl(ManualSource(), rtpOnOrigin));
            Assert.AreEqual(rtpOnOrigin, GatewayPlaybackPolicy.GetSafeDisplayUrl(null, rtpOnOrigin));
            Assert.AreEqual("", GatewayPlaybackPolicy.GetSafeDisplayUrl(null, null));
        }

        [TestMethod]
        public void GetRequestUri_ProtectedSource_ReturnsSignedUriWithSanitizedSafeUrl()
        {
            var rtp = RtpSource(plainToken: "a&b");
            const string raw = "http://192.168.1.10:5140/live?x=1&r2h-token=old#frag";

            var requestUri = GatewayPlaybackPolicy.GetRequestUri(rtp, raw, out var safeUrl);

            Assert.IsNotNull(requestUri);
            Assert.AreEqual(Origin + "/live?x=1&r2h-token=a%26b#frag", requestUri!.AbsoluteUri);
            Assert.AreEqual(Origin + "/live?x=1#frag", safeUrl);
            Assert.IsFalse(safeUrl.Contains("r2h-token"), safeUrl);
            Assert.IsFalse(safeUrl.Contains("old"), safeUrl);
            Assert.IsFalse(requestUri.AbsoluteUri.Contains(' '));
        }

        [TestMethod]
        public void GetRequestUri_OrdinaryAndThirdPartyRequests_StayUntouched()
        {
            const string manualRaw = "http://cdn.example/live?r2h-token=keep&x=1#frag";
            var manualRequest = GatewayPlaybackPolicy.GetRequestUri(ManualSource(), manualRaw, out var manualSafe);
            Assert.IsNotNull(manualRequest);
            Assert.AreEqual(manualRaw, manualRequest!.AbsoluteUri);
            Assert.AreEqual(manualRaw, manualSafe);

            var omni = OmniSource();
            const string omniRaw = OmniOrigin + "/live?x=1&y=2";
            var omniRequest = GatewayPlaybackPolicy.GetRequestUri(omni, omniRaw, out var omniSafe);
            Assert.IsNotNull(omniRequest);
            Assert.AreEqual(omniRaw, omniRequest!.AbsoluteUri);
            Assert.AreEqual(omniRaw, omniSafe);

            var openRtp = RtpSource(plainToken: null, requiresCredential: false);
            var openRequest = GatewayPlaybackPolicy.GetRequestUri(openRtp, manualRaw, out var openSafe);
            Assert.IsNotNull(openRequest);
            Assert.AreEqual(manualRaw, openRequest!.AbsoluteUri);
            Assert.AreEqual(manualRaw, openSafe);
        }

        [TestMethod]
        public void GetRequestUri_BlockedRequests_ReturnNullUriAndNeverExposeCredentials()
        {
            var rtp = RtpSource(plainToken: "valid-token");
            const string thirdParty = "http://cdn.example/live?r2h-token=upstream&x=1";

            var crossOrigin = GatewayPlaybackPolicy.GetRequestUri(rtp, thirdParty, out var crossSafe);
            Assert.IsNull(crossOrigin);
            Assert.AreEqual(thirdParty, crossSafe);

            var missing = RtpSource(plainToken: null, requiresCredential: true);
            const string sameOrigin = Origin + "/live?r2h-token=old&x=1#frag";
            var unresolved = GatewayPlaybackPolicy.GetRequestUri(missing, sameOrigin, out var missingSafe);
            Assert.IsNull(unresolved);
            Assert.AreEqual(Origin + "/live?x=1#frag", missingSafe);

            var invalid = RtpSource();
            invalid.Gateway!.ProtectedToken = "sb-gw-v1:AAAA";
            Assert.IsNull(GatewayPlaybackPolicy.GetRequestUri(invalid, sameOrigin, out var invalidSafe));
            Assert.AreEqual(Origin + "/live?x=1#frag", invalidSafe);
            Assert.IsFalse(invalidSafe.Contains("r2h-token"), invalidSafe);
        }
    }
}
