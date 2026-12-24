using System;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Services;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VodPlaybackProxyTests
    {
        [TestMethod]
        public void Normalize_AcceptsHttpEndpointsAndRejectsUnsupportedAddresses()
        {
            Assert.IsTrue(VodPlaybackProxy.TryNormalize("127.0.0.1:7890", out var bare));
            Assert.AreEqual("http://127.0.0.1:7890", bare);
            Assert.IsTrue(VodPlaybackProxy.TryNormalize(" http://user:pass@proxy.example:8080 ", out var auth));
            Assert.AreEqual("http://user:pass@proxy.example:8080", auth);
            Assert.IsTrue(VodPlaybackProxy.TryNormalize("http://[::1]:7890/", out _));

            foreach (var invalid in new[]
            {
                "", "   ", "ftp://proxy.example:21", "socks5://127.0.0.1:1080", "https://proxy.example:443",
                "http://proxy.example:8080/path", "http://proxy.example:8080/?a=b", "http://proxy.example:8080/#x",
                "http://:8080", "not a host"
            })
            {
                Assert.IsFalse(VodPlaybackProxy.TryNormalize(invalid, out _), $"should reject '{invalid}'");
            }
        }

        [TestMethod]
        public void Describe_NeverExposesProxyCredentials()
        {
            var display = VodPlaybackProxy.Describe("http://alice:s3cret@proxy.example:8080");

            Assert.AreEqual("http://***@proxy.example:8080", display);
            Assert.IsFalse(display.Contains("alice", StringComparison.Ordinal));
            Assert.IsFalse(display.Contains("s3cret", StringComparison.Ordinal));
        }

        [TestMethod]
        public void SettingsViewModel_ValidatesAndRoundTripsPlaybackProxy()
        {
            var settings = new VodSettings { PlaybackProxyEnabled = true, PlaybackProxyUrl = " proxy.example:8080 " };
            var clone = settings.Clone();
            Assert.IsTrue(clone.PlaybackProxyEnabled);
            Assert.AreEqual(" proxy.example:8080 ", clone.PlaybackProxyUrl);

            var vm = new SettingsVodViewModel();
            vm.LoadFrom(settings);
            Assert.IsTrue(vm.PlaybackProxyEnabled);
            Assert.IsNull(vm.Validate());
            var saved = vm.BuildSaveConfig();
            Assert.IsTrue(saved.PlaybackProxyEnabled);
            Assert.AreEqual("http://proxy.example:8080", saved.PlaybackProxyUrl);

            vm.PlaybackProxyUrl = "";
            Assert.IsNotNull(vm.Validate(), "enabled proxy needs an address");
            vm.PlaybackProxyUrl = "socks5://127.0.0.1:1080";
            Assert.IsNotNull(vm.Validate(), "only HTTP proxies are supported");
            vm.PlaybackProxyEnabled = false;
            Assert.IsNull(vm.Validate(), "a disabled proxy does not block saving other settings");
            var disabled = vm.BuildSaveConfig();
            Assert.IsFalse(disabled.PlaybackProxyEnabled);
            Assert.IsFalse(VodPlaybackProxy.TryResolve(disabled, out var disabledProxy));
            Assert.AreEqual("", disabledProxy);
        }

        [TestMethod]
        public void PlayVodUrl_PassesProxyOnlyWhenEnabledAndValid()
        {
            var original = AppSettings.Current.Vod;
            try
            {
                var shell = new MainShellViewModel();
                var engine = new FakePlayerEngine();
                shell.InjectServices(new EpgService(), engine, null!);

                AppSettings.Current.Vod = new VodSettings { PlaybackProxyEnabled = true, PlaybackProxyUrl = "127.0.0.1:7890" };
                shell.ChannelPlaybackActions.PlayVodUrl("https://cdn.example/episode.m3u8", "Demo", 1);
                Assert.AreEqual(1, engine.VodLoads.Count);
                Assert.AreEqual("https://cdn.example/episode.m3u8", engine.VodLoads[0].Url);
                Assert.AreEqual("http://127.0.0.1:7890", engine.VodLoads[0].ProxyUrl);
                Assert.AreEqual(PlaybackBufferMode.Vod, engine.BufferMode);

                AppSettings.Current.Vod.PlaybackProxyEnabled = false;
                shell.ChannelPlaybackActions.PlayVodUrl("https://cdn.example/episode2.m3u8", "Demo", 2);
                Assert.AreEqual(2, engine.VodLoads.Count);
                Assert.IsNull(engine.VodLoads[1].ProxyUrl);

                AppSettings.Current.Vod.PlaybackProxyEnabled = true;
                AppSettings.Current.Vod.PlaybackProxyUrl = "socks5://127.0.0.1:1080";
                shell.ChannelPlaybackActions.PlayVodUrl("https://cdn.example/episode3.m3u8", "Demo", 3);
                Assert.IsNull(engine.VodLoads[2].ProxyUrl);
                Assert.IsFalse(shell.ChannelPlaybackActions.LastVodProxyUsed);
            }
            finally
            {
                AppSettings.Current.Vod = original;
            }
        }

        [TestMethod]
        public void PlayVodUrl_DirectFallbackOverloadBypassesConfiguredProxy()
        {
            var original = AppSettings.Current.Vod;
            try
            {
                var shell = new MainShellViewModel();
                var engine = new FakePlayerEngine();
                shell.InjectServices(new EpgService(), engine, null!);
                AppSettings.Current.Vod = new VodSettings { PlaybackProxyEnabled = true, PlaybackProxyUrl = "127.0.0.1:7890" };

                shell.ChannelPlaybackActions.PlayVodUrl("https://cdn.example/episode.m3u8", "Demo", 1, allowProxy: false);
                Assert.AreEqual(1, engine.VodLoads.Count);
                Assert.IsNull(engine.VodLoads[0].ProxyUrl);
                Assert.IsFalse(shell.ChannelPlaybackActions.LastVodProxyUsed);

                shell.ChannelPlaybackActions.PlayVodUrl("https://cdn.example/episode.m3u8", "Demo", 1);
                Assert.AreEqual("http://127.0.0.1:7890", engine.VodLoads[1].ProxyUrl);
                Assert.IsTrue(shell.ChannelPlaybackActions.LastVodProxyUsed);
            }
            finally
            {
                AppSettings.Current.Vod = original;
            }
        }

        [TestMethod]
        public void ProxyFallbackRules_OnlyTriggersOnceWhenProxiedLoadGoesIdle()
        {
            Assert.IsTrue(VodProxyFallbackRules.ShouldFallbackToDirect(true, false, false, 1.5, true));
            Assert.IsFalse(VodProxyFallbackRules.ShouldFallbackToDirect(true, false, false, 0.5, true), "too early");
            Assert.IsFalse(VodProxyFallbackRules.ShouldFallbackToDirect(true, false, true, 10, true), "already playing");
            Assert.IsFalse(VodProxyFallbackRules.ShouldFallbackToDirect(true, true, false, 10, true), "already retried");
            Assert.IsFalse(VodProxyFallbackRules.ShouldFallbackToDirect(false, false, false, 10, true), "proxy not used");
            Assert.IsFalse(VodProxyFallbackRules.ShouldFallbackToDirect(true, false, false, 10, false), "not idle");
        }
    }
}
