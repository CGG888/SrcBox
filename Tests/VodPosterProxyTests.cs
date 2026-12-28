using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.WebRemote.VodWeb;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodPosterProxyTests
    {
        static int HeaderEnd(byte[] data)
        {
            for (var i = 0; i + 3 < data.Length; i++)
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10) return i;
            return -1;
        }

        [TestMethod]
        public void Issue_AcceptsOnlyHttpAndReturnsStableOpaqueTicket()
        {
            using var proxy = new VodPosterProxy(new StubHttpMessageHandler(_ => throw new InvalidOperationException()));
            Assert.AreEqual("", proxy.Issue("file:///c:/poster.jpg"));
            Assert.AreEqual("", proxy.Issue("javascript:alert(1)"));
            Assert.AreEqual("", proxy.Issue(null));

            var first = proxy.Issue("https://img.example/poster.jpg?token=upstream");
            var second = proxy.Issue("https://img.example/poster.jpg?token=upstream");
            StringAssert.StartsWith(first, "/vod/poster/");
            Assert.AreEqual(first, second);
            Assert.IsFalse(first.Contains("img.example"));
            Assert.IsFalse(first.Contains("token"));
        }

        [TestMethod]
        public async Task ServeAsync_RelaysImageAndRejectsUnknownTickets()
        {
            string? requestedUri = null;
            Uri? requestedReferer = null;
            var handler = new StubHttpMessageHandler(request =>
            {
                requestedUri = request.RequestUri?.AbsoluteUri;
                requestedReferer = request.Headers.Referrer;
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3, 4 }) };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                return response;
            });
            using var proxy = new VodPosterProxy(handler, useDiskCache: false);
            var ticket = proxy.Issue("https://img.example/poster.jpg?signature=secret");

            using var output = new MemoryStream();
            await proxy.ServeAsync(output, ticket.Substring("/vod/poster/".Length), false, default);

            var raw = output.ToArray();
            var split = HeaderEnd(raw);
            Assert.IsTrue(split > 0);
            var header = Encoding.ASCII.GetString(raw, 0, split);
            StringAssert.Contains(header, "HTTP/1.1 200 OK");
            StringAssert.Contains(header, "Content-Type: image/jpeg");
            StringAssert.Contains(header, "Content-Length: 4");
            StringAssert.Contains(header, "Cache-Control: private, max-age=21600");
            StringAssert.Contains(header, "X-Content-Type-Options: nosniff");
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, raw.Skip(split + 4).ToArray());
            Assert.AreEqual("https://img.example/poster.jpg?signature=secret", requestedUri);
            Assert.AreEqual("https://img.example/", requestedReferer?.AbsoluteUri);
            Assert.AreEqual(1, handler.RequestedUris.Count);

            using var missing = new MemoryStream();
            await proxy.ServeAsync(missing, "not-issued", false, default);
            StringAssert.Contains(Encoding.UTF8.GetString(missing.ToArray()), "HTTP/1.1 404 Not Found");
            Assert.AreEqual(1, handler.RequestedUris.Count);
        }

        [TestMethod]
        public async Task ServeAsync_DoesNotRelayNonImageResponses()
        {
            var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<script>alert(1)</script>", Encoding.UTF8, "text/html")
            });
            using var proxy = new VodPosterProxy(handler, useDiskCache: false);
            var ticket = proxy.Issue("https://img.example/not-image");
            using var output = new MemoryStream();
            await proxy.ServeAsync(output, ticket.Substring("/vod/poster/".Length), false, default);
            StringAssert.Contains(Encoding.UTF8.GetString(output.ToArray()), "HTTP/1.1 404 Not Found");
        }

        [TestMethod]
        public async Task ServeAsync_CachesPosterAndCoalescesConcurrentFetches()
        {
            var handler = new StubHttpMessageHandler(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3, 4 }) };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                return response;
            });
            using var proxy = new VodPosterProxy(handler, useDiskCache: false);
            var ticket = proxy.Issue("https://img.example/cached.jpg").Substring("/vod/poster/".Length);

            using (var first = new MemoryStream())
                await proxy.ServeAsync(first, ticket, false, default);
            using (var second = new MemoryStream())
                await proxy.ServeAsync(second, ticket, false, default);
            Assert.AreEqual(1, handler.RequestedUris.Count, "a cached poster must be served without another upstream request");

            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var slowHandler = new StubHttpMessageHandler(async (_, ct) =>
            {
                await release.Task.WaitAsync(ct);
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 5, 6, 7, 8 }) };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                return response;
            });
            using var shared = new VodPosterProxy(slowHandler, useDiskCache: false);
            var sharedTicket = shared.Issue("https://img.example/shared.jpg").Substring("/vod/poster/".Length);
            var streams = Enumerable.Range(0, 4).Select(_ => new MemoryStream()).ToArray();
            var requests = streams.Select(stream => shared.ServeAsync(stream, sharedTicket, false, default)).ToArray();
            release.SetResult(true);
            await Task.WhenAll(requests);
            foreach (var stream in streams) stream.Dispose();
            Assert.AreEqual(1, slowHandler.RequestedUris.Count, "concurrent requests for one poster must share one upstream fetch");
        }
    }
}