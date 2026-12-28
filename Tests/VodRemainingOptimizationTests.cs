using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Services.WebRemote.VodWeb;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodRemainingOptimizationTests
    {
        static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "srcbox-vod-remaining-tests");
        static string NewPath(string name) => Path.Combine(TempRoot, name + "-" + Guid.NewGuid().ToString("N") + ".json");

        static VodSettings Settings(int pageSize = 10) => new VodSettings
        {
            Enabled = true,
            LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
            PrimarySiteId = "a",
            Sort = VodSortMode.Latest,
            PageSize = pageSize,
            FallbackEnabled = false,
            TimeoutSeconds = 3,
            Sites = new List<VodSite> { new() { Id = "a", Name = "A", Api = "https://a.example/api", Primary = true, Order = 0 } }
        };

        sealed class SearchProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public string Prefix { get; set; } = "旧片";
            public int SearchCalls;
            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeout, CancellationToken ct)
            {
                Interlocked.Increment(ref SearchCalls);
                return Task.FromResult<IReadOnlyList<VodItem>>(new[]
                {
                    new VodItem { SiteId = site.Id, SiteName = site.Name, VodId = "v" + page, Title = Prefix + "-" + page, DetailApiUrl = site.Api }
                });
            }
        }

        [TestMethod]
        public async Task Search_ServesStaleDiskSnapshotThenRefreshesInBackground()
        {
            Directory.CreateDirectory(TempRoot);
            var dir = Path.Combine(TempRoot, "cache-" + Guid.NewGuid().ToString("N"));
            var prevDir = VodListDiskCache.DirectoryOverride;
            var prevEnabled = VodListDiskCache.Enabled;
            VodListDiskCache.DirectoryOverride = dir;
            VodListDiskCache.Enabled = true;
            try
            {
                var settings = Settings();
                var first = new SearchProvider { Prefix = "旧片" };
                var agg1 = new VodAggregator(_ => first);
                var r1 = await agg1.SearchAsync(settings, "片", false, CancellationToken.None);
                Assert.AreEqual("旧片-1", r1.Items[0].Title);

                var second = new SearchProvider { Prefix = "新片" };
                var agg2 = new VodAggregator(_ => second);
                var stale = await agg2.SearchAsync(settings, "片", false, CancellationToken.None);
                Assert.IsTrue(stale.Stale, "disk snapshot must be served first");
                Assert.AreEqual("旧片-1", stale.Items[0].Title);
                Assert.IsFalse(string.IsNullOrEmpty(stale.QuerySignature));

                var deadline = DateTime.UtcNow.AddSeconds(3);
                VodSearchResult? fresh = null;
                while (DateTime.UtcNow < deadline)
                {
                    fresh = await agg2.SearchAsync(settings, "片", false, CancellationToken.None);
                    if (!fresh.Stale) break;
                    await Task.Delay(30);
                }
                Assert.IsNotNull(fresh);
                Assert.IsFalse(fresh!.Stale);
                Assert.AreEqual("新片-1", fresh.Items[0].Title);
                Assert.IsTrue(second.SearchCalls >= 1);
            }
            finally
            {
                VodListDiskCache.Enabled = prevEnabled;
                VodListDiskCache.DirectoryOverride = prevDir;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [TestMethod]
        public async Task QuerySignature_IsDeterministicAndChangesWithFiltersOrPage()
        {
            var settings = Settings();
            var sites = VodAggregator.ResolveSites(settings, false, null);
            var a = VodAggregator.ComputeQuerySignature(settings, "片", sites, "2024", null, null, 1);
            var b = VodAggregator.ComputeQuerySignature(settings, "片", sites, "2024", null, null, 1);
            var page2 = VodAggregator.ComputeQuerySignature(settings, "片", sites, "2024", null, null, 2);
            var region = VodAggregator.ComputeQuerySignature(settings, "片", sites, "2024", "cn", null, 1);
            Assert.AreEqual(a, b);
            Assert.AreNotEqual(a, page2);
            Assert.AreNotEqual(a, region);

            var provider = new SearchProvider();
            var agg = new VodAggregator(_ => provider);
            var result = await agg.SearchAsync(settings, "片", false, CancellationToken.None);
            Assert.AreEqual(a.Replace("|2024|", "||"), result.QuerySignature, "aggregator result must carry the same signature formula");
        }

        sealed class PlayProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeout, CancellationToken ct)
                => Task.FromResult<IReadOnlyList<VodItem>>(new[] { Build(site) });
            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeout, CancellationToken ct)
                => Task.FromResult<VodItem?>(Build(site));
            static VodItem Build(VodSite site) => new VodItem
            {
                SiteId = site.Id, SiteName = site.Name, VodId = "v1", Title = "同步片", DetailApiUrl = site.Api,
                PlayUrl = "第1集$https://cdn/a/1.m3u8#第2集$https://cdn/a/2.m3u8"
            };
        }

        static async Task<(VodWebController Controller, VodResumeStore Resume, VodSkipStore Skip, string Token, string SessionId)> CreateBrowserSessionAsync()
        {
            Directory.CreateDirectory(TempRoot);
            var settings = Settings();
            var agg = new VodAggregator(_ => new PlayProvider());
            var resume = new VodResumeStore(NewPath("resume"));
            var skip = new VodSkipStore(NewPath("skip"));
            var controller = new VodWebController(() => settings, agg, resumeStore: resume, skipStore: skip);
            var search = await Call(controller, new { action = "vodSearch", q = "同步", page = 1 });
            var id = search!.Value.GetProperty("items")[0].GetProperty("id").GetString();
            var opened = await Call(controller, new { action = "vodOpen", id });
            var sid = opened!.Value.GetProperty("sessionId").GetString()!;
            var played = await Call(controller, new { action = "vodPlay", sessionId = sid, mode = "browser", lineIndex = 0, episodeIndex = 0 });
            return (controller, resume, skip, played!.Value.GetProperty("progressToken").GetString()!, sid);
        }

        static async Task<JsonElement?> Call(VodWebController controller, object request)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request));
            var reply = await controller.HandleAsync(doc.RootElement, CancellationToken.None);
            Assert.IsTrue(reply.Ok, reply.Code);
            return reply.Data != null ? JsonSerializer.SerializeToElement(reply.Data, Camel) : null;
        }

        [TestMethod]
        public async Task Progress_RejectsStaleGenerationAndEpisodeAndSavesDurationOnEnded()
        {
            var (controller, resume, _, token, _) = await CreateBrowserSessionAsync();
            var state1 = JsonSerializer.SerializeToElement(controller.GetPlayerState(token).Data, Camel);
            var gen1 = state1.GetProperty("generation").GetInt32();

            var ok = controller.SaveProgress(token, 30, 100, false, 0, 0, gen1);
            Assert.IsTrue(ok.Ok, ok.Code);

            var switched = await controller.SwitchPlayerAsync(token, null, 0, 1, CancellationToken.None);
            Assert.IsTrue(switched.Ok, switched.Code);
            var state2 = JsonSerializer.SerializeToElement(controller.GetPlayerState(token).Data, Camel);
            var gen2 = state2.GetProperty("generation").GetInt32();
            Assert.AreNotEqual(gen1, gen2);

            Assert.AreEqual("stale_progress", controller.SaveProgress(token, 45, 100, false, 0, 0, gen1).Code,
                "a delayed report from the old episode/generation must be ignored");
            Assert.AreEqual("stale_progress", controller.SaveProgress(token, 45, 100, false, 0, 0, gen2).Code);
            Assert.IsTrue(controller.SaveProgress(token, 45, 100, false, 1, 0, gen2).Ok);
            Assert.AreEqual(45, resume.Find("同步片")!.Seconds, 0.01);

            Assert.IsTrue(controller.SaveProgress(token, 90, 600, true, 1, 0, gen2).Ok);
            Assert.AreEqual(600, resume.Find("同步片")!.Seconds, 0.01, "ended report stores the full duration");
        }

        [TestMethod]
        public async Task PlayerSkip_LightweightEndpointAndTokenImportAcrossControllers()
        {
            var (controller, _, skip, token, _) = await CreateBrowserSessionAsync();
            Assert.IsTrue(controller.SavePlayerSkip(token, true, 60, 300).Ok);
            var skipReply = controller.GetPlayerSkip(token);
            Assert.IsTrue(skipReply.Ok, skipReply.Code);
            var skipData = JsonSerializer.SerializeToElement(skipReply.Data, Camel);
            Assert.AreEqual(60, skipData.GetProperty("skip").GetProperty("introSeconds").GetInt32());

            var settings = Settings();
            var controller2 = new VodWebController(() => settings, new VodAggregator(_ => new PlayProvider()),
                resumeStore: new VodResumeStore(NewPath("resume2")), skipStore: skip);
            Assert.IsFalse(controller2.GetPlayerState(token).Ok);
            controller2.ImportTokensFrom(controller);
            Assert.IsTrue(controller2.GetPlayerState(token).Ok, "player tokens must survive a controller re-initialization");
        }

        [TestMethod]
        public void WebServer_RequestHelpersParsePathQueryAndHeaders()
        {
            var line = "GET /vod/player/state?token=abc%3D1 HTTP/1.1";
            Assert.AreEqual("/vod/player/state", LibmpvIptvClient.Services.WebRemote.WebRemoteServer.RequestPath(line));
            Assert.AreEqual("abc%3D1", LibmpvIptvClient.Services.WebRemote.WebRemoteServer.RequestQueryValue(line, "token"));
            var request = "POST /vod/player/switch HTTP/1.1\r\nContent-Type: application/json\r\nRange: bytes=0-99\r\n\r\n{}";
            Assert.AreEqual("bytes=0-99", LibmpvIptvClient.Services.WebRemote.WebRemoteServer.RequestHeaderValue(request, "Range"));
            Assert.AreEqual("application/json", LibmpvIptvClient.Services.WebRemote.WebRemoteServer.RequestHeaderValue(request, "content-type"));
        }

        [TestMethod]
        public async Task StreamProxy_ForwardsCookiesSetByUpstream()
        {
            var cookieSeen = "";
            var handler = new StubHttpMessageHandler(request =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("index.m3u8", StringComparison.OrdinalIgnoreCase))
                {
                    var response = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("#EXTM3U\n#EXTINF:6,\nseg1.ts\n", Encoding.UTF8, "application/vnd.apple.mpegurl")
                    };
                    response.Headers.TryAddWithoutValidation("Set-Cookie", "cdn_token=abc123; Path=/; HttpOnly");
                    return response;
                }
                cookieSeen = request.Headers.TryGetValues("Cookie", out var values) ? string.Join(";", values) : "";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
            });
            using var proxy = new VodStreamProxy(handler);
            var ticketPath = proxy.Issue("https://cdn.example/video/index.m3u8");
            var ticketId = ticketPath.Substring("/vod/hls/".Length);
            using (var playlist = new MemoryStream())
                await proxy.ServeAsync(playlist, ticketId, null, null, false, CancellationToken.None);
            using (var segment = new MemoryStream())
                await proxy.ServeAsync(segment, ticketId, "https://cdn.example/video/seg1.ts", null, false, CancellationToken.None);
            StringAssert.Contains(cookieSeen, "cdn_token=abc123");
        }
    }
}
