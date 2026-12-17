using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Shared HTTP stub: records every outbound URI and lets each test answer deterministically.
    /// No real socket, DNS lookup or proxy is involved.
    /// </summary>
    internal sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        private readonly object _sync = new object();

        public List<string> RequestedUris { get; } = new List<string>();

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            : this((request, _) => Task.FromResult(responder(request)))
        {
        }

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                RequestedUris.Add(request.RequestUri!.OriginalString);
            }
            return await _responder(request, cancellationToken).ConfigureAwait(false);
        }

        public static HttpResponseMessage Text(string body, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "audio/x-mpegurl")
            => new HttpResponseMessage(status)
            {
                Content = new StringContent(body ?? "", Encoding.UTF8, mediaType)
            };

        public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
            => Text(body, status, "application/json");
    }

    [TestClass]
    public class GatewayUrlPolicyTests
    {
        private const string Origin = "http://192.168.1.10:5140";

        private static GatewayBinding Rtp(string origin = Origin)
            => new GatewayBinding { Type = GatewayType.Rtp2Httpd, Origin = origin };

        [TestMethod]
        public void TryGetHttpUri_AcceptsOnlyAbsoluteHttpWithoutUserInfo()
        {
            Assert.IsTrue(GatewayUrlPolicy.TryGetHttpUri("http://192.168.1.10:5140/playlist.m3u", out var http));
            Assert.AreEqual("http", http.Scheme);
            Assert.IsTrue(GatewayUrlPolicy.TryGetHttpUri("  HTTPS://example.com/live.m3u8?x=1  ", out var https));
            Assert.AreEqual("https://example.com/live.m3u8?x=1", https.AbsoluteUri);

            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri(null, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("", out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("   ", out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("/relative/live.m3u8", out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("ftp://example.com/a", out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("file:///C:/a.m3u", out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("javascript:alert(1)", out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("rtsp://cam/live", out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("http://user:pass@example.com/live", out _));
            Assert.IsFalse(GatewayUrlPolicy.TryGetHttpUri("http://user@example.com/live", out _));
        }

        [TestMethod]
        public void GetOrigin_KeepsSchemeHostAndEffectivePortOnly()
        {
            Assert.AreEqual("http://example.com", GatewayUrlPolicy.GetOrigin(new Uri("HTTP://Example.COM:80/a/b?x=1#f")));
            Assert.AreEqual("https://example.com", GatewayUrlPolicy.GetOrigin(new Uri("https://Example.com:443/a")));
            Assert.AreEqual("http://example.com:8080", GatewayUrlPolicy.GetOrigin(new Uri("http://example.com:8080/a/b?x=1#f")));
            Assert.AreEqual("https://example.com:8443", GatewayUrlPolicy.GetOrigin(new Uri("https://example.com:8443/")));
            Assert.AreEqual("http://[::1]:5140", GatewayUrlPolicy.GetOrigin(new Uri("http://[::1]:5140/live")));

            Assert.AreEqual("", GatewayUrlPolicy.GetOrigin(new Uri("/relative", UriKind.Relative)));
            Assert.AreEqual("", GatewayUrlPolicy.GetOrigin(new Uri("ftp://example.com/a")));
            Assert.AreEqual("", GatewayUrlPolicy.GetOrigin(null!));
        }

        [TestMethod]
        public void IsSameOrigin_ComparesCanonicalSchemeHostAndEffectivePort()
        {
            Assert.IsTrue(GatewayUrlPolicy.IsSameOrigin(new Uri("http://192.168.1.10:5140/live"), Origin));
            Assert.IsTrue(GatewayUrlPolicy.IsSameOrigin(new Uri("HTTP://192.168.1.10:5140/live"), Origin + "/"));
            Assert.IsTrue(GatewayUrlPolicy.IsSameOrigin(new Uri("http://example.com:80/live"), "HTTP://EXAMPLE.COM/"));
            Assert.IsTrue(GatewayUrlPolicy.IsSameOrigin(new Uri("https://example.com:443/live"), "https://example.com"));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("https://192.168.1.10:5140/live"), Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("http://192.168.1.10:5141/live"), Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("http://192.168.1.11:5140/live"), Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("http://sub.192.168.1.10:5140/live"), Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("http://user@192.168.1.10:5140/live"), Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("http://user:pass@192.168.1.10:5140/live"), Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("rtsp://192.168.1.10:5140/live"), Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("/live", UriKind.Relative), Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(null!, Origin));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("http://192.168.1.10:5140/live"), ""));
            Assert.IsFalse(GatewayUrlPolicy.IsSameOrigin(new Uri("http://192.168.1.10:5140/live"), "not-an-origin"));
        }

        [TestMethod]
        public void NormalizeOriginText_CanonicalizesUriOriginsAndTrimsPlainText()
        {
            Assert.AreEqual("http://example.com", GatewayUrlPolicy.NormalizeOriginText("HTTP://Example.COM:80/"));
            Assert.AreEqual("https://example.com", GatewayUrlPolicy.NormalizeOriginText(" https://example.com:443/ "));
            Assert.AreEqual("http://example.com:8080", GatewayUrlPolicy.NormalizeOriginText("http://example.com:8080/prefix?x=1#f"));
            Assert.AreEqual("plain.example", GatewayUrlPolicy.NormalizeOriginText("  plain.example///  "));
        }

        [TestMethod]
        public void IssueUrl_AppendsTokenAndPreservesExistingQueryEncodingAndOrder()
        {
            var issued = GatewayUrlPolicy.IssueUrl(
                Rtp(),
                "tok",
                "http://192.168.1.10:5140/live?b=2&a=%2f%20x&sig=a=b%3D&flag");

            Assert.AreEqual(
                "http://192.168.1.10:5140/live?b=2&a=%2f%20x&sig=a=b%3D&flag&r2h-token=tok",
                issued);
        }

        [TestMethod]
        public void IssueUrl_EncodesTokenSpecialCharactersWithoutTrimming()
        {
            const string token = "a&b=c#d e%f+g/?.中";
            var issued = GatewayUrlPolicy.IssueUrl(Rtp(), token, "http://192.168.1.10:5140/live");

            Assert.AreEqual(
                "http://192.168.1.10:5140/live?r2h-token=" + Uri.EscapeDataString(token),
                issued);
            Assert.IsFalse(issued.Contains(token), issued);
            Assert.IsFalse(issued.Contains("#d"), issued);

            var spaced = GatewayUrlPolicy.IssueUrl(Rtp(), "  secret  ", "http://192.168.1.10:5140/live");
            Assert.AreEqual("http://192.168.1.10:5140/live?r2h-token=%20%20secret%20%20", spaced);

            var symbols = GatewayUrlPolicy.IssueUrl(Rtp(), "&=# token", "http://192.168.1.10:5140/live");
            Assert.AreEqual("http://192.168.1.10:5140/live?r2h-token=%26%3D%23%20token", symbols);
        }

        [TestMethod]
        public void IssueUrl_ReplacesConflictingTokenParametersAndKeepsFragmentLast()
        {
            var replaced = GatewayUrlPolicy.IssueUrl(
                Rtp(),
                "new",
                "http://192.168.1.10:5140/live?r2h-token=old&x=1&R2H-TOKEN=old2&r2h%2Dtoken=old3#frag");
            Assert.AreEqual("http://192.168.1.10:5140/live?x=1&r2h-token=new#frag", replaced);

            var noQuery = GatewayUrlPolicy.IssueUrl(Rtp(), "new", "http://192.168.1.10:5140/live#section?x=1");
            Assert.AreEqual("http://192.168.1.10:5140/live?r2h-token=new#section?x=1", noQuery);

            var withFragment = GatewayUrlPolicy.IssueUrl(Rtp(), "new", "http://192.168.1.10:5140/live?x=1#frag");
            Assert.AreEqual("http://192.168.1.10:5140/live?x=1&r2h-token=new#frag", withFragment);
        }

        [TestMethod]
        public void IssueUrl_LeavesUnboundUnsupportedAndCrossOriginUrlsAlone()
        {
            const string thirdParty = "http://cdn.example/live?r2h-token=upstream&sig=abc#f";

            Assert.AreEqual(thirdParty, GatewayUrlPolicy.IssueUrl(null, "tok", thirdParty));
            Assert.AreEqual(thirdParty, GatewayUrlPolicy.IssueUrl(
                new GatewayBinding { Type = GatewayType.OmniIptvEngine, Origin = Origin }, "tok", thirdParty));
            Assert.AreEqual(thirdParty, GatewayUrlPolicy.IssueUrl(Rtp(), null, thirdParty));
            Assert.AreEqual(thirdParty, GatewayUrlPolicy.IssueUrl(Rtp(), "", thirdParty));
            Assert.AreEqual(thirdParty, GatewayUrlPolicy.IssueUrl(Rtp(), "tok", thirdParty));
            Assert.AreEqual("http://192.168.1.10:5141/live?r2h-token=t", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", "http://192.168.1.10:5141/live?r2h-token=t"));
            Assert.AreEqual("https://192.168.1.10:5140/live", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", "https://192.168.1.10:5140/live"));
            Assert.AreEqual("http://user@192.168.1.10:5140/live", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", "http://user@192.168.1.10:5140/live"));
            Assert.AreEqual("http://user:pass@192.168.1.10:5140/live", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", "http://user:pass@192.168.1.10:5140/live"));
            Assert.AreEqual("rtsp://192.168.1.10:5140/live", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", "rtsp://192.168.1.10:5140/live"));
            Assert.AreEqual("udp://239.0.0.1:5000", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", "udp://239.0.0.1:5000"));
            Assert.AreEqual("/relative/live", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", "/relative/live"));
            Assert.AreEqual("", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", null));
            Assert.AreEqual("", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", ""));
            Assert.AreEqual("   ", GatewayUrlPolicy.IssueUrl(Rtp(), "tok", "   "));
        }

        [TestMethod]
        public void IssueUri_SignsCanonicalSameOriginUriOnly()
        {
            var canonical = new Uri("http://192.168.1.10:5140/live?x=1#f");
            var issued = GatewayUrlPolicy.IssueUri(Rtp(), "a&b", canonical);
            Assert.AreEqual("http://192.168.1.10:5140/live?x=1&r2h-token=a%26b#f", issued.AbsoluteUri);

            var thirdParty = new Uri("http://cdn.example/live?r2h-token=upstream");
            Assert.AreSame(thirdParty, GatewayUrlPolicy.IssueUri(Rtp(), "a&b", thirdParty));
            Assert.AreSame(canonical, GatewayUrlPolicy.IssueUri(
                new GatewayBinding { Type = GatewayType.OmniIptvEngine, Origin = Origin }, "a&b", canonical));
            Assert.AreSame(canonical, GatewayUrlPolicy.IssueUri(Rtp(), "", canonical));
            Assert.AreSame(canonical, GatewayUrlPolicy.IssueUri(null, "a&b", canonical));
            Assert.AreSame(canonical, GatewayUrlPolicy.IssueUri(Rtp("https://192.168.1.10:5140"), "a&b", canonical));
        }

        [TestMethod]
        public void StripQueryParameters_RemovesOnlyNamedSameOriginParameters()
        {
            const string raw = "http://192.168.1.10:5140/live?r2h-token=one&a=1&admin_token=two&b=%2f#frag";

            Assert.AreEqual("http://192.168.1.10:5140/live?a=1&admin_token=two&b=%2f#frag",
                GatewayUrlPolicy.StripRtpToken(raw, Origin));
            Assert.AreEqual("http://192.168.1.10:5140/live?a=1&b=%2f#frag",
                GatewayUrlPolicy.StripGatewayTokens(raw, Origin, GatewayType.OmniIptvEngine));
            Assert.AreEqual("http://192.168.1.10:5140/live?a=1&b=%2f#frag",
                GatewayUrlPolicy.StripGatewayTokens(raw, Origin, GatewayType.Rtp2Httpd).Replace("&r2h-token=one", "").Replace("&admin_token=two", ""));
            Assert.AreEqual("http://192.168.1.10:5140/live?r2h-token=one&admin_token=two&b=%2f#frag",
                GatewayUrlPolicy.StripQueryParameters(raw, Origin, "A"));
            Assert.AreEqual("http://192.168.1.10:5140/live?a=1&admin_token=two&b=%2f#frag",
                GatewayUrlPolicy.StripQueryParameters(raw, Origin, "R2H-TOKEN"));

            const string encodedRaw = "http://192.168.1.10:5140/live?r2h%2Dtoken=one&a=1&R2H%2DTOKEN=two&b=%2f#frag";
            Assert.AreEqual("http://192.168.1.10:5140/live?a=1&b=%2f#frag",
                GatewayUrlPolicy.StripRtpToken(encodedRaw, Origin));
            Assert.AreEqual("http://192.168.1.10:5140/live?a=1&b=%2f#frag",
                GatewayUrlPolicy.StripGatewayTokens(encodedRaw, Origin, GatewayType.OmniIptvEngine));

            const string thirdParty = "http://cdn.example/live?r2h-token=upstream&admin_token=other&x=1#f";
            Assert.AreEqual(thirdParty, GatewayUrlPolicy.StripQueryParameters(thirdParty, Origin, "r2h-token", "admin_token"));
            Assert.AreEqual("http://192.168.1.10:5141/live?r2h-token=x",
                GatewayUrlPolicy.StripQueryParameters("http://192.168.1.10:5141/live?r2h-token=x", Origin, "r2h-token"));

            Assert.AreEqual("http://192.168.1.10:5140/live?a=1&b=2",
                GatewayUrlPolicy.StripQueryParameters("http://192.168.1.10:5140/live?a=1&b=2", Origin, "r2h-token"));
            Assert.AreEqual("http://192.168.1.10:5140/live?a=1&b=2",
                GatewayUrlPolicy.StripQueryParameters("http://192.168.1.10:5140/live?a=1&b=2", Origin));
            Assert.AreEqual("http://192.168.1.10:5140/live", GatewayUrlPolicy.StripQueryParameters("http://192.168.1.10:5140/live?r2h-token", Origin, "r2h-token"));
            Assert.AreEqual("http://192.168.1.10:5140/live?x=1", GatewayUrlPolicy.StripQueryParameters("http://192.168.1.10:5140/live?r2h-token=&x=1", Origin, "r2h-token"));
            Assert.AreEqual("http://192.168.1.10:5140/live#frag?r2h-token=stay", GatewayUrlPolicy.StripRtpToken("http://192.168.1.10:5140/live#frag?r2h-token=stay", Origin));
            Assert.AreEqual(raw, GatewayUrlPolicy.StripQueryParameters(raw, "not-an-origin", "r2h-token"));
            Assert.AreEqual("", GatewayUrlPolicy.StripRtpToken(null, Origin));
            Assert.AreEqual("", GatewayUrlPolicy.StripRtpToken("", Origin));
        }

        [TestMethod]
        public void TryResolveSameOriginHttpUri_ResolvesSafeRelativeValuesAndRejectsUnsafeOnes()
        {
            var playlist = new Uri("http://192.168.1.10:5140/playlist.m3u");

            Assert.IsTrue(GatewayUrlPolicy.TryResolveSameOriginHttpUri("/epg.xml?v=1", playlist, out var absolute));
            Assert.AreEqual("http://192.168.1.10:5140/epg.xml?v=1", absolute.AbsoluteUri);
            Assert.IsTrue(GatewayUrlPolicy.TryResolveSameOriginHttpUri("  //192.168.1.10:5140/epg.xml  ", playlist, out var schemeRelative));
            Assert.AreEqual("http://192.168.1.10:5140/epg.xml", schemeRelative.AbsoluteUri);
            Assert.IsTrue(GatewayUrlPolicy.TryResolveSameOriginHttpUri("http://192.168.1.10:5140/epg.xml", playlist, out var full));
            Assert.AreEqual("http://192.168.1.10:5140/epg.xml", full.AbsoluteUri);

            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("http://cdn.example/epg.xml", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("https://192.168.1.10:5140/epg.xml", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("http://192.168.1.10:5141/epg.xml", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("http://user@192.168.1.10:5140/epg.xml", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("//cdn.example/epg.xml", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("javascript:alert(1)", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("?playseek={utc}", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("/catchup?start={utc:YmdHMS}", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri("", playlist, out _));
            Assert.IsFalse(GatewayUrlPolicy.TryResolveSameOriginHttpUri(null, playlist, out _));
        }
    }

    [TestClass]
    public class GatewayPlaylistNormalizerTests
    {
        private const string Origin = "http://192.168.1.10:5140";
        private static readonly Uri Playlist = new Uri("http://192.168.1.10:5140/playlist.m3u");
        private static readonly Uri OmniPlaylist = new Uri("http://192.168.1.10:8080/iptv.m3u");

        [TestMethod]
        public void NormalizeEpgUrl_StripsRtpTokenOnSameOriginAndPreservesOtherQueryAndFragment()
        {
            var safe = GatewayPlaylistNormalizer.NormalizeEpgUrl(
                "http://192.168.1.10:5140/epg.xml?v=7&r2h-token=secret&sig=a%3Db#guide",
                Playlist,
                GatewayType.Rtp2Httpd);

            Assert.AreEqual("http://192.168.1.10:5140/epg.xml?v=7&sig=a%3Db#guide", safe);
            Assert.IsFalse(safe.Contains("secret"), safe);
            Assert.IsFalse(safe.Contains("r2h-token"), safe);
        }

        [TestMethod]
        public void NormalizeEpgUrl_ResolvesRelativeDeclarationsBeforeStripping()
        {
            Assert.AreEqual("http://192.168.1.10:5140/epg.xml?v=7",
                GatewayPlaylistNormalizer.NormalizeEpgUrl("/epg.xml?v=7&r2h-token=secret", Playlist, GatewayType.Rtp2Httpd));
            Assert.AreEqual("http://192.168.1.10:5140/epg.xml?v=1",
                GatewayPlaylistNormalizer.NormalizeEpgUrl("//192.168.1.10:5140/epg.xml?r2h-token=secret&v=1", Playlist, GatewayType.Rtp2Httpd));
        }

        [TestMethod]
        public void NormalizeEpgUrl_LeavesThirdPartyAndDifferentOriginDeclarationsUntouched()
        {
            const string thirdParty = "http://cdn.example/epg.xml?r2h-token=externallySigned&v=1";
            Assert.AreEqual(thirdParty, GatewayPlaylistNormalizer.NormalizeEpgUrl(thirdParty, Playlist, GatewayType.Rtp2Httpd));
            Assert.AreEqual("http://192.168.1.10:5141/epg.xml?r2h-token=x",
                GatewayPlaylistNormalizer.NormalizeEpgUrl("http://192.168.1.10:5141/epg.xml?r2h-token=x", Playlist, GatewayType.Rtp2Httpd));
            Assert.AreEqual("https://192.168.1.10:5140/epg.xml?r2h-token=x",
                GatewayPlaylistNormalizer.NormalizeEpgUrl("https://192.168.1.10:5140/epg.xml?r2h-token=x", Playlist, GatewayType.Rtp2Httpd));
            Assert.AreEqual("http://cdn.example/epg.xml",
                GatewayPlaylistNormalizer.NormalizeEpgUrl("  http://cdn.example/epg.xml  ", Playlist, GatewayType.Rtp2Httpd));
            Assert.AreEqual("http://192.168.1.10:5140/not%20a%20url",
                GatewayPlaylistNormalizer.NormalizeEpgUrl("not a url", Playlist, GatewayType.Rtp2Httpd));

            Assert.AreEqual("", GatewayPlaylistNormalizer.NormalizeEpgUrl(null, Playlist, GatewayType.Rtp2Httpd));
            Assert.AreEqual("", GatewayPlaylistNormalizer.NormalizeEpgUrl("", Playlist, GatewayType.Rtp2Httpd));
            Assert.AreEqual("", GatewayPlaylistNormalizer.NormalizeEpgUrl("   ", Playlist, GatewayType.Rtp2Httpd));
        }

        [TestMethod]
        public void NormalizeEpgUrl_OmniStripsBothGatewayTokenNamesOnlyOnItsOwnOrigin()
        {
            Assert.AreEqual("http://192.168.1.10:8080/epg.xml?v=42#f",
                GatewayPlaylistNormalizer.NormalizeEpgUrl(
                    "http://192.168.1.10:8080/epg.xml?v=42&admin_token=adm&r2h-token=rtp#f",
                    OmniPlaylist,
                    GatewayType.OmniIptvEngine));
            Assert.AreEqual("http://192.168.1.10:8080/epg.xml?admin_token=adm",
                GatewayPlaylistNormalizer.NormalizeEpgUrl(
                    "http://192.168.1.10:8080/epg.xml?admin_token=adm",
                    OmniPlaylist,
                    GatewayType.Rtp2Httpd));
            Assert.AreEqual("http://cdn.example/epg.xml?admin_token=third",
                GatewayPlaylistNormalizer.NormalizeEpgUrl(
                    "http://cdn.example/epg.xml?admin_token=third",
                    OmniPlaylist,
                    GatewayType.OmniIptvEngine));
        }

        [TestMethod]
        public void SanitizeChannels_StripsSameOriginRtpTokensFromTagExtraSourcesAndCatchup()
        {
            var first = new Source { Url = Origin + "/rtp/239.1.1.1:5000?r2h-token=t1&fcc=1#frag" };
            var thirdParty = new Source { Url = "http://cdn.example/live?r2h-token=upstream&sign=abc" };
            var otherScheme = new Source { Url = "https://192.168.1.10:5140/live?r2h-token=t3" };
            var otherPort = new Source { Url = "http://192.168.1.10:5141/live?r2h-token=t4" };
            var rtsp = new Source { Url = "rtsp://192.168.1.10:5140/live?r2h-token=t5" };
            var channel = new Channel
            {
                Name = "One",
                Catchup = "default",
                CatchupSource = Origin + "/playback?playseek={utc:YmdHMS}-{utcend:YmdHMS}&r2h-token=t1&fcc=1",
                Tag = first,
                Sources = new List<Source> { first, thirdParty, otherScheme, otherPort, rtsp }
            };

            GatewayPlaylistNormalizer.SanitizeChannels(new[] { channel }, Playlist, GatewayType.Rtp2Httpd);

            Assert.AreEqual(Origin + "/rtp/239.1.1.1:5000?fcc=1#frag", first.Url);
            Assert.AreSame(first, channel.Tag);
            Assert.AreEqual("http://cdn.example/live?r2h-token=upstream&sign=abc", thirdParty.Url);
            Assert.AreEqual("https://192.168.1.10:5140/live?r2h-token=t3", otherScheme.Url);
            Assert.AreEqual("http://192.168.1.10:5141/live?r2h-token=t4", otherPort.Url);
            Assert.AreEqual("rtsp://192.168.1.10:5140/live?r2h-token=t5", rtsp.Url);
            Assert.AreEqual(
                Origin + "/playback?playseek={utc:YmdHMS}-{utcend:YmdHMS}&fcc=1",
                channel.CatchupSource);
            Assert.AreEqual("default", channel.Catchup);
            Assert.AreEqual("One", channel.Name);
        }

        [TestMethod]
        public void SanitizeChannels_OmniStripsBothTokensOnOriginOnly()
        {
            var onOrigin = new Source { Url = "http://192.168.1.10:8080/http/239.0.0.1:5000?admin_token=adm&r2h-token=rtp&x=1" };
            var thirdParty = new Source { Url = "http://cdn.example/live?admin_token=third&r2h-token=third" };
            var channel = new Channel
            {
                CatchupSource = "http://192.168.1.10:8080/playback?admin_token=adm&r2h-token=rtp&playseek={utc}",
                Tag = onOrigin,
                Sources = new List<Source> { onOrigin, thirdParty }
            };

            GatewayPlaylistNormalizer.SanitizeChannels(new[] { channel }, OmniPlaylist, GatewayType.OmniIptvEngine);

            Assert.AreEqual("http://192.168.1.10:8080/http/239.0.0.1:5000?x=1", onOrigin.Url);
            Assert.AreEqual("http://cdn.example/live?admin_token=third&r2h-token=third", thirdParty.Url);
            Assert.AreEqual("http://192.168.1.10:8080/playback?playseek={utc}", channel.CatchupSource);
        }

        [TestMethod]
        public void SanitizeChannels_StripsTokensFromRelativeSameOriginCatchupTemplates()
        {
            var relativeQuery = new Channel
            {
                CatchupSource = "?playseek={utc:YmdHMS}-{utcend:YmdHMS}&r2h-token=secret&fcc=1"
            };
            var relativePath = new Channel
            {
                CatchupSource = "/playback?playseek={utc}&r2h-token=secret&x=a%3Db#frag"
            };
            var thirdParty = new Channel
            {
                CatchupSource = "http://cdn.example/playback?playseek={utc}&r2h-token=upstream&fcc=1"
            };

            GatewayPlaylistNormalizer.SanitizeChannels(
                new[] { relativeQuery, relativePath, thirdParty }, Playlist, GatewayType.Rtp2Httpd);

            Assert.AreEqual("?playseek={utc:YmdHMS}-{utcend:YmdHMS}&fcc=1", relativeQuery.CatchupSource);
            Assert.AreEqual("/playback?playseek={utc}&x=a%3Db#frag", relativePath.CatchupSource);
            Assert.IsFalse(relativeQuery.CatchupSource.Contains("r2h-token"), relativeQuery.CatchupSource);
            Assert.IsFalse(relativePath.CatchupSource.Contains("secret"), relativePath.CatchupSource);
            Assert.AreEqual("http://cdn.example/playback?playseek={utc}&r2h-token=upstream&fcc=1", thirdParty.CatchupSource);
        }

        [TestMethod]
        public void SanitizeChannels_OmniStripsBothTokensFromRelativeCatchupTemplates()
        {
            var channel = new Channel
            {
                CatchupSource = "?playseek={utc}&admin_token=adm&r2h-token=rtp&fcc=1"
            };
            var plain = new Channel
            {
                CatchupSource = "?playseek={utc}&fcc=1"
            };

            GatewayPlaylistNormalizer.SanitizeChannels(
                new[] { channel, plain }, OmniPlaylist, GatewayType.OmniIptvEngine);

            Assert.AreEqual("?playseek={utc}&fcc=1", channel.CatchupSource);
            Assert.AreEqual("?playseek={utc}&fcc=1", plain.CatchupSource);
        }

        [TestMethod]
        public void SanitizeChannels_ToleratesNullsAndSharedSourceInstances()
        {
            var shared = new Source { Url = Origin + "/live?r2h-token=secret&x=1" };
            var first = new Channel { Tag = shared, Sources = new List<Source> { shared } };
            var second = new Channel { Sources = new List<Source> { shared, null! } };
            var channels = new List<Channel> { null!, first, second };

            GatewayPlaylistNormalizer.SanitizeChannels(channels, Playlist, GatewayType.Rtp2Httpd);
            Assert.AreEqual(Origin + "/live?x=1", shared.Url);
            Assert.AreSame(shared, first.Tag);
            Assert.AreEqual(2, second.Sources.Count);
            Assert.AreSame(shared, second.Sources[0]);
            Assert.IsNull(second.Sources[1]);

            GatewayPlaylistNormalizer.SanitizeChannels(null!, Playlist, GatewayType.Rtp2Httpd);
            GatewayPlaylistNormalizer.SanitizeChannels(channels, null!, GatewayType.Rtp2Httpd);
            var untouched = new Source { Url = Origin + "/live?r2h-token=secret" };
            GatewayPlaylistNormalizer.SanitizeChannels(new[] { new Channel { Sources = new List<Source> { untouched } } }, null!, GatewayType.Rtp2Httpd);
            Assert.AreEqual(Origin + "/live?r2h-token=secret", untouched.Url);
        }
    }

    [TestClass]
    public class GatewayCredentialCodecTests
    {
        [TestMethod]
        public void Protect_RoundTripsAndNeverStoresPlaintext()
        {
            const string token = "s3cr&t=值#% + /token";
            var protectedValue = GatewayCredentialCodec.Protect(token);

            Assert.IsTrue(protectedValue.StartsWith("sb-gw-v1:", StringComparison.Ordinal), protectedValue);
            Assert.AreNotEqual(token, protectedValue);
            Assert.IsFalse(protectedValue.Contains(token), protectedValue);
            Assert.IsFalse(protectedValue.Contains("s3cr&t"), protectedValue);

            var payload = Convert.FromBase64String(protectedValue.Substring("sb-gw-v1:".Length));
            var tokenBytes = Encoding.UTF8.GetBytes(token);
            Assert.IsFalse(ContainsSequence(payload, tokenBytes), "DPAPI payload must not contain the plaintext token bytes");

            var read = GatewayCredentialCodec.Unprotect(protectedValue);
            Assert.AreEqual(GatewaySecretState.Valid, read.State);
            Assert.AreEqual(token, read.Token);
            Assert.AreEqual("Valid", read.ToString());
            Assert.IsFalse(read.ToString().Contains(token), read.ToString());
        }

        [TestMethod]
        public void Protect_RejectsEmptyTokensButKeepsNonEmptyWhitespace()
        {
            Assert.ThrowsException<ArgumentException>(() => GatewayCredentialCodec.Protect(""));
            Assert.ThrowsException<ArgumentException>(() => GatewayCredentialCodec.Protect(null!));

            var read = GatewayCredentialCodec.Unprotect(GatewayCredentialCodec.Protect("  spaced token  "));
            Assert.AreEqual(GatewaySecretState.Valid, read.State);
            Assert.AreEqual("  spaced token  ", read.Token);
        }

        [TestMethod]
        public void Unprotect_DistinguishesMissingFromInvalidAndDamagedCiphertext()
        {
            foreach (var missing in new[] { null, "" })
            {
                var read = GatewayCredentialCodec.Unprotect(missing);
                Assert.AreEqual(GatewaySecretState.Missing, read.State);
                Assert.IsNull(read.Token);
            }

            var invalidValues = new[]
            {
                "plain-token",
                "sb-gw-v1:",
                "sb-gw-v2:AAAA",
                "sb-gw-v1:not base64 !!",
                "sb-gw-v1:AAAA",
                GatewayCredentialCodec.Protect("valid-token") + "AAAA",
                GatewayCredentialCodec.Protect("valid-token").Substring(0, 20)
            };
            foreach (var invalid in invalidValues)
            {
                var read = GatewayCredentialCodec.Unprotect(invalid);
                Assert.AreEqual(GatewaySecretState.Invalid, read.State, invalid);
                Assert.IsNull(read.Token, invalid);
            }
        }

        private static bool ContainsSequence(byte[] haystack, byte[] needle)
        {
            for (var i = 0; i <= haystack.Length - needle.Length; i++)
            {
                var match = true;
                for (var j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] == needle[j]) continue;
                    match = false;
                    break;
                }
                if (match) return true;
            }
            return false;
        }
    }

    [TestClass]
    public class GatewayDiscoveryServiceTests
    {
        private const string RtpOrigin = "http://192.168.1.10:5140";
        private const string OmniOrigin = "http://192.168.1.10:8080";
        private static readonly Uri RtpPlaylist = new Uri(RtpOrigin + "/playlist.m3u");
        private static readonly Uri OmniPlaylist = new Uri(OmniOrigin + "/iptv.m3u");

        private const string RtpPlaylistBody =
            "#EXTM3U url-tvg=\"http://192.168.1.10:5140/epg.xml?v=9&r2h-token=leak\"\n" +
            "#EXTINF:-1 tvg-id=\"a\" group-title=\"G\",Alpha\n" +
            "http://192.168.1.10:5140/rtp/239.0.0.1:5000?r2h-token=leak&fcc=1\n" +
            "#EXTINF:-1 tvg-id=\"b\" group-title=\"G\",Beta\n" +
            "http://cdn.example/live?r2h-token=upstream\n";

        [TestMethod]
        public void BuildDefaultEndpoints_ReturnsRtpAndOmniDefaultPaths()
        {
            var endpoints = GatewayDiscoveryService.BuildDefaultEndpoints("192.168.1.10", 5140);

            Assert.AreEqual(2, endpoints.Count);
            Assert.AreEqual(GatewayType.Rtp2Httpd, endpoints[0].Type);
            Assert.AreEqual("http://192.168.1.10:5140/playlist.m3u", endpoints[0].PlaylistUri.AbsoluteUri);
            Assert.AreEqual(GatewayType.OmniIptvEngine, endpoints[1].Type);
            Assert.AreEqual("http://192.168.1.10:5140/iptv.m3u", endpoints[1].PlaylistUri.AbsoluteUri);

            var secure = GatewayDiscoveryService.BuildDefaultEndpoints("Example.COM", 8443, "https");
            Assert.AreEqual("https://example.com:8443/playlist.m3u", secure[0].PlaylistUri.AbsoluteUri);
            Assert.AreEqual("https://example.com:8443/iptv.m3u", secure[1].PlaylistUri.AbsoluteUri);

            var ipv6 = GatewayDiscoveryService.BuildDefaultEndpoints("::1", 8080);
            Assert.AreEqual("http://[::1]:8080/playlist.m3u", ipv6[0].PlaylistUri.AbsoluteUri);
            Assert.AreEqual("http://[::1]:8080/iptv.m3u", ipv6[1].PlaylistUri.AbsoluteUri);
        }

        [TestMethod]
        public void BuildDefaultEndpoints_RejectsInvalidArguments()
        {
            Assert.ThrowsException<ArgumentException>(() => GatewayDiscoveryService.BuildDefaultEndpoints(null!, 5140));
            Assert.ThrowsException<ArgumentException>(() => GatewayDiscoveryService.BuildDefaultEndpoints("", 5140));
            Assert.ThrowsException<ArgumentException>(() => GatewayDiscoveryService.BuildDefaultEndpoints("   ", 5140));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => GatewayDiscoveryService.BuildDefaultEndpoints("192.168.1.10", 0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => GatewayDiscoveryService.BuildDefaultEndpoints("192.168.1.10", -1));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => GatewayDiscoveryService.BuildDefaultEndpoints("192.168.1.10", 65536));
            Assert.ThrowsException<ArgumentException>(() => GatewayDiscoveryService.BuildDefaultEndpoints("192.168.1.10", 5140, "ftp"));
            Assert.ThrowsException<ArgumentException>(() => GatewayDiscoveryService.BuildDefaultEndpoints("192.168.1.10", 5140, ""));
        }

        [TestMethod]
        public void TryParseManualHost_AcceptsHostPortAndHttpHttpsOrigins()
        {
            Assert.IsTrue(GatewayDiscoveryService.TryParseManualHost("192.168.1.10:8080", out var plain));
            Assert.AreEqual("http://192.168.1.10:8080/", plain.AbsoluteUri);

            Assert.IsTrue(GatewayDiscoveryService.TryParseManualHost("  192.168.1.10:8080/  ", out var trimmed));
            Assert.AreEqual("http://192.168.1.10:8080/", trimmed.AbsoluteUri);

            Assert.IsTrue(GatewayDiscoveryService.TryParseManualHost("http://192.168.1.10:8080", out var http));
            Assert.AreEqual("http://192.168.1.10:8080/", http.AbsoluteUri);

            Assert.IsTrue(GatewayDiscoveryService.TryParseManualHost("https://192.168.1.10:8443/", out var https));
            Assert.AreEqual("https://192.168.1.10:8443/", https.AbsoluteUri);

            Assert.IsTrue(GatewayDiscoveryService.TryParseManualHost("http://Example.COM:80", out var defaultHttp));
            Assert.AreEqual("http", defaultHttp.Scheme);
            Assert.AreEqual("example.com", defaultHttp.Host);
            Assert.AreEqual(80, defaultHttp.Port);
            Assert.AreEqual("/", defaultHttp.AbsolutePath);
            Assert.AreEqual("", defaultHttp.Query);
            Assert.AreEqual("", defaultHttp.Fragment);
            Assert.AreEqual("", defaultHttp.UserInfo);

            Assert.IsTrue(GatewayDiscoveryService.TryParseManualHost("https://example.com", out var defaultHttps));
            Assert.AreEqual("https", defaultHttps.Scheme);
            Assert.AreEqual(443, defaultHttps.Port);
            Assert.AreEqual("/", defaultHttps.AbsolutePath);

            Assert.IsTrue(GatewayDiscoveryService.TryParseManualHost("[::1]:8080", out var ipv6));
            Assert.AreEqual(8080, ipv6.Port);
            Assert.AreEqual("http", ipv6.Scheme);
        }

        [TestMethod]
        public void TryParseManualHost_RejectsPathsQueriesFragmentsCredentialsAndOtherSchemes()
        {
            var invalid = new[]
            {
                null,
                "",
                "   ",
                "192.168.1.10:8080/playlist.m3u",
                "http://192.168.1.10:8080/playlist.m3u",
                "http://192.168.1.10:8080/prefix",
                "http://192.168.1.10:8080//",
                "http://192.168.1.10:8080/?x=1",
                "http://192.168.1.10:8080?x=1",
                "http://192.168.1.10:8080/#frag",
                "http://192.168.1.10:8080#frag",
                "http://user:pass@192.168.1.10:8080",
                "http://user@192.168.1.10:8080",
                "ftp://192.168.1.10:21",
                "file:///C:/playlist.m3u",
                "not a host:8080",
                "http://",
                "http://192.168.1.10:8080/play list"
            };

            foreach (var input in invalid)
            {
                var parsed = GatewayDiscoveryService.TryParseManualHost(input, out var origin);
                Assert.IsFalse(parsed, "Expected rejection for: " + (input ?? "<null>"));
                Assert.IsNull(origin, "No origin should be produced for: " + (input ?? "<null>"));
            }
        }

        [TestMethod]
        public void BuildManualEndpoints_UsesParsedSchemeHostAndPort()
        {
            using var service = new GatewayDiscoveryService();

            var https = service.BuildManualEndpoints("https://192.168.1.10:8443/");
            Assert.AreEqual(2, https.Count);
            Assert.AreEqual("https://192.168.1.10:8443/playlist.m3u", https[0].PlaylistUri.AbsoluteUri);
            Assert.AreEqual("https://192.168.1.10:8443/iptv.m3u", https[1].PlaylistUri.AbsoluteUri);
            Assert.AreEqual(GatewayType.Rtp2Httpd, https[0].Type);
            Assert.AreEqual(GatewayType.OmniIptvEngine, https[1].Type);

            var implicitHttp = service.BuildManualEndpoints("192.168.1.10:5140");
            Assert.AreEqual("http://192.168.1.10:5140/playlist.m3u", implicitHttp[0].PlaylistUri.AbsoluteUri);
            Assert.AreEqual("http://192.168.1.10:5140/iptv.m3u", implicitHttp[1].PlaylistUri.AbsoluteUri);

            var ipv6 = service.BuildManualEndpoints("[::1]:8080");
            Assert.AreEqual("http://[::1]:8080/playlist.m3u", ipv6[0].PlaylistUri.AbsoluteUri);
            Assert.AreEqual("http://[::1]:8080/iptv.m3u", ipv6[1].PlaylistUri.AbsoluteUri);
        }

        [TestMethod]
        public void BuildManualEndpoints_RejectsInvalidInput()
        {
            using var service = new GatewayDiscoveryService();
            Assert.ThrowsException<ArgumentException>(() => service.BuildManualEndpoints(null!));
            Assert.ThrowsException<ArgumentException>(() => service.BuildManualEndpoints(""));
            Assert.ThrowsException<ArgumentException>(() => service.BuildManualEndpoints("http://192.168.1.10:8080/playlist.m3u"));
            Assert.ThrowsException<ArgumentException>(() => service.BuildManualEndpoints("http://user:pass@192.168.1.10:8080"));
            Assert.ThrowsException<ArgumentException>(() => service.BuildManualEndpoints("http://192.168.1.10:8080/?x=1"));
        }

        [TestMethod]
        public async Task ProbeAsync_ValidatesCanonicalUriAndExpectedPathBeforeAnyRequest()
        {
            var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text(RtpPlaylistBody));
            using var http = new GatewayHttpClient(handler);
            using var service = new GatewayDiscoveryService(http);

            await Assert.ThrowsExceptionAsync<ArgumentNullException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, null!, null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, new Uri("/playlist.m3u", UriKind.Relative), null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, new Uri("ftp://192.168.1.10:5140/playlist.m3u"), null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, new Uri("http://user@192.168.1.10:5140/playlist.m3u"), null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, new Uri("http://user:pass@192.168.1.10:5140/playlist.m3u"), null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, new Uri(RtpOrigin + "/playlist.m3u?x=1"), null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, new Uri(RtpOrigin + "/playlist.m3u#frag"), null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, OmniPlaylist, null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.OmniIptvEngine, RtpPlaylist, null, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(
                () => service.ProbeAsync(GatewayType.Rtp2Httpd, new Uri(RtpOrigin + "/other.m3u"), null, CancellationToken.None));

            Assert.AreEqual(0, handler.RequestedUris.Count);
        }

        [TestMethod]
        public async Task ProbeAsync_RtpWithoutToken_ReportsNoAuthRequiredAndSanitizesEpgUri()
        {
            var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text(RtpPlaylistBody));
            using var http = new GatewayHttpClient(handler);
            using var service = new GatewayDiscoveryService(http);

            var probe = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, null, CancellationToken.None);

            Assert.AreEqual(GatewayType.Rtp2Httpd, probe.Type);
            Assert.AreEqual("192.168.1.10", probe.Host);
            Assert.AreEqual(5140, probe.Port);
            Assert.IsTrue(probe.IsReachable);
            Assert.IsTrue(probe.IsIdentityConfirmed);
            Assert.AreEqual(GatewayAuthState.NoAuthRequired, probe.AuthState);
            Assert.AreEqual(GatewayProbeIssue.None, probe.Issue);
            Assert.AreEqual(2, probe.ChannelCount);
            Assert.IsTrue(probe.IsVerified);
            Assert.AreEqual(RtpPlaylist.AbsoluteUri, probe.PlaylistUri!.AbsoluteUri);
            Assert.AreEqual("http://192.168.1.10:5140/epg.xml?v=9", probe.EpgUri!.AbsoluteUri);
            Assert.IsNull(probe.Version);
            Assert.AreEqual(1, handler.RequestedUris.Count);
            Assert.AreEqual(RtpOrigin + "/playlist.m3u", handler.RequestedUris[0]);
            Assert.IsFalse(probe.EpgUri!.AbsoluteUri.Contains("r2h-token"), probe.EpgUri!.AbsoluteUri);
            Assert.IsFalse(probe.EpgUri!.AbsoluteUri.Contains("leak"), probe.EpgUri!.AbsoluteUri);
        }

        [TestMethod]
        public async Task ProbeAsync_RtpWithToken_EncodesTokenAndReportsAuthenticated()
        {
            const string token = "a&b=c#d e中";
            var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text(RtpPlaylistBody));
            using var http = new GatewayHttpClient(handler);
            using var service = new GatewayDiscoveryService(http);

            var probe = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, token, CancellationToken.None);

            Assert.AreEqual(1, handler.RequestedUris.Count);
            Assert.AreEqual(RtpOrigin + "/playlist.m3u?r2h-token=" + Uri.EscapeDataString(token), handler.RequestedUris[0]);
            Assert.IsFalse(handler.RequestedUris[0].Contains(token), handler.RequestedUris[0]);
            Assert.AreEqual(GatewayAuthState.Authenticated, probe.AuthState);
            Assert.AreEqual(GatewayProbeIssue.None, probe.Issue);
            Assert.IsTrue(probe.IsVerified);
            Assert.AreEqual(2, probe.ChannelCount);
            Assert.IsFalse(probe.ToString().Contains(token), probe.ToString());
            Assert.IsFalse(probe.DisplayName.Contains(token), probe.DisplayName);
            Assert.IsFalse(probe.PlaylistUri!.AbsoluteUri.Contains("r2h-token"), probe.PlaylistUri!.AbsoluteUri);
            Assert.IsFalse(probe.EpgUri!.AbsoluteUri.Contains("r2h-token"), probe.EpgUri!.AbsoluteUri);
        }

        [TestMethod]
        public async Task ProbeAsync_RtpAccessDenied_ReportsNeedsTokenOrTokenInvalidWithoutVerifying()
        {
            foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
            {
                var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("", status));
                using var http = new GatewayHttpClient(handler);
                using var service = new GatewayDiscoveryService(http);

                var anonymous = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, null, CancellationToken.None);
                Assert.AreEqual(GatewayProbeIssue.AccessDenied, anonymous.Issue);
                Assert.AreEqual(GatewayAuthState.NeedsToken, anonymous.AuthState);
                Assert.IsTrue(anonymous.IsReachable);
                Assert.IsFalse(anonymous.IsIdentityConfirmed);
                Assert.IsFalse(anonymous.IsVerified);
                Assert.IsNull(anonymous.ChannelCount);

                var withBadToken = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, "wrong", CancellationToken.None);
                Assert.AreEqual(GatewayProbeIssue.AccessDenied, withBadToken.Issue);
                Assert.AreEqual(GatewayAuthState.TokenInvalid, withBadToken.AuthState);
                Assert.IsTrue(withBadToken.IsReachable);
                Assert.IsFalse(withBadToken.IsIdentityConfirmed);
                Assert.IsFalse(withBadToken.IsVerified);
                Assert.IsNull(withBadToken.ChannelCount);
            }
        }

        [TestMethod]
        public async Task ProbeAsync_RtpMapsNonPlaylistEmptyHttpAndTransportFailures()
        {
            using (var http = new GatewayHttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("<html>login</html>", mediaType: "text/html"))))
            using (var service = new GatewayDiscoveryService(http))
            {
                var probe = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, null, CancellationToken.None);
                Assert.AreEqual(GatewayProbeIssue.NotPlaylist, probe.Issue);
                Assert.IsTrue(probe.IsReachable);
                Assert.IsFalse(probe.IsVerified);
                Assert.IsNull(probe.ChannelCount);
            }

            using (var http = new GatewayHttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("#EXTM3U\n#EXTINF:-1,NoUrl\n"))))
            using (var service = new GatewayDiscoveryService(http))
            {
                var probe = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, null, CancellationToken.None);
                Assert.AreEqual(GatewayProbeIssue.EmptyPlaylist, probe.Issue);
                Assert.IsTrue(probe.IsReachable);
                Assert.IsFalse(probe.IsVerified);
                Assert.IsNull(probe.ChannelCount);
            }

            using (var http = new GatewayHttpClient(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("error", HttpStatusCode.InternalServerError))))
            using (var service = new GatewayDiscoveryService(http))
            {
                var probe = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, null, CancellationToken.None);
                Assert.AreEqual(GatewayProbeIssue.HttpError, probe.Issue);
                Assert.IsTrue(probe.IsReachable);
                Assert.IsFalse(probe.IsIdentityConfirmed);
                Assert.IsFalse(probe.IsVerified);
            }

            using (var http = new GatewayHttpClient(new StubHttpMessageHandler(_ => throw new HttpRequestException("offline"))))
            using (var service = new GatewayDiscoveryService(http))
            {
                var probe = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, null, CancellationToken.None);
                Assert.AreEqual(GatewayProbeIssue.Unreachable, probe.Issue);
                Assert.IsFalse(probe.IsReachable);
                Assert.IsFalse(probe.IsIdentityConfirmed);
                Assert.IsFalse(probe.IsVerified);
            }
        }

        [TestMethod]
        public async Task ProbeAsync_RtpReportsTimeout()
        {
            var handler = new StubHttpMessageHandler(async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return StubHttpMessageHandler.Text(RtpPlaylistBody);
            });
            using var http = new GatewayHttpClient(handler);
            using var service = new GatewayDiscoveryService(http);

            var probe = await service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, null, CancellationToken.None, timeoutMs: 80);

            Assert.AreEqual(GatewayProbeIssue.Timeout, probe.Issue);
            Assert.IsFalse(probe.IsReachable);
            Assert.IsFalse(probe.IsVerified);
        }

        [TestMethod]
        public async Task ProbeAsync_RtpReportsCallerCancellation()
        {
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new StubHttpMessageHandler(async (_, cancellationToken) =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return StubHttpMessageHandler.Text(RtpPlaylistBody);
            });
            using var http = new GatewayHttpClient(handler);
            using var service = new GatewayDiscoveryService(http);
            using var cts = new CancellationTokenSource();

            var pending = service.ProbeAsync(GatewayType.Rtp2Httpd, RtpPlaylist, null, cts.Token, timeoutMs: 5000);
            await started.Task;
            cts.Cancel();
            var probe = await pending;

            Assert.AreEqual(GatewayProbeIssue.Cancelled, probe.Issue);
            Assert.IsFalse(probe.IsReachable);
            Assert.IsFalse(probe.IsVerified);
        }

        [TestMethod]
        public async Task ProbeAsync_OmniNeverSendsTokenAndUsesHealthThenPlaylist()
        {
            const string secret = "admin-secret-token";
            var playlistBody =
                "#EXTM3U x-tvg-url=\"http://192.168.1.10:8080/epg.xml?v=42&admin_token=secret&r2h-token=leak\"\n" +
                "#EXTINF:-1 tvg-id=\"one\" group-title=\"Omni\",One\n" +
                "http://192.168.1.10:8080/http/239.0.0.1:5000?admin_token=secret\n";
            var handler = new StubHttpMessageHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/api/health") return StubHttpMessageHandler.Json("{\"status\":\"ok\",\"version\":\"1.5.2\"}");
                if (path == "/iptv.m3u") return StubHttpMessageHandler.Text(playlistBody);
                return StubHttpMessageHandler.Text("unexpected", HttpStatusCode.NotFound);
            });
            using var http = new GatewayHttpClient(handler);
            using var service = new GatewayDiscoveryService(http);

            var probe = await service.ProbeAsync(GatewayType.OmniIptvEngine, OmniPlaylist, secret, CancellationToken.None);

            CollectionAssert.AreEqual(new[] { OmniOrigin + "/api/health", OmniOrigin + "/iptv.m3u" }, handler.RequestedUris);
            foreach (var requested in handler.RequestedUris)
            {
                Assert.IsFalse(requested.Contains(secret), requested);
                Assert.IsFalse(requested.Contains("admin_token"), requested);
                Assert.IsFalse(requested.Contains("r2h-token"), requested);
                Assert.IsFalse(requested.Contains('?'), requested);
            }

            Assert.AreEqual(GatewayType.OmniIptvEngine, probe.Type);
            Assert.AreEqual("1.5.2", probe.Version);
            Assert.AreEqual(GatewayAuthState.NoAuthRequired, probe.AuthState);
            Assert.AreEqual(GatewayProbeIssue.None, probe.Issue);
            Assert.IsTrue(probe.IsReachable);
            Assert.IsTrue(probe.IsIdentityConfirmed);
            Assert.IsTrue(probe.IsVerified);
            Assert.AreEqual(1, probe.ChannelCount);
            Assert.AreEqual("http://192.168.1.10:8080/epg.xml?v=42", probe.EpgUri!.AbsoluteUri);
            Assert.IsFalse(probe.EpgUri!.AbsoluteUri.Contains("admin_token"), probe.EpgUri!.AbsoluteUri);
            Assert.IsFalse(probe.EpgUri!.AbsoluteUri.Contains("r2h-token"), probe.EpgUri!.AbsoluteUri);
            Assert.IsFalse(probe.ToString().Contains(secret), probe.ToString());
            Assert.IsFalse(probe.DisplayName.Contains(secret), probe.DisplayName);
        }

        [TestMethod]
        public async Task ProbeAsync_OmniRequiresValidHealthVersionBeforeFetchingPlaylist()
        {
            foreach (var healthResponse in new[]
            {
                StubHttpMessageHandler.Json("{\"status\":\"ok\"}"),
                StubHttpMessageHandler.Json("{\"status\":\"ok\",\"version\":\"  \"}"),
                StubHttpMessageHandler.Text("<html>not json</html>", HttpStatusCode.OK, "text/html"),
                StubHttpMessageHandler.Text("not found", HttpStatusCode.NotFound)
            })
            {
                var responded = healthResponse;
                var handler = new StubHttpMessageHandler(_ => responded);
                using var http = new GatewayHttpClient(handler);
                using var service = new GatewayDiscoveryService(http);

                var probe = await service.ProbeAsync(GatewayType.OmniIptvEngine, OmniPlaylist, null, CancellationToken.None);

                Assert.AreEqual(GatewayProbeIssue.NotGateway, probe.Issue);
                Assert.IsTrue(probe.IsReachable);
                Assert.IsFalse(probe.IsIdentityConfirmed);
                Assert.IsFalse(probe.IsVerified);
                Assert.IsNull(probe.ChannelCount);
                CollectionAssert.AreEqual(new[] { OmniOrigin + "/api/health" }, handler.RequestedUris);
            }
        }

        [TestMethod]
        public async Task ProbeAsync_OmniHealthTransportFailuresAreMapped()
        {
            using (var http = new GatewayHttpClient(new StubHttpMessageHandler(_ => throw new HttpRequestException("offline"))))
            using (var service = new GatewayDiscoveryService(http))
            {
                var probe = await service.ProbeAsync(GatewayType.OmniIptvEngine, OmniPlaylist, null, CancellationToken.None);
                Assert.AreEqual(GatewayProbeIssue.Unreachable, probe.Issue);
                Assert.IsFalse(probe.IsReachable);
                Assert.IsFalse(probe.IsVerified);
            }

            var handler = new StubHttpMessageHandler(async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return StubHttpMessageHandler.Json("{\"version\":\"1\"}");
            });
            using (var http = new GatewayHttpClient(handler))
            using (var service = new GatewayDiscoveryService(http))
            {
                var probe = await service.ProbeAsync(GatewayType.OmniIptvEngine, OmniPlaylist, null, CancellationToken.None, timeoutMs: 80);
                Assert.AreEqual(GatewayProbeIssue.Timeout, probe.Issue);
                Assert.IsFalse(probe.IsReachable);
                Assert.IsFalse(probe.IsVerified);
            }
        }

        [TestMethod]
        public async Task ProbeAsync_OmniPlaylistFailuresKeepConfirmedVersionButNeverVerify()
        {
            const string health = "{\"version\":\"2.0.0\"}";

            async Task<GatewayProbe> RunAsync(Func<HttpRequestMessage, string, HttpResponseMessage> playlistResponder)
            {
                var handler = new StubHttpMessageHandler(request =>
                {
                    if (request.RequestUri!.AbsolutePath == "/api/health") return StubHttpMessageHandler.Json(health);
                    return playlistResponder(request, request.RequestUri.AbsolutePath);
                });
                using var http = new GatewayHttpClient(handler);
                using var service = new GatewayDiscoveryService(http);
                return await service.ProbeAsync(GatewayType.OmniIptvEngine, OmniPlaylist, null, CancellationToken.None);
            }

            var denied401 = await RunAsync((_, _) => StubHttpMessageHandler.Text("", HttpStatusCode.Unauthorized));
            Assert.AreEqual(GatewayProbeIssue.AccessDenied, denied401.Issue);
            Assert.AreEqual("2.0.0", denied401.Version);
            Assert.IsTrue(denied401.IsReachable);
            Assert.IsTrue(denied401.IsIdentityConfirmed);
            Assert.IsFalse(denied401.IsVerified);

            var denied403 = await RunAsync((_, _) => StubHttpMessageHandler.Text("", HttpStatusCode.Forbidden));
            Assert.AreEqual(GatewayProbeIssue.AccessDenied, denied403.Issue);
            Assert.AreEqual("2.0.0", denied403.Version);
            Assert.IsFalse(denied403.IsVerified);

            var serverError = await RunAsync((_, _) => StubHttpMessageHandler.Text("error", HttpStatusCode.InternalServerError));
            Assert.AreEqual(GatewayProbeIssue.HttpError, serverError.Issue);
            Assert.AreEqual("2.0.0", serverError.Version);
            Assert.IsFalse(serverError.IsVerified);

            var notPlaylist = await RunAsync((_, _) => StubHttpMessageHandler.Text("<html>oops</html>", mediaType: "text/html"));
            Assert.AreEqual(GatewayProbeIssue.NotPlaylist, notPlaylist.Issue);
            Assert.AreEqual("2.0.0", notPlaylist.Version);
            Assert.IsTrue(notPlaylist.IsReachable);
            Assert.IsFalse(notPlaylist.IsVerified);

            var empty = await RunAsync((_, _) => StubHttpMessageHandler.Text("#EXTM3U\n#EXTINF:-1,NoUrl\n"));
            Assert.AreEqual(GatewayProbeIssue.EmptyPlaylist, empty.Issue);
            Assert.AreEqual("2.0.0", empty.Version);
            Assert.IsFalse(empty.IsVerified);

            var transportFailure = await RunAsync((_, _) => throw new HttpRequestException("playlist offline"));
            Assert.AreEqual(GatewayProbeIssue.Unreachable, transportFailure.Issue);
            Assert.AreEqual("2.0.0", transportFailure.Version);
            Assert.IsTrue(transportFailure.IsReachable);
            Assert.IsTrue(transportFailure.IsIdentityConfirmed);
            Assert.IsFalse(transportFailure.IsVerified);
        }
    }

    [TestClass]
    public class LanGatewayScannerTests
    {
        [TestMethod]
        public void GetHostAddress_AddsOffsetToNetworkBaseAndValidatesRange()
        {
            var slash24 = new GatewayScanRange
            {
                Network = "192.168.1.0/24",
                BaseAddress = "192.168.1.0",
                Start = 1,
                End = 254,
                HostBitMask = 8
            };
            Assert.AreEqual("192.168.1.1", LanGatewayScanner.GetHostAddress(slash24, 1));
            Assert.AreEqual("192.168.1.254", LanGatewayScanner.GetHostAddress(slash24, 254));

            var slash28 = new GatewayScanRange
            {
                Network = "10.0.0.16/28",
                BaseAddress = "10.0.0.16",
                Start = 1,
                End = 14,
                HostBitMask = 4
            };
            Assert.AreEqual("10.0.0.17", LanGatewayScanner.GetHostAddress(slash28, 1));
            Assert.AreEqual("10.0.0.30", LanGatewayScanner.GetHostAddress(slash28, 14));

            Assert.ThrowsException<ArgumentNullException>(() => LanGatewayScanner.GetHostAddress(null!, 1));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => LanGatewayScanner.GetHostAddress(slash28, 0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => LanGatewayScanner.GetHostAddress(slash28, 15));
        }
    }

    [TestClass]
    public class GatewayFastScanTests
    {
        private static GatewayScanRange CreateRange() => new GatewayScanRange
        {
            Network = "10.0.0.0/29",
            BaseAddress = "10.0.0.0",
            LocalAddress = "10.0.0.2",
            GatewayAddresses = new[] { "10.0.0.1" },
            HostBitMask = 3,
            Start = 1,
            End = 3
        };

        [TestMethod]
        public async Task ScanForTestAsync_DefaultGatewaysAndDefaultPortsRunBeforeSubnetAndAlternatePorts()
        {
            var attempts = new ConcurrentQueue<(string Host, int Port)>();
            var probeCalls = 0;
            using var service = new GatewayDiscoveryService();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var priorityHosts = new[] { "10.0.0.1", "10.0.0.2", "127.0.0.1" };
            var defaultPorts = new[] { 5140, 8080 };

            await service.ScanForTestAsync(
                new[] { CreateRange() },
                _ => Task.CompletedTask,
                (host, port, _, _) =>
                {
                    attempts.Enqueue((host, port));
                    return Task.FromResult(false);
                },
                (_, _, _, _) =>
                {
                    Interlocked.Increment(ref probeCalls);
                    return Task.FromResult(new GatewayProbe());
                },
                timeout.Token,
                maxConcurrency: 8);

            var all = attempts.ToArray();
            var expectedPriorityDefaults = (
                from host in priorityHosts
                from port in defaultPorts
                select (Host: host, Port: port)).ToArray();
            var expectedPriorityAlternates = (
                from host in priorityHosts
                from port in GatewayDiscoveryService.AlternatePorts
                select (Host: host, Port: port)).ToArray();
            var expectedSweepDefaults = defaultPorts.Select(port => ("10.0.0.3", port)).ToArray();
            var expectedSweepAlternates = GatewayDiscoveryService.AlternatePorts
                .Select(port => ("10.0.0.3", port)).ToArray();

            Assert.AreEqual(
                expectedPriorityDefaults.Length + expectedPriorityAlternates.Length +
                expectedSweepDefaults.Length + expectedSweepAlternates.Length,
                all.Length);
            CollectionAssert.AreEquivalent(expectedPriorityDefaults, all.Take(expectedPriorityDefaults.Length).ToArray());
            CollectionAssert.AreEquivalent(
                expectedPriorityAlternates,
                all.Skip(expectedPriorityDefaults.Length).Take(expectedPriorityAlternates.Length).ToArray());
            CollectionAssert.AreEquivalent(
                expectedSweepDefaults,
                all.Skip(expectedPriorityDefaults.Length + expectedPriorityAlternates.Length)
                    .Take(expectedSweepDefaults.Length).ToArray());
            CollectionAssert.AreEquivalent(
                expectedSweepAlternates,
                all.Skip(expectedPriorityDefaults.Length + expectedPriorityAlternates.Length + expectedSweepDefaults.Length).ToArray());
            Assert.AreEqual(0, probeCalls);
        }

        [TestMethod]
        public async Task ScanForTestAsync_OnlyOpenPortsAreProbedForBothGatewaysAndResultsAreProgressive()
        {
            var open = new HashSet<(string Host, int Port)>
            {
                ("10.0.0.1", 9000),
                ("10.0.0.3", 8080)
            };
            var probes = new ConcurrentQueue<GatewayProbe>();
            var delivered = new ConcurrentQueue<GatewayProbe>();
            using var service = new GatewayDiscoveryService();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            await service.ScanForTestAsync(
                new[] { CreateRange() },
                probe =>
                {
                    delivered.Enqueue(probe);
                    return Task.CompletedTask;
                },
                (host, port, _, _) => Task.FromResult(open.Contains((host, port))),
                (type, uri, _, _) =>
                {
                    var probe = new GatewayProbe
                    {
                        Type = type,
                        Host = uri.Host,
                        Port = uri.Port,
                        PlaylistUri = uri
                    };
                    probes.Enqueue(probe);
                    return Task.FromResult(probe);
                },
                timeout.Token,
                maxConcurrency: 8);

            Assert.AreEqual(4, probes.Count);
            Assert.AreEqual(4, delivered.Count);
            Assert.AreEqual(2, probes.Count(probe => probe.Type == GatewayType.Rtp2Httpd));
            Assert.AreEqual(2, probes.Count(probe => probe.Type == GatewayType.OmniIptvEngine));
            CollectionAssert.AreEquivalent(
                new[] { 9000, 8080 },
                probes.Where(probe => probe.Type == GatewayType.Rtp2Httpd).Select(probe => probe.Port).ToArray());
            CollectionAssert.AreEquivalent(
                new[] { 9000, 8080 },
                probes.Where(probe => probe.Type == GatewayType.OmniIptvEngine).Select(probe => probe.Port).ToArray());
            Assert.IsTrue(probes.All(probe => probe.PlaylistUri != null && open.Contains((probe.Host, probe.Port))));
        }

        [TestMethod]
        public async Task ScanForTestAsync_CancellationStopsPendingPortPreflight()
        {
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var probeCalls = 0;
            using var service = new GatewayDiscoveryService();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            var scan = service.ScanForTestAsync(
                new[] { CreateRange() },
                _ => Task.CompletedTask,
                async (_, _, _, ct) =>
                {
                    started.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                    return true;
                },
                (_, _, _, _) =>
                {
                    Interlocked.Increment(ref probeCalls);
                    return Task.FromResult(new GatewayProbe());
                },
                timeout.Token,
                maxConcurrency: 2);

            await started.Task;
            timeout.Cancel();
            await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => scan);
            Assert.AreEqual(0, probeCalls);
        }

        [TestMethod]
        public async Task ScanForTestAsync_OmniOnCustomPort8089IsDiscoveredOnPriorityGateway()
        {
            var delivered = new ConcurrentQueue<GatewayProbe>();
            using var service = new GatewayDiscoveryService();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            await service.ScanForTestAsync(
                new[] { CreateRange() },
                probe =>
                {
                    delivered.Enqueue(probe);
                    return Task.CompletedTask;
                },
                (host, port, _, _) => Task.FromResult(host == "10.0.0.1" && port == 8089),
                (type, uri, _, _) => Task.FromResult(new GatewayProbe
                {
                    Type = type,
                    Host = uri.Host,
                    Port = uri.Port,
                    PlaylistUri = uri
                }),
                timeout.Token,
                maxConcurrency: 8);

            Assert.IsTrue(GatewayDiscoveryService.AlternatePorts.Contains(8089));
            Assert.AreEqual(2, delivered.Count);
            Assert.AreEqual(1, delivered.Count(probe => probe.Type == GatewayType.OmniIptvEngine && probe.Port == 8089));
            Assert.IsTrue(delivered.All(probe => probe.Host == "10.0.0.1" && probe.Port == 8089));
        }
    }
}
