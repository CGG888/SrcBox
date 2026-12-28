using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodDetailEnhancementTests
    {
        static VodSettings Settings(params VodSite[] sites)
        {
            return new VodSettings
            {
                Enabled = true,
                LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
                PrimarySiteId = sites.Length > 0 ? sites[0].Id : "",
                PageSize = 20,
                Sites = new List<VodSite>(sites)
            };
        }

        static VodSite Site(string id, bool primary) => new()
        {
            Id = id, Name = id.ToUpperInvariant(), Api = "https://" + id + ".example/api", Primary = primary
        };

        [TestMethod]
        public void Detail_LinesAreNumberedDistinctly()
        {
            var settings = Settings(Site("a", true));
            var item = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "三体",
                PlayUrl = "第1集$https://cdn/a/1.m3u8#第2集$https://cdn/a/2.m3u8$$$第1集$https://cdn/b/1.m3u8#第2集$https://cdn/b/2.m3u8"
            };
            var vm = new VodDetailViewModel(item, new VodAggregator(_ => new EmptyProvider()), new VodResumeStore(TempPath()), () => settings);
            vm.Initialize();

            Assert.AreEqual(2, vm.Lines.Count);
            Assert.AreNotEqual(vm.Lines[0], vm.Lines[1], "every line must carry its own sequence number");
            StringAssert.Contains(vm.Lines[0], "1");
            StringAssert.Contains(vm.Lines[1], "2");
            Assert.IsTrue(vm.HasLines);
        }

        [TestMethod]
        public async Task SourceTester_ReportsLatencyAndSpeed()
        {
            var payload = new byte[64 * 1024];
            var handler = new StubHttpMessageHandler(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return response;
            });
            using var client = new HttpClient(handler);
            var result = await VodSourceTester.MeasureAsync(client, "https://a.example/api?ac=detail&ids=1", CancellationToken.None);

            Assert.IsTrue(result.Ok, result.Error);
            Assert.AreEqual(payload.Length, result.Bytes);
            Assert.IsTrue(result.BytesPerSecond > 0);
            Assert.IsTrue(result.LatencyMs >= 0);
            Assert.AreEqual("good", VodSourceTester.LatencyQuality(100));
            Assert.AreEqual("slow", VodSourceTester.SpeedQuality(16 * 1024));
        }

        [TestMethod]
        public async Task SourceTester_MapsHttpFailureAndTimeout()
        {
            var failing = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
            using var failClient = new HttpClient(failing);
            var failed = await VodSourceTester.MeasureAsync(failClient, "https://a.example/api", CancellationToken.None);
            Assert.IsFalse(failed.Ok);
            Assert.AreEqual("http 500", failed.Error);

            var slow = new StubHttpMessageHandler(async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            using var slowClient = new HttpClient(slow);
            var timedOut = await VodSourceTester.MeasureAsync(slowClient, "https://a.example/api", CancellationToken.None, TimeSpan.FromMilliseconds(80));
            Assert.IsFalse(timedOut.Ok);
            Assert.AreEqual("timeout", timedOut.Error);
        }

        static string TempPath()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-vod-detail-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "resume.json");
        }

        sealed class EmptyProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeoutSeconds, CancellationToken cancellationToken)
                => Task.FromResult<IReadOnlyList<VodItem>>(Array.Empty<VodItem>());
        }
    }
}
