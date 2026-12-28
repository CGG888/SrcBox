using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Vod;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodPlaybackOptimizationTests
    {
        static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "srcbox-vod-opt-tests");
        static string NewResumePath() => Path.Combine(TempRoot, "resume-" + Guid.NewGuid().ToString("N") + ".json");

        static VodSettings Settings(params VodSite[] sites) => new VodSettings
        {
            Enabled = true,
            LegalConsentVersion = VodSettings.CurrentLegalConsentVersion,
            DefaultPlayMode = VodPlayMode.SmartM3u8,
            PageSize = 20,
            TimeoutSeconds = 3,
            FallbackEnabled = true,
            Sites = new List<VodSite>(sites)
        };

        static VodSite Site(string id, bool primary) => new VodSite
        {
            Id = id, Name = id.ToUpperInvariant(), Api = "https://" + id + ".example/api", Primary = primary
        };

        static VodSourceRef Ref(string siteId, bool primary) => new VodSourceRef
        {
            SiteId = siteId,
            SiteName = siteId.ToUpperInvariant(),
            VodId = "v1",
            DetailApiUrl = "https://api." + siteId + ".test/api.php/provide/vod",
            SiteOrder = primary ? 0 : 1,
            IsPrimarySite = primary
        };

        sealed class FakeProvider : IVodProvider
        {
            public VodSiteFormat Format => VodSiteFormat.Json;
            public IReadOnlyDictionary<string, VodItem?>? DetailBySite { get; set; }
            public Task<IReadOnlyList<VodItem>> SearchAsync(VodSite site, string keyword, int page, int timeout, CancellationToken ct)
                => Task.FromResult<IReadOnlyList<VodItem>>(Array.Empty<VodItem>());
            public Task<VodItem?> LoadDetailAsync(VodSite site, string vodId, int timeout, CancellationToken ct)
            {
                if (DetailBySite != null && DetailBySite.TryGetValue(site.Id, out var item)) return Task.FromResult(item);
                return Task.FromResult<VodItem?>(null);
            }
        }

        [TestMethod]
        public void Metrics_CountsUnderrunTransitionsAndWindow()
        {
            var metrics = new VodPlaybackMetrics();
            metrics.Begin();
            metrics.MarkFirstFrame(820);
            var t0 = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

            Assert.IsFalse(metrics.Sample(8.0, 2_000_000, false, 0, t0));
            Assert.IsTrue(metrics.Sample(0.2, 900_000, true, 1, t0.AddSeconds(5)), "first stall starts an underrun");
            Assert.IsFalse(metrics.Sample(0.1, 900_000, true, 1, t0.AddSeconds(6)), "continuing stall is not a new underrun");
            Assert.IsFalse(metrics.Sample(1.5, 900_000, false, 2, t0.AddSeconds(7)));
            Assert.IsTrue(metrics.Sample(0.1, 500_000, true, 3, t0.AddSeconds(40)));
            Assert.IsFalse(metrics.Sample(1.0, 500_000, false, 3, t0.AddSeconds(41)));
            Assert.IsTrue(metrics.Sample(0.1, 500_000, true, 3, t0.AddSeconds(75)));

            Assert.AreEqual(3, metrics.Underruns);
            Assert.AreEqual(2, metrics.UnderrunsWithin(t0.AddSeconds(80)));
            Assert.AreEqual(1, metrics.UnderrunsWithin(t0.AddSeconds(130)), "old underruns leave the sliding window");
            Assert.AreEqual(820, metrics.FirstFrameMs);
            Assert.AreEqual(0.1, metrics.MinCacheSeconds);
            Assert.AreEqual(8.0, metrics.MaxCacheSeconds);
            StringAssert.Contains(metrics.Describe(), "underruns=3");
            StringAssert.Contains(metrics.Describe(), "firstFrameMs=820");
        }

        [TestMethod]
        public void HealthRules_RequireSustainedUnderrunsAlternativeAndCooldown()
        {
            Assert.IsTrue(VodPlaybackHealthRules.IsHighBitrate(2160, null));
            Assert.IsTrue(VodPlaybackHealthRules.IsHighBitrate(1080, 15_000_000));
            Assert.IsFalse(VodPlaybackHealthRules.IsHighBitrate(1080, 4_000_000));

            Assert.IsFalse(VodPlaybackHealthRules.ShouldEscalate(3, -1, false, false), "no alternative line");
            Assert.IsFalse(VodPlaybackHealthRules.ShouldEscalate(2, -1, true, false), "not enough underruns");
            Assert.IsFalse(VodPlaybackHealthRules.ShouldEscalate(3, -1, true, true), "recovery already running");
            Assert.IsTrue(VodPlaybackHealthRules.ShouldEscalate(3, -1, true, false));
            Assert.IsFalse(VodPlaybackHealthRules.ShouldEscalate(3, 30, true, false), "inside cooldown");
            Assert.IsTrue(VodPlaybackHealthRules.ShouldEscalate(3, 120, true, false));
        }

        [TestMethod]
        public async Task Coordinator_PrefetchCachesExtractionForRealPlayback()
        {
            var settings = Settings(Site("a", primary: true));
            var aggregator = new VodAggregator(_ => new FakeProvider());
            var extractCalls = 0;
            var coordinator = new VodPlaybackCoordinator(aggregator, new VodResumeStore(NewResumePath()),
                () => settings, _ => true,
                (_, __, ___) => { Interlocked.Increment(ref extractCalls); return Task.FromResult("https://cdn.example/ep1.m3u8"); });
            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "Prefetch",
                PlayUrl = "Ep1$https://site/play/1#Ep2$https://site/play/2"
            };
            var request = new VodPlaybackRequest(detail, Ref("a", primary: true), 0, 0, false);

            Assert.IsTrue(await coordinator.PrefetchAsync(request));
            Assert.AreEqual(1, extractCalls);
            var result = await coordinator.PlayAsync(request);
            Assert.AreEqual(VodPlayOutcome.Extracted, result.Outcome);
            Assert.AreEqual("https://cdn.example/ep1.m3u8", result.MediaUrl);
            Assert.AreEqual(1, extractCalls, "prefetched episode must reuse the cached media URL");
        }

        [TestMethod]
        public async Task Coordinator_RacesCandidatesSoFastSourceWins()
        {
            var settings = Settings(Site("a", primary: true), Site("b", primary: false));
            var refA = Ref("a", primary: true);
            var refB = Ref("b", primary: false);
            var detailA = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "Race",
                PlayUrl = "Ep1$https://site/play/slow",
                Sources = new[] { refA, refB }
            };
            var provider = new FakeProvider
            {
                DetailBySite = new Dictionary<string, VodItem?>
                {
                    ["b"] = new VodItem { SiteId = "b", SiteName = "B", VodId = "v1", Title = "Race",
                        PlayUrl = "Ep1$https://cdn/b/1.m3u8" }
                }
            };
            var aggregator = new VodAggregator(_ => provider);
            var slowExtract = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var coordinator = new VodPlaybackCoordinator(aggregator, new VodResumeStore(NewResumePath()),
                () => settings, _ => true,
                (_, __, ct) => slowExtract.Task.WaitAsync(ct));

            var watch = Stopwatch.StartNew();
            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detailA, refA, 0, 0, false));
            Assert.AreEqual(VodPlayOutcome.Direct, result.Outcome, "the fast direct candidate must win the race");
            Assert.AreEqual("https://cdn/b/1.m3u8", result.MediaUrl);
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(2), "slow extraction must not delay startup");
            slowExtract.TrySetResult("https://cdn/a/slow.m3u8");
        }
    }
}
