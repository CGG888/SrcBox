using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Services.WebRemote.VodWeb;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodProgressSyncTests
    {
        static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "srcbox-vod-progress-tests");

        static string NewPath(string name) => Path.Combine(TempRoot, name + "-" + Guid.NewGuid().ToString("N") + ".json");

        [TestMethod]
        public void ResumeStore_MergesConcurrentInstancesAndRaisesSaved()
        {
            Directory.CreateDirectory(TempRoot);
            var path = NewPath("resume");
            var a = new VodResumeStore(path);
            var b = new VodResumeStore(path);
            var saved = new List<string>();
            a.Saved += key => { lock (saved) saved.Add(key); };

            a.Save("片A", "s1", "S1", "1", "", 0, 0, 30);
            b.Save("片B", "s2", "S2", "2", "", 0, 1, 60);

            Assert.IsNotNull(a.Find("片A"));
            Assert.IsNotNull(a.Find("片B"), "a write from another instance must not erase earlier history");
            Assert.IsNotNull(b.Find("片A"));
            Assert.AreEqual(60, a.Find("片B")!.Seconds);
            Assert.IsTrue(saved.Count >= 1, "history listeners must be notified after a save");
            Assert.IsFalse(File.Exists(path + ".tmp"), "atomic write must not leave temp files behind");
        }

        sealed class SingleProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public string Title { get; set; } = "同步测试片";
            public string PlayUrl { get; set; } = "第1集$https://cdn/a/1.m3u8#第2集$https://cdn/a/2.m3u8$$$第1集$https://cdn/b/1.m3u8";

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeout, CancellationToken ct)
                => Task.FromResult<IReadOnlyList<VodItem>>(new[]
                {
                    new VodItem { SiteId = site.Id, SiteName = site.Name, VodId = "v1", Title = Title, PlayUrl = PlayUrl, DetailApiUrl = site.Api }
                });

            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeout, CancellationToken ct)
                => Task.FromResult<VodItem?>(new VodItem
                {
                    SiteId = site.Id, SiteName = site.Name, VodId = vodId, Title = Title, PlayUrl = PlayUrl, DetailApiUrl = site.Api
                });
        }

        static async Task<(bool Ok, string? Code, JsonElement? Data)> Call(VodWebController controller, object request)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request));
            var reply = await controller.HandleAsync(doc.RootElement, CancellationToken.None);
            return (reply.Ok, reply.Code, reply.Ok && reply.Data != null ? JsonSerializer.SerializeToElement(reply.Data, Camel) : null);
        }

        static (VodWebController Controller, VodResumeStore Resume) CreateController()
        {
            Directory.CreateDirectory(TempRoot);
            var settings = new VodSettings
            {
                Enabled = true,
                LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
                PrimarySiteId = "a",
                Sort = VodSortMode.Latest,
                PageSize = 10,
                FallbackEnabled = false,
                Sites = new List<VodSite>
                {
                    new() { Id = "a", Name = "片源 A", Api = "https://a.example/api", Primary = true, Order = 0 }
                }
            };
            var provider = new SingleProvider();
            var aggregator = new VodAggregator(_ => provider);
            var resume = new VodResumeStore(NewPath("resume"));
            var controller = new VodWebController(() => settings, aggregator, resumeStore: resume);
            return (controller, resume);
        }

        [TestMethod]
        public async Task BrowserPlay_IssuesProgressTokenAndPersistsReportedTime()
        {
            var (controller, resume) = CreateController();
            var search = await Call(controller, new { action = "vodSearch", q = "同步", page = 1 });
            Assert.IsTrue(search.Ok);
            var id = search.Data!.Value.GetProperty("items")[0].GetProperty("id").GetString();
            var opened = await Call(controller, new { action = "vodOpen", id });
            Assert.IsTrue(opened.Ok, opened.Code);
            var sid = opened.Data!.Value.GetProperty("sessionId").GetString();

            var played = await Call(controller, new { action = "vodPlay", sessionId = sid, mode = "browser", lineIndex = 0, episodeIndex = 0 });
            Assert.IsTrue(played.Ok, played.Code);
            var token = played.Data!.Value.GetProperty("progressToken").GetString();
            Assert.IsFalse(string.IsNullOrWhiteSpace(token));
            Assert.AreEqual("https://cdn/a/1.m3u8", played.Data!.Value.GetProperty("url").GetString(),
                "browser playback must use the resolved source address directly");

            // The report must update the same title entry the desktop history reads.
            var reply = controller.SaveProgress(token, 125.5, 2400, false);
            Assert.IsTrue(reply.Ok, reply.Code);
            var entry = resume.Find("同步测试片");
            Assert.IsNotNull(entry);
            Assert.AreEqual(125.5, entry!.Seconds, 0.01);
            Assert.AreEqual(0, entry.EpisodeIndex);

            // Re-opening the same episode must resume from the reported position, not reset it.
            var again = await Call(controller, new { action = "vodPlay", sessionId = sid, mode = "browser", lineIndex = 0, episodeIndex = 0 });
            Assert.IsTrue(again.Ok, again.Code);
            Assert.AreEqual(125, again.Data!.Value.GetProperty("resumeSeconds").GetInt32());
            Assert.AreEqual(125.5, resume.Find("同步测试片")!.Seconds, 0.01, "starting playback must not overwrite progress");

            Assert.IsFalse(controller.SaveProgress("not-a-token", 10, null, false).Ok);
            Assert.IsFalse(controller.SaveProgress(token, double.NaN, null, false).Ok);
        }

        [TestMethod]
        public async Task BrowserPlay_KeepsResumePositionWhenSwitchingLine()
        {
            var (controller, resume) = CreateController();
            var search = await Call(controller, new { action = "vodSearch", q = "同步", page = 1 });
            var id = search.Data!.Value.GetProperty("items")[0].GetProperty("id").GetString();
            var opened = await Call(controller, new { action = "vodOpen", id });
            var sid = opened.Data!.Value.GetProperty("sessionId").GetString();

            var first = await Call(controller, new { action = "vodPlay", sessionId = sid, mode = "browser", lineIndex = 0, episodeIndex = 0 });
            var token = first.Data!.Value.GetProperty("progressToken").GetString();
            controller.SaveProgress(token, 300, 2400, false);

            var otherLine = await Call(controller, new { action = "vodPlay", sessionId = sid, mode = "browser", lineIndex = 1, episodeIndex = 0 });
            Assert.IsTrue(otherLine.Ok, otherLine.Code);
            Assert.AreEqual(300, otherLine.Data!.Value.GetProperty("resumeSeconds").GetInt32(),
                "switching lines must keep the same episode position like the desktop player");
            Assert.AreEqual(300, resume.Find("同步测试片")!.Seconds, 0.01);
        }
    }
}
