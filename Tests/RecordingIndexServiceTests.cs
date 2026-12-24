using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class RecordingIndexServiceTests
    {
        private string _root = "";

        [TestInitialize]
        public void Setup()
        {
            _root = Path.Combine(Path.GetTempPath(), "srcbox-recording-index-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        [TestMethod]
        public async Task LocalScan_UsesConfiguredRoot_FiltersPartialAndReadsMetadata()
        {
            const string template = "recordings/{channel}";
            var channelDir = Path.Combine(_root, "recordings", "News");
            Directory.CreateDirectory(channelDir);
            File.WriteAllBytes(Path.Combine(channelDir, "20261224_100000.pollution.mp4"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(channelDir, "20261224_110000.ts"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(channelDir, "20261224_120000.ts.part"), new byte[] { 1, 2 });
            File.WriteAllBytes(Path.Combine(channelDir, "20261224_130000.ts.part.ts"), new byte[] { 1, 2 });
            File.WriteAllText(Path.Combine(channelDir, "notes.txt"), "not a recording");
            File.WriteAllText(Path.Combine(channelDir, "20261224_100000.pollution.json"),
                "{\"title\":\"晚间新闻\",\"start_utc\":\"2026-12-24T10:00:00Z\",\"end_utc\":\"2026-12-24T11:00:00Z\"}", Encoding.UTF8);
            var service = new RecordingIndexService(_root, template);

            var groups = await service.GetAllLocalGroupedAsync(
                (_, start) => start.HasValue ? "EPG 标题 " + start.Value.ToString("HHmm") : "EPG 标题");

            Assert.AreEqual(1, groups.Count);
            Assert.AreEqual("News", groups[0].Channel);
            Assert.AreEqual(2, groups[0].Items.Count, ".part/.part.ts、metadata 和非视频文件不应作为录制条目");
            var mp4 = groups[0].Items.Single(x => x.FormatLabel == "MP4");
            Assert.AreEqual("晚间新闻", mp4.Title, "录制元数据标题应优先于 EPG/文件名回退");
            Assert.AreEqual(DateTime.Parse("2026-12-24T10:00:00Z").ToLocalTime(), mp4.StartTime);
            var ts = groups[0].Items.Single(x => x.FormatLabel == "TS");
            Assert.AreEqual("EPG 标题 1100", ts.Title);

            var refreshed = await service.GetForChannelAsync("News", start => (start.HasValue ? "EPG 标题 " + start.Value.ToString("HHmm") : "EPG 标题", null));
            Assert.AreEqual(2, refreshed.Count);
            Assert.AreEqual("晚间新闻", refreshed.Single(x => x.FormatLabel == "MP4").Title);
            Assert.AreEqual("EPG 标题 1100", refreshed.Single(x => x.FormatLabel == "TS").Title);
        }

        [TestMethod]
        public async Task LocalScan_FindsNestedAndCustomRootRecordings()
        {
            var template = Path.Combine(_root, "custom", "{source}", "{channel}");
            var channelDir = template.Replace("{source}", "Provider").Replace("{channel}", "频道 A");
            Directory.CreateDirectory(channelDir);
            File.WriteAllBytes(Path.Combine(channelDir, "clip.ts"), new byte[] { 1, 2, 3, 4, 5 });
            var service = new RecordingIndexService(_root, template);

            var groups = await service.GetAllLocalGroupedAsync();
            Assert.AreEqual(Path.GetFullPath(Path.Combine(_root, "custom")),
                RecordingIndexService.ResolveLocalScanRoot(_root, template));
            Assert.AreEqual(1, groups.Count);
            Assert.AreEqual("频道 A", groups[0].Channel);
            Assert.AreEqual("clip", groups[0].Items.Single().Title);
            Assert.AreEqual("TS", groups[0].Items.Single().FormatLabel);

            var refreshed = await service.GetForChannelAsync("频道 A");
            Assert.AreEqual(1, refreshed.Count);
            Assert.AreEqual("clip.ts", Path.GetFileName(refreshed[0].PathOrUrl));
        }

        [TestMethod]
        public void VideoPathAndChannelHelpers_HandleLocalAndRemoteLayouts()
        {
            Assert.IsTrue(RecordingIndexService.IsSupportedVideoPath("D:\\recordings\\News\\a.TS"));
            Assert.IsTrue(RecordingIndexService.IsSupportedVideoPath("https://host/srcbox/recordings/News/clip.mp4?token=1"));
            Assert.IsFalse(RecordingIndexService.IsSupportedVideoPath("D:\\recordings\\News\\a.ts.part"));
            Assert.IsFalse(RecordingIndexService.IsSupportedVideoPath("D:\\recordings\\News\\a.ts.part.ts"));
            Assert.IsFalse(RecordingIndexService.IsSupportedVideoPath("D:\\recordings\\News\\a.json"));
            Assert.AreEqual("News", RecordingIndexService.ChannelKeyFromPath("D:\\recordings\\News\\a.ts"));
            Assert.AreEqual("News", RecordingIndexService.ChannelKeyFromPath("D:\\custom\\Provider\\News\\a.ts"));
            Assert.AreEqual("频道 A", RecordingIndexService.ChannelKeyFromPath("https://host/srcbox/recordings/%E9%A2%91%E9%81%93%20A/a.mp4?token=1"));
            Assert.AreEqual("", RecordingIndexService.ChannelKeyFromPath(""));
        }

        [TestMethod]
        public void ResolveLocalScanRoot_HandlesLiteralFoldersAfterPlaceholder()
        {
            var template = "recordings/{channel}/nested";
            Assert.AreEqual(Path.GetFullPath(Path.Combine(_root, "recordings")),
                RecordingIndexService.ResolveLocalScanRoot(_root, template));
            Assert.AreEqual(Path.GetFullPath(_root),
                RecordingIndexService.ResolveLocalScanRoot(_root, "{channel}"));
        }
    }
}
