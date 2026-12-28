using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Services.WebRemote.VodWeb;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodStreamingOptimizationTests
    {
        const string Master = "#EXTM3U\n" +
                              "#EXT-X-STREAM-INF:BANDWIDTH=2000000,RESOLUTION=1280x720\n" +
                              "720/index.m3u8\n" +
                              "#EXT-X-STREAM-INF:BANDWIDTH=5000000,RESOLUTION=1920x1080\n" +
                              "1080/index.m3u8\n";

        [TestMethod]
        public void HlsVariants_ParseMasterPlaylistSortedAndResolved()
        {
            var variants = VodHlsVariants.Parse(Master, "https://cdn.example/video/master.m3u8");
            Assert.AreEqual(2, variants.Count);
            Assert.AreEqual("1080P", variants[0].Label);
            Assert.AreEqual("https://cdn.example/video/1080/index.m3u8", variants[0].Url);
            Assert.AreEqual("720P", variants[1].Label);
            Assert.AreEqual("https://cdn.example/video/720/index.m3u8", variants[1].Url);

            Assert.AreEqual(0, VodHlsVariants.Parse("#EXTM3U\n#EXTINF:6,\nseg1.ts\n", "https://cdn.example/x.m3u8").Count,
                "a media playlist has no selectable quality levels");
        }

        [TestMethod]
        public void HlsVariants_LowerVariantIndexWalksDownLevels()
        {
            var variants = VodHlsVariants.Parse(Master, "https://cdn.example/video/master.m3u8");
            Assert.AreEqual(1, VodHlsVariants.LowerVariantIndex(variants, -1), "auto downgrades to the lowest level");
            Assert.AreEqual(1, VodHlsVariants.LowerVariantIndex(variants, 0));
            Assert.IsNull(VodHlsVariants.LowerVariantIndex(variants, 1), "already at the lowest level");
            Assert.IsNull(VodHlsVariants.LowerVariantIndex(new[] { variants[0] }, 0));
        }

        [TestMethod]
        public async Task StreamProxy_RewritesPlaylistAndForwardsSegments()
        {
            var handler = new StubHttpMessageHandler(request =>
            {
                var uri = request.RequestUri!.ToString();
                if (uri.EndsWith("master.m3u8", StringComparison.Ordinal))
                {
                    var body = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=2000000,RESOLUTION=1280x720\nlow/index.m3u8\n";
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/vnd.apple.mpegurl") };
                }
                if (uri.EndsWith("low/index.m3u8", StringComparison.Ordinal))
                {
                    var body = "#EXTM3U\n#EXTINF:6,\nseg1.ts\n";
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/vnd.apple.mpegurl") };
                }
                if (uri.EndsWith("seg1.ts", StringComparison.Ordinal))
                {
                    var bytes = new byte[] { 1, 2, 3, 4, 5 };
                    var content = new ByteArrayContent(bytes);
                    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp2t");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
            using var proxy = new VodStreamProxy(handler);
            var ticketPath = proxy.Issue("https://cdn.example/video/master.m3u8");
            var ticketId = ticketPath.Substring("/vod/hls/".Length);

            using (var masterOut = new MemoryStream())
            {
                await proxy.ServeAsync(masterOut, ticketId, null, null, false, CancellationToken.None);
                var text = Encoding.UTF8.GetString(masterOut.ToArray());
                StringAssert.Contains(text, "/vod/hls/" + ticketId + "?u=");
                Assert.IsFalse(text.Contains("https://cdn.example/video/low/index.m3u8\n"), "playlist URIs must be rewritten");
            }

            var variantTarget = "https://cdn.example/video/low/index.m3u8";
            string? segmentTarget;
            using (var variantOut = new MemoryStream())
            {
                await proxy.ServeAsync(variantOut, ticketId, variantTarget, null, false, CancellationToken.None);
                var text = Encoding.UTF8.GetString(variantOut.ToArray());
                var marker = "/vod/hls/" + ticketId + "?u=";
                var at = text.IndexOf(marker, StringComparison.Ordinal);
                Assert.IsTrue(at >= 0, "segment URI must be rewritten");
                var end = text.IndexOf('\n', at);
                var encoded = text.Substring(at + marker.Length, (end < 0 ? text.Length : end) - at - marker.Length).Trim();
                segmentTarget = Uri.UnescapeDataString(encoded);
                Assert.AreEqual("https://cdn.example/video/low/seg1.ts", segmentTarget);
            }

            using (var segmentOut = new MemoryStream())
            {
                await proxy.ServeAsync(segmentOut, ticketId, segmentTarget!, null, false, CancellationToken.None);
                var raw = Encoding.UTF8.GetString(segmentOut.ToArray());
                StringAssert.Contains(raw, "HTTP/1.1 200 OK");
                StringAssert.Contains(raw, "Content-Type: video/mp2t");
                Assert.IsTrue(segmentOut.ToArray().Length > 5, "segment bytes must be forwarded");
            }

            using (var forbidden = new MemoryStream())
            {
                await proxy.ServeAsync(forbidden, ticketId, "https://evil.example/x.ts", null, false, CancellationToken.None);
                StringAssert.Contains(Encoding.UTF8.GetString(forbidden.ToArray()), "403 Forbidden");
            }
            using (var missing = new MemoryStream())
            {
                await proxy.ServeAsync(missing, "unknown-ticket", null, null, false, CancellationToken.None);
                StringAssert.Contains(Encoding.UTF8.GetString(missing.ToArray()), "404 Not Found");
            }
        }

        [TestMethod]
        public async Task MediaTester_MeasuresPlaylistAndFirstSegment()
        {
            var handler = new StubHttpMessageHandler(request =>
            {
                var uri = request.RequestUri!.ToString();
                if (uri.EndsWith("index.m3u8", StringComparison.Ordinal))
                {
                    var body = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=2000000,RESOLUTION=1280x720\nlow.m3u8\n";
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/vnd.apple.mpegurl") };
                }
                if (uri.EndsWith("low.m3u8", StringComparison.Ordinal))
                {
                    var body = "#EXTM3U\n#EXTINF:6,\nseg1.ts\n";
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/vnd.apple.mpegurl") };
                }
                if (uri.EndsWith("seg1.ts", StringComparison.Ordinal))
                {
                    var content = new ByteArrayContent(new byte[128 * 1024]);
                    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp2t");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
            using var client = new HttpClient(handler);
            var result = await VodSourceTester.MeasureMediaAsync(client, "https://cdn.example/index.m3u8", TimeSpan.FromSeconds(3), CancellationToken.None);
            Assert.IsTrue(result.Ok, result.Error);
            Assert.IsTrue(result.Bytes >= 128 * 1024);
            Assert.IsTrue(result.BytesPerSecond > 0);
            Assert.IsTrue(result.LatencyMs >= 0);
        }

        [TestMethod]
        public async Task StreamProxy_SniffsPlaylistWithoutM3u8AndUsesRedirectBase()
        {
            var handler = new StubHttpMessageHandler(request =>
            {
                var body = "#EXTM3U\n#EXTINF:6,\nseg1.ts\n";
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/plain")
                };
                // Simulate a redirect: the playlist was finally served from another directory.
                response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://cdn.example/redirected/dir/index.php");
                return response;
            });
            using var proxy = new VodStreamProxy(handler);
            var ticketPath = proxy.Issue("https://cdn.example/play?id=1");
            var ticketId = ticketPath.Substring("/vod/hls/".Length);
            using var output = new MemoryStream();
            await proxy.ServeAsync(output, ticketId, null, null, false, CancellationToken.None);
            var text = Encoding.UTF8.GetString(output.ToArray());
            StringAssert.Contains(text, "HTTP/1.1 200 OK");
            StringAssert.Contains(text, "application/vnd.apple.mpegurl");
            var marker = "/vod/hls/" + ticketId + "?u=";
            var at = text.IndexOf(marker, StringComparison.Ordinal);
            Assert.IsTrue(at >= 0, "sniffed playlist must have its URIs rewritten");
            var end = text.IndexOf('\n', at);
            var encoded = text.Substring(at + marker.Length, (end < 0 ? text.Length : end) - at - marker.Length).Trim();
            Assert.AreEqual("https://cdn.example/redirected/dir/seg1.ts", Uri.UnescapeDataString(encoded),
                "relative segment URIs must resolve against the final URL after redirects");
        }

        [TestMethod]
        public async Task StreamProxy_RetriesWithoutRefererWhenCdnRejectsHotlink()
        {
            var handler = new StubHttpMessageHandler(request =>
            {
                if (request.Headers.Referrer != null)
                    return new HttpResponseMessage(HttpStatusCode.Forbidden);
                var body = "#EXTM3U\n#EXTINF:6,\nseg1.ts\n";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/vnd.apple.mpegurl") };
            });
            using var proxy = new VodStreamProxy(handler);
            var ticketPath = proxy.Issue("https://cdn.example/hotlink/index.m3u8");
            var ticketId = ticketPath.Substring("/vod/hls/".Length);
            using var output = new MemoryStream();
            await proxy.ServeAsync(output, ticketId, null, null, false, CancellationToken.None);
            var text = Encoding.UTF8.GetString(output.ToArray());
            StringAssert.Contains(text, "HTTP/1.1 200 OK");
            StringAssert.Contains(text, "/vod/hls/" + ticketId + "?u=");
            Assert.AreEqual(2, handler.RequestedUris.Count, "a 403 with Referer must retry once without it");
        }

        [TestMethod]
        public void WebPlayerPage_IsEmbeddedAndServed()
        {
            var asm = typeof(VodStreamProxy).Assembly;
            using var stream = asm.GetManifestResourceStream("SrcBox.VodWeb.vodplayer.html");
            Assert.IsNotNull(stream, "player page must be an embedded web asset");
            using var reader = new StreamReader(stream!);
            var html = reader.ReadToEnd();
            StringAssert.Contains(html, "/vod/player.js");
            StringAssert.Contains(html, "/vod/player.css");
            using var playerJsStream = asm.GetManifestResourceStream("SrcBox.VodWeb.vodplayer.js");
            Assert.IsNotNull(playerJsStream, "player script must be an embedded asset");
            using var playerJsReader = new StreamReader(playerJsStream!);
            var playerJs = playerJsReader.ReadToEnd();
            StringAssert.Contains(playerJs, "/vod/hls.js", "the player must load the bundled hls.js, not only a CDN copy");
            StringAssert.Contains(playerJs, "/vod/mpegts.js", "the player must load the bundled mpegts.js for FLV/TS");
            StringAssert.Contains(playerJs, "url.slice(0, 7)", "mixed-content check must avoid escaped regex literals that break the script");
            StringAssert.Contains(playerJs, "/vod/player/skip", "skip sync must use the lightweight endpoint");
            Assert.IsFalse(playerJs.Contains("http://///"), "a malformed regex literal makes the whole player script fail to parse");
            using var hls = asm.GetManifestResourceStream("SrcBox.VodWeb.hls.min.js");
            Assert.IsNotNull(hls, "hls.js must be embedded so the player works offline");
            using var mpegts = asm.GetManifestResourceStream("SrcBox.VodWeb.mpegts.min.js");
            Assert.IsNotNull(mpegts, "mpegts.js must be embedded for FLV/TS playback");
            Assert.IsNotNull(asm.GetManifestResourceStream("SrcBox.VodWeb.vodplayer.css"));
        }
    }
}
