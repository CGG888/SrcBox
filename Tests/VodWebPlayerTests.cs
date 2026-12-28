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
    public class VodWebPlayerTests
    {
        static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "srcbox-vod-player-tests");
        static string NewPath(string name) => Path.Combine(TempRoot, name + "-" + Guid.NewGuid().ToString("N") + ".json");

        sealed class MultiSourceProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;

            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeout, CancellationToken ct)
            {
                return Task.FromResult<IReadOnlyList<VodItem>>(new[] { Build(site, "搜索片") });
            }

            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeout, CancellationToken ct)
                => Task.FromResult<VodItem?>(Build(site, "搜索片"));

            static VodItem Build(VodSite site, string title)
            {
                var playUrl = site.Id == "a"
                    ? "第1集$https://cdn/a/1.m3u8#第2集$https://cdn/a/2.m3u8$$$第1集$https://cdn/a/alt1.m3u8#第2集$https://cdn/a/alt2.m3u8"
                    : "第1集$https://cdn/b/1.m3u8#第2集$https://cdn/b/2.m3u8";
                return new VodItem
                {
                    SiteId = site.Id, SiteName = site.Name, VodId = "v1", Title = title,
                    PlayUrl = playUrl, DetailApiUrl = site.Api,
                    Sources = new List<VodSourceRef>
                    {
                        new() { SiteId = "a", SiteName = "片源 A", VodId = "v1", DetailApiUrl = "https://a.example/api", IsPrimarySite = true, SiteOrder = 0 },
                        new() { SiteId = "b", SiteName = "片源 B", VodId = "v1", DetailApiUrl = "https://b.example/api", SiteOrder = 1 }
                    }
                };
            }
        }

        static async Task<(bool Ok, string? Code, JsonElement? Data)> Call(VodWebController controller, object request)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request));
            var reply = await controller.HandleAsync(doc.RootElement, CancellationToken.None);
            return (reply.Ok, reply.Code, reply.Ok && reply.Data != null ? JsonSerializer.SerializeToElement(reply.Data, Camel) : null);
        }

        static (VodWebController Controller, VodSkipStore Skip, VodResumeStore Resume, string SkipPath) CreateController()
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
                    new() { Id = "a", Name = "片源 A", Api = "https://a.example/api", Primary = true, Order = 0 },
                    new() { Id = "b", Name = "片源 B", Api = "https://b.example/api", Order = 1 }
                }
            };
            var aggregator = new VodAggregator(_ => new MultiSourceProvider());
            var resume = new VodResumeStore(NewPath("resume"));
            var skipPath = NewPath("skip");
            var skip = new VodSkipStore(skipPath);
            var controller = new VodWebController(() => settings, aggregator, resumeStore: resume, skipStore: skip);
            return (controller, skip, resume, skipPath);
        }

        static async Task<string> OpenAndPlayAsync(VodWebController controller)
        {
            var search = await Call(controller, new { action = "vodSearch", q = "搜索", page = 1 });
            Assert.IsTrue(search.Ok, search.Code);
            var id = search.Data!.Value.GetProperty("items")[0].GetProperty("id").GetString();
            var opened = await Call(controller, new { action = "vodOpen", id });
            Assert.IsTrue(opened.Ok, opened.Code);
            var sid = opened.Data!.Value.GetProperty("sessionId").GetString();
            var played = await Call(controller, new { action = "vodPlay", sessionId = sid, mode = "browser", lineIndex = 0, episodeIndex = 0 });
            Assert.IsTrue(played.Ok, played.Code);
            StringAssert.Contains(played.Data!.Value.GetProperty("playerUrl").GetString(), "/vod/player?token=");
            return played.Data!.Value.GetProperty("progressToken").GetString()!;
        }

        [TestMethod]
        public async Task PlayerState_ListsSourcesLinesAndEpisodes()
        {
            var (controller, _, _, _) = CreateController();
            var token = await OpenAndPlayAsync(controller);
            var reply = controller.GetPlayerState(token);
            Assert.IsTrue(reply.Ok, reply.Code);
            var state = JsonSerializer.SerializeToElement(reply.Data, Camel);
            Assert.AreEqual("搜索片", state.GetProperty("title").GetString());
            Assert.AreEqual(2, state.GetProperty("sources").GetArrayLength());
            Assert.AreEqual(2, state.GetProperty("lines").GetArrayLength());
            Assert.AreEqual(2, state.GetProperty("lines")[0].GetProperty("episodes").GetArrayLength());
            Assert.AreEqual(0, state.GetProperty("episodeIndex").GetInt32());
            Assert.AreEqual("https://cdn/a/1.m3u8", state.GetProperty("src").GetString());
            Assert.IsFalse(state.GetProperty("skip").GetProperty("enabled").GetBoolean());

            Assert.IsFalse(controller.GetPlayerState("bad-token").Ok);
        }

        [TestMethod]
        public async Task SwitchPlayer_ChangesLineEpisodeAndSource()
        {
            var (controller, _, resume, _) = CreateController();
            var token = await OpenAndPlayAsync(controller);

            var line = await controller.SwitchPlayerAsync(token, null, 1, 1, CancellationToken.None);
            Assert.IsTrue(line.Ok, line.Code);
            var lineData = JsonSerializer.SerializeToElement(line.Data, Camel);
            Assert.AreEqual("https://cdn/a/alt2.m3u8", lineData.GetProperty("src").GetString());
            Assert.AreEqual(1, lineData.GetProperty("state").GetProperty("lineIndex").GetInt32());
            Assert.AreEqual(1, lineData.GetProperty("state").GetProperty("episodeIndex").GetInt32());
            Assert.AreEqual(1, resume.Find("搜索片")!.EpisodeIndex, "episode switch must move the history entry");

            var episode = await controller.SwitchPlayerAsync(token, null, 1, 0, CancellationToken.None);
            Assert.IsTrue(episode.Ok, episode.Code);
            Assert.AreEqual("https://cdn/a/alt1.m3u8", JsonSerializer.SerializeToElement(episode.Data, Camel).GetProperty("src").GetString());

            var source = await controller.SwitchPlayerAsync(token, "b", 0, 1, CancellationToken.None);
            Assert.IsTrue(source.Ok, source.Code);
            var sourceData = JsonSerializer.SerializeToElement(source.Data, Camel);
            Assert.AreEqual("https://cdn/b/2.m3u8", sourceData.GetProperty("src").GetString());
            var sourceState = sourceData.GetProperty("state");
            Assert.AreEqual("b", sourceState.GetProperty("sourceId").GetString());
            Assert.AreEqual(1, sourceState.GetProperty("lineCount").GetInt32());
            Assert.AreEqual(1, sourceState.GetProperty("episodeIndex").GetInt32());
        }

        [TestMethod]
        public async Task SkipMarkers_SaveValidatedAndVisibleToDesktopStore()
        {
            var (controller, skip, _, skipPath) = CreateController();
            var token = await OpenAndPlayAsync(controller);

            var saved = controller.SavePlayerSkip(token, true, 90, 180);
            Assert.IsTrue(saved.Ok, saved.Code);
            var entry = skip.Find("搜索片");
            Assert.IsNotNull(entry);
            Assert.IsTrue(entry!.Enabled);
            Assert.AreEqual(90, entry.IntroSeconds);
            Assert.AreEqual(180, entry.OutroSeconds);

            // A second store instance simulates the desktop player reading the shared sidecar.
            var desktop = new VodSkipStore(skipPath);
            var desktopEntry = desktop.Find("搜索片");
            Assert.IsNotNull(desktopEntry, "skip settings must be visible to the desktop player");
            Assert.AreEqual(180, desktopEntry!.OutroSeconds);

            var state = JsonSerializer.SerializeToElement(controller.GetPlayerState(token).Data, Camel);
            Assert.IsTrue(state.GetProperty("skip").GetProperty("enabled").GetBoolean());
            Assert.AreEqual(90, state.GetProperty("skip").GetProperty("introSeconds").GetInt32());

            Assert.IsFalse(controller.SavePlayerSkip(token, true, 700, 180).Ok, "intro above 600s is rejected");
            Assert.IsFalse(controller.SavePlayerSkip(token, true, 180, 120).Ok, "intro must be before outro");
            Assert.IsFalse(controller.SavePlayerSkip("bad-token", true, 10, 20).Ok);
        }
    }
}
