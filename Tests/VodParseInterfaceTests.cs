using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodParseInterfaceTests
    {
        [TestMethod]
        public void Normalize_AcceptsHttpTemplatesAndRejectsInvalidAddresses()
        {
            Assert.IsTrue(VodParseInterface.TryNormalize("https://mtjiexi.cc:966/?url=", out var prefix));
            Assert.AreEqual("https://mtjiexi.cc:966/?url=", prefix);
            Assert.IsTrue(VodParseInterface.TryNormalize(" https://host/play?url={url} ", out var template));
            Assert.AreEqual("https://host/play?url={url}", template);
            Assert.IsTrue(VodParseInterface.TryNormalize("http://127.0.0.1:8080/parse/", out _));

            foreach (var invalid in new[] { "", "   ", "ftp://host/?url=", "not a url", "socks5://host/?url=" })
                Assert.IsFalse(VodParseInterface.TryNormalize(invalid, out _), $"should reject '{invalid}'");
        }

        [TestMethod]
        public void BuildPlayUrl_CombinesParseInterfaceWithActualM3u8Address()
        {
            const string m3u8 = "https://jimaoys94.com/public/playback/eaf2dd084961d9098f175d97e561e4ad/smart.m3u8";
            Assert.AreEqual("https://xyzybfq.com/?url=" + m3u8,
                VodParseInterface.BuildPlayUrl("https://xyzybfq.com/?url=", m3u8));

            const string source = "https://cdn.example/a b.m3u8?x=1&y=2";
            Assert.AreEqual("https://host/?url=" + source,
                VodParseInterface.BuildPlayUrl("https://host/?url=", source));
            Assert.AreEqual("https://host/play?url=" + source,
                VodParseInterface.BuildPlayUrl("https://host/play?url={url}", source));
            Assert.AreEqual("https://host/parse?token=abc&url=" + source,
                VodParseInterface.BuildPlayUrl("https://host/parse?token=abc", source));
            Assert.AreEqual("https://host/parse/" + source,
                VodParseInterface.BuildPlayUrl("https://host/parse/", source));
        }

        [TestMethod]
        public async Task ResolveAsync_UsesMediaReplyAndRejectsHtmlPlayerShell()
        {
            var source = "https://b3.bdzybf22.com/videos/202612/24/6b2ca80609c384259016b08c/bb76e6/index.m3u8";
            var combined = "https://parse.example/?url=" + source;

            // Interface proxies/returns the playlist itself at the combined URL: play it.
            var mediaClient = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("#EXTM3U\n#EXTINF:10,\nseg.ts", Encoding.UTF8, "application/vnd.apple.mpegurl")
            }));
            Assert.AreEqual(combined,
                await VodParseInterface.ResolveAsync("https://parse.example/?url=", source, 5, CancellationToken.None, mediaClient));

            // hnjiexi-style HTML player page (JS reads the url= query param, no literal m3u8 in HTML):
            // mpv cannot run it, so return null and let the caller fall back to the original m3u8.
            var shellHtml = "<html><title>红牛解析播放器</title><script>const vid = window.location.href.split(\"url=\")[1];\n" +
                            "new DPlayer({ video: { url: vid, type: 'hls' } });</script></html>";
            var shellClient = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(shellHtml, Encoding.UTF8, "text/html")
            }));
            Assert.IsNull(await VodParseInterface.ResolveAsync("https://parse.example/?url=", source, 5, CancellationToken.None, shellClient));

            // HTML page embedding a real stream URL: extract it.
            var embedClient = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "<html><script>var player={\"url\":\"https:\\/\\/cdn.example\\/real.m3u8\"};</script></html>",
                    Encoding.UTF8, "text/html")
            }));
            Assert.AreEqual("https://cdn.example/real.m3u8",
                await VodParseInterface.ResolveAsync("https://parse.example/?url={url}", source, 5, CancellationToken.None, embedClient));

            var deniedClient = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
            Assert.IsNull(await VodParseInterface.ResolveAsync("https://parse.example/?url=", source, 5, CancellationToken.None, deniedClient));
        }

        [TestMethod]
        public void SettingsViewModel_ValidatesAndRoundTripsParseInterface()
        {
            var settings = new VodSettings
            {
                PlaybackProxyEnabled = false,
                ParseInterfaceUrl = " https://parse.example/?url= "
            };

            var vm = new SettingsVodViewModel();
            vm.LoadFrom(settings);
            Assert.AreEqual("https://parse.example/?url=", vm.ParseInterfaceUrl.Trim());
            Assert.IsNull(vm.Validate());

            var saved = vm.BuildSaveConfig();
            Assert.IsFalse(saved.PlaybackProxyEnabled, "proxy stays opt-in by default");
            Assert.AreEqual("https://parse.example/?url=", saved.ParseInterfaceUrl);

            vm.ParseInterfaceUrl = "";
            Assert.IsNull(vm.Validate(), "empty parse interface disables the feature");
            Assert.AreEqual("", vm.BuildSaveConfig().ParseInterfaceUrl);

            vm.ParseInterfaceUrl = "ftp://parse.example/?url=";
            Assert.IsNotNull(vm.Validate(), "invalid parse interface must block saving");
            vm.ParseInterfaceUrl = "https://parse.example/?url={url}";
            Assert.IsNull(vm.Validate());
        }

        [TestMethod]
        public void Defaults_KeepProxyDisabledAndParseInterfaceUnset()
        {
            var defaults = new VodSettings();
            Assert.IsFalse(defaults.PlaybackProxyEnabled);
            Assert.AreEqual("", defaults.PlaybackProxyUrl);
            Assert.AreEqual("", defaults.ParseInterfaceUrl);
        }

        [TestMethod]
        public async Task Coordinator_DirectM3u8_UsesPlayableParseResultOrFallsBackToDirect()
        {
            var aggregator = new VodAggregator(_ => new FakeProvider());
            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "San Ti",
                PlayUrl = "Ep1$https://cdn/a/1.m3u8"
            };
            var request = new VodPlaybackRequest(detail, Ref("a"), 0, 0, false);
            var settings = Settings();
            settings.ParseInterfaceUrl = "https://parse.example/?url=";

            var ok = new VodPlaybackCoordinator(
                aggregator, new VodResumeStore(NewResumePath()), () => settings,
                _ => true, (_, __, ___) => Task.FromResult(string.Empty),
                (template, url, _, _) => Task.FromResult<string?>("https://cdn/proxied.m3u8"));
            var okResult = await ok.PlayAsync(request);
            Assert.AreEqual(VodPlayOutcome.Extracted, okResult.Outcome);
            Assert.AreEqual("https://cdn/proxied.m3u8", okResult.MediaUrl);
            Assert.AreEqual("https://cdn/a/1.m3u8", okResult.FallbackUrl, "original m3u8 is kept for a startup fallback");

            // HTML shell / failure: fall back to the original direct m3u8 instead of feeding HTML to mpv.
            var fallback = new VodPlaybackCoordinator(
                aggregator, new VodResumeStore(NewResumePath()), () => settings,
                _ => true, (_, __, ___) => Task.FromResult(string.Empty),
                (_, _, _, _) => Task.FromResult<string?>(null));
            var fallbackResult = await fallback.PlayAsync(request);
            Assert.AreEqual(VodPlayOutcome.Direct, fallbackResult.Outcome);
            Assert.AreEqual("https://cdn/a/1.m3u8", fallbackResult.MediaUrl);
            Assert.IsNull(fallbackResult.FallbackUrl);
        }

        [TestMethod]
        public async Task Coordinator_DoesNotCallParseInterfaceWhenUnset()
        {
            var agg = new VodAggregator(_ => new FakeProvider());
            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "San Ti",
                PlayUrl = "Ep1$https://cdn/a/1.m3u8"
            };
            var calls = 0;
            var coordinator = new VodPlaybackCoordinator(
                agg, new VodResumeStore(NewResumePath()), () => Settings(),
                _ => true, (_, __, ___) => Task.FromResult(string.Empty),
                (_, _, _, _) => { calls++; return Task.FromResult<string?>("https://cdn/proxied.m3u8"); });

            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detail, Ref("a"), 0, 0, false));
            Assert.AreEqual(0, calls);
            Assert.AreEqual(VodPlayOutcome.Direct, result.Outcome);
            Assert.AreEqual("https://cdn/a/1.m3u8", result.MediaUrl);
        }

        [TestMethod]
        public async Task Coordinator_PlayerPageExtractsM3u8ThenAppliesParseInterface()
        {
            var agg = new VodAggregator(_ => new FakeProvider());
            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v2", Title = "Fan Hua",
                PlayUrl = "Ep1$https://site/play/1"
            };
            var request = new VodPlaybackRequest(detail, Ref("a"), 0, 0, false);
            var settings = Settings();
            settings.ParseInterfaceUrl = "https://parse.example/?url={url}";

            string? seenSource = null;
            var parsed = new VodPlaybackCoordinator(
                agg, new VodResumeStore(NewResumePath()), () => settings,
                _ => true,
                (_, __, ___) => Task.FromResult("https://cdn/extracted.m3u8"),
                (_, url, _, _) => { seenSource = url; return Task.FromResult<string?>("https://cdn/proxied.m3u8"); });

            var parsedResult = await parsed.PlayAsync(request);
            Assert.AreEqual("https://cdn/extracted.m3u8", seenSource, "parse interface combines with the extracted m3u8");
            Assert.AreEqual(VodPlayOutcome.Extracted, parsedResult.Outcome);
            Assert.AreEqual("https://cdn/proxied.m3u8", parsedResult.MediaUrl);
            Assert.AreEqual("https://cdn/extracted.m3u8", parsedResult.FallbackUrl);

            var unparsed = new VodPlaybackCoordinator(
                agg, new VodResumeStore(NewResumePath()), () => settings,
                _ => true,
                (_, __, ___) => Task.FromResult("https://cdn/extracted.m3u8"),
                (_, _, _, _) => Task.FromResult<string?>(null));
            var extracted = await unparsed.PlayAsync(request);
            Assert.AreEqual(VodPlayOutcome.Extracted, extracted.Outcome);
            Assert.AreEqual("https://cdn/extracted.m3u8", extracted.MediaUrl);
        }

        [TestMethod]
        public async Task Coordinator_EmbeddedResolveAlsoUsesParseInterface()
        {
            var settings = Settings();
            settings.ParseInterfaceUrl = "https://parse.example/?url=";
            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v3", Title = "Chang Man",
                PlayUrl = "Ep1$https://cdn/a/1.m3u8"
            };
            var coordinator = new VodPlaybackCoordinator(
                new VodAggregator(_ => new FakeProvider()), new VodResumeStore(NewResumePath()), () => settings,
                _ => true, (_, __, ___) => Task.FromResult(string.Empty),
                (_, _, _, _) => Task.FromResult<string?>("https://cdn/proxied.m3u8"));

            var result = await coordinator.ResolveEmbeddedAsync(new VodPlaybackRequest(detail, Ref("a"), 0, 0, false));
            Assert.AreEqual(VodPlayOutcome.Extracted, result.Outcome);
            Assert.AreEqual("https://cdn/proxied.m3u8", result.MediaUrl);
            Assert.AreEqual("https://cdn/a/1.m3u8", result.FallbackUrl);
        }

        static string NewResumePath() => Path.Combine(Path.GetTempPath(), "srcbox-vod-tests", "parse-" + Guid.NewGuid().ToString("N") + ".json");

        static VodSourceRef Ref(string siteId) => new()
        {
            SiteId = siteId,
            SiteName = siteId.ToUpperInvariant(),
            VodId = "v1",
            DetailApiUrl = "https://api." + siteId + ".test/api.php/provide/vod",
            IsPrimarySite = true
        };

        static VodSettings Settings() => new()
        {
            Enabled = true,
            LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
            DefaultPlayMode = VodPlayMode.SmartM3u8,
            TimeoutSeconds = 3,
            Sites = new List<VodSite>
            {
                new VodSite { Id = "a", Name = "A", Api = "https://api.a.test/api.php/provide/vod", Enabled = true, Primary = true }
            }
        };

        sealed class FakeProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeout, CancellationToken ct)
                => Task.FromResult<IReadOnlyList<VodItem>>(Array.Empty<VodItem>());
            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeout, CancellationToken ct)
                => Task.FromResult<VodItem?>(null);
        }

        sealed class StubHandler : HttpMessageHandler
        {
            readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var response = _respond(request);
                response.RequestMessage = request;
                return Task.FromResult(response);
            }
        }
    }
}
