using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class M3UCacheServiceTests
    {
        string _dir = "";
        PlaybackSettings _originalSettings = null!;
        M3UCacheService _cache = null!;

        [TestInitialize]
        public void Initialize()
        {
            _originalSettings = AppSettings.Current;
            AppSettings.Current = new PlaybackSettings { EnableM3uCache = true, M3uCacheTtlHours = 12 };
            _dir = Path.Combine(Path.GetTempPath(), "srcbox-m3ucache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _cache = new M3UCacheService(_dir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            AppSettings.Current = _originalSettings;
            try { Directory.Delete(_dir, true); } catch { }
        }

        static List<Channel> Channels(string name) => new()
        {
            new Channel { Name = name, TvgId = name.ToLowerInvariant(), Group = "test" }
        };

        [TestMethod]
        public async Task SaveThenLoad_RoundTripsAndLeavesNoStagingFiles()
        {
            const string url = "http://playlist.test/live.m3u";
            await _cache.SaveToCacheAsync(url, Channels("Alpha"));

            var (channels, fromCache, _) = await _cache.LoadFromCacheAsync(url);

            Assert.IsTrue(fromCache);
            Assert.IsNotNull(channels);
            Assert.AreEqual(1, channels!.Count);
            Assert.AreEqual("Alpha", channels[0].Name);
            Assert.AreEqual(0, Directory.GetFiles(_dir, "*.tmp").Length, "原子写入不能遗留临时文件");
        }

        [TestMethod]
        public async Task ConcurrentSavesAndLoads_NeverExposePartialJsonOrStagingFiles()
        {
            const string url = "http://playlist.test/concurrent.m3u";
            await _cache.SaveToCacheAsync(url, Channels("Initial"));

            var writers = Enumerable.Range(0, 16).Select(i => Task.Run(async () =>
            {
                for (var round = 0; round < 5; round++)
                    await _cache.SaveToCacheAsync(url, Channels($"Alpha{i}-{round}"));
            })).ToArray();
            var readers = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
            {
                for (var round = 0; round < 15; round++)
                {
                    var (channels, fromCache, _) = await _cache.LoadFromCacheAsync(url);
                    if (fromCache)
                        Assert.IsTrue(channels != null && channels.Count == 1,
                            "读取方只能看到完整的旧版或新版缓存，不能看到半写文件");
                }
            })).ToArray();

            await Task.WhenAll(writers.Concat(readers));
            Assert.AreEqual(0, Directory.GetFiles(_dir, "*.tmp").Length);

            var (final, finalFromCache, _) = await _cache.LoadFromCacheAsync(url);
            Assert.IsTrue(finalFromCache);
            Assert.IsNotNull(final);
            Assert.AreEqual(1, final!.Count);
            Assert.IsTrue(final[0].Name.StartsWith("Alpha", StringComparison.Ordinal));
        }
    }
}
