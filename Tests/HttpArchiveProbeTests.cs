using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class HttpArchiveProbeTests
    {
        sealed class StubHandler : HttpMessageHandler
        {
            readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
            public int Calls { get; private set; }
            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult(_responder(request));
            }
        }

        [TestMethod]
        public async Task NonHttpUrls_ReturnInvalidWithoutSendingRequests()
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            Assert.AreEqual("非 HTTP 地址", await HttpArchiveProbe.DescribeAsync("rtsp://h/x", 1000, handler));
            Assert.AreEqual("无效地址", await HttpArchiveProbe.DescribeAsync("  ", 1000, handler));
            Assert.AreEqual(0, handler.Calls);
        }

        [TestMethod]
        public async Task StatusCode_502_IsReportedIncludingErrorBodySnippet()
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                ReasonPhrase = "Bad Gateway",
                Content = new StringContent("still redirected after 3 hops")
            });

            var verdict = await HttpArchiveProbe.DescribeAsync("http://relay.test/x?playseek=1-2", 1000, handler);

            Assert.AreEqual("502 Bad Gateway [still redirected after 3 hops]", verdict);
            Assert.AreEqual(1, handler.Calls);
        }

        [TestMethod]
        public async Task Redirects_AreFollowedAndRecordedUntilFinalStatus()
        {
            var calls = 0;
            var handler = new StubHandler(request =>
            {
                calls++;
                if (calls == 1)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("http://relay.test/final?playseek=1-2");
                    return redirect;
                }
                return new HttpResponseMessage(HttpStatusCode.Conflict) { ReasonPhrase = "Conflict" };
            });

            var verdict = await HttpArchiveProbe.DescribeAsync("http://relay.test/x", 1000, handler);

            Assert.AreEqual("302 Found → http://relay.test/final?playseek=1-2 → 409 Conflict", verdict);
            Assert.AreEqual(2, handler.Calls);
        }

        [TestMethod]
        public async Task RedirectLoop_StopsAfterMaximumHops()
        {
            var handler = new StubHandler(_ =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("http://relay.test/loop");
                return redirect;
            });

            var verdict = await HttpArchiveProbe.DescribeAsync("http://relay.test/x", 1000, handler);

            StringAssert.EndsWith(verdict, "重定向层数过多");
            Assert.AreEqual(3, handler.Calls);
        }

        [TestMethod]
        public async Task CredentialsInRedirect_AreMasked()
        {
            var handler = new StubHandler(_ =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("http://user:secret@relay.test/final");
                return redirect;
            });

            var verdict = await HttpArchiveProbe.DescribeAsync("http://relay.test/x", 1000, handler);

            StringAssert.Contains(verdict, "http://user:***@relay.test/final");
            Assert.IsFalse(verdict.Contains("secret", StringComparison.Ordinal));
        }
    }
}
