using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        public async Task Coordinator_DirectM3u8CombinesParseInterfaceIntoPlayableUrl()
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
            var coordinator = new VodPlaybackCoordinator(
                aggregator, new VodResumeStore(NewResumePath()), () => settings,
                _ => true, (_, __, ___) => Task.FromResult(string.Empty));

            var result = await coordinator.PlayAsync(request);
            Assert.AreEqual(VodPlayOutcome.Direct, result.Outcome);
            Assert.AreEqual("https://parse.example/?url=https://cdn/a/1.m3u8", result.MediaUrl);
            Assert.AreEqual("https://cdn/a/1.m3u8", result.PageUrl);
        }

        [TestMethod]
        public async Task Coordinator_DoesNotCombineWhenParseInterfaceUnset()
        {
            var agg = new VodAggregator(_ => new FakeProvider());
            var detail = new VodItem
            {
                SiteId = "a", SiteName = "A", VodId = "v1", Title = "San Ti",
                PlayUrl = "Ep1$https://cdn/a/1.m3u8"
            };
            var coordinator = new VodPlaybackCoordinator(
                agg, new VodResumeStore(NewResumePath()), () => Settings(),
                _ => true, (_, __, ___) => Task.FromResult(string.Empty));

            var result = await coordinator.PlayAsync(new VodPlaybackRequest(detail, Ref("a"), 0, 0, false));
            Assert.AreEqual(VodPlayOutcome.Direct, result.Outcome);
            Assert.AreEqual("https://cdn/a/1.m3u8", result.MediaUrl);
        }

        [TestMethod]
        public async Task Coordinator_PlayerPageExtractsM3u8ThenCombinesWithParseInterface()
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

            var extractorCalls = 0;
            var viaExtractor = new VodPlaybackCoordinator(
                agg, new VodResumeStore(NewResumePath()), () => settings,
                _ => true,
                (_, __, ___) => { extractorCalls++; return Task.FromResult("https://cdn/extracted.m3u8"); });

            var extracted = await viaExtractor.PlayAsync(request);
            Assert.AreEqual(1, extractorCalls);
            Assert.AreEqual(VodPlayOutcome.Extracted, extracted.Outcome);
            Assert.AreEqual("https://parse.example/?url=https://cdn/extracted.m3u8", extracted.MediaUrl);
            Assert.AreEqual("https://site/play/1", extracted.PageUrl);

            var noExtract = new VodPlaybackCoordinator(
                agg, new VodResumeStore(NewResumePath()), () => settings,
                _ => false,
                (_, __, ___) => Task.FromResult(string.Empty));
            var failed = await noExtract.PlayAsync(request);
            Assert.AreEqual(VodPlayOutcome.Failed, failed.Outcome);
            Assert.IsNull(failed.MediaUrl);
        }

        [TestMethod]
        public async Task Coordinator_EmbeddedResolveAlsoCombinesParseInterface()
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
                _ => true, (_, __, ___) => Task.FromResult(string.Empty));

            var result = await coordinator.ResolveEmbeddedAsync(new VodPlaybackRequest(detail, Ref("a"), 0, 0, false));
            Assert.AreEqual(VodPlayOutcome.Direct, result.Outcome);
            Assert.AreEqual("https://parse.example/?url=https://cdn/a/1.m3u8", result.MediaUrl);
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
    }
}
