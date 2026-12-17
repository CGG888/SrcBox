using System;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Pure policy tests for the exit hardening: every playback/probe path resolves through
    /// <see cref="GatewayPlaybackPolicy"/> with an owner context and protected URLs fail closed.
    /// </summary>
    [TestClass]
    public class GatewayPlaybackGuardTests
    {
        private const string Origin = "http://192.168.1.10:5140";
        private const string OtherOrigin = "http://192.168.1.10:5141";

        private static M3uSource RtpSource(string id, string? plainToken, bool requiresCredential = true, string origin = Origin, string? savedUrl = null)
            => new M3uSource
            {
                Id = id,
                Name = "RTP " + id,
                Url = savedUrl ?? origin.TrimEnd('/') + "/playlist.m3u",
                Gateway = new GatewayBinding
                {
                    Type = GatewayType.Rtp2Httpd,
                    Origin = origin,
                    ProtectedToken = plainToken == null ? null : GatewayCredentialCodec.Protect(plainToken),
                    RequiresCredential = requiresCredential
                }
            };

        private static M3uSource ManualSource(string id = "manual", string url = "http://cdn.example/list.m3u")
            => new M3uSource { Id = id, Name = "Manual", Url = url };

        private static T WithSettings<T>(Action<PlaybackSettings> configure, Func<T> action)
        {
            var original = AppSettings.Current;
            var settings = new PlaybackSettings();
            configure(settings);
            AppSettings.Current = settings;
            try
            {
                return action();
            }
            finally
            {
                AppSettings.Current = original;
            }
        }

        [TestMethod]
        public void ReplayWithoutOwnerMarker_BlocksProtectedOriginEvenWhenRawCarriesAToken()
        {
            var source = RtpSource("rtp-protected", "owner-secret");
            WithSettings<int>(s => s.SavedSources.Add(source), () =>
            {
                const string raw = Origin + "/live?r2h-token=stale-token&x=1";
                foreach (var channel in new Channel?[]
                {
                    null,
                    new Channel { Name = "Unowned" },
                    new Channel { Name = "BlankOwner", OwnerSourceId = "   " }
                })
                {
                    var result = GatewayPlaybackPolicy.ResolveForChannel(channel, raw);
                    Assert.IsTrue(result.IsBlocked, channel?.Name ?? "<null>");
                    Assert.AreEqual("", result.Url);
                    Assert.AreEqual("", GatewayPlaybackPolicy.ApplyForChannel(channel, raw));
                }

                // The same raw URL is playable only after the owner context re-issues the credential.
                var owned = GatewayPlaybackPolicy.ResolveForChannel(new Channel { Name = "Owned", OwnerSourceId = "rtp-protected" }, raw);
                Assert.IsFalse(owned.IsBlocked);
                Assert.AreNotEqual(raw, owned.Url);
                Assert.IsFalse(owned.Url.Contains("stale-token"), owned.Url);
                Assert.IsTrue(owned.Url.Contains("r2h-token=owner-secret"), owned.Url);
                return 0;
            });
        }

        [TestMethod]
        public void ProtectedChannel_WithMissingOrCorruptCredential_FailsClosedForEveryUrl()
        {
            var corrupt = RtpSource("rtp-corrupt", "never-used");
            corrupt.Gateway!.ProtectedToken = "sb-gw-v1:AAAA";
            var missing = RtpSource("rtp-missing", null, requiresCredential: true);
            WithSettings<int>(s =>
            {
                s.SavedSources.Add(corrupt);
                s.SavedSources.Add(missing);
            }, () =>
            {
                var urls = new[]
                {
                    Origin + "/live?x=1",
                    Origin + "/live?r2h-token=stale-token&x=1",
                    OtherOrigin + "/live?x=1",
                    "https://192.168.1.10:5140/live?x=1",
                    "rtsp://192.168.1.10:5140/live",
                    "/relative/live",
                    "",
                    null
                };
                foreach (var id in new[] { "rtp-corrupt", "rtp-missing" })
                {
                    var channel = new Channel { Name = "Protected " + id, OwnerSourceId = id };
                    foreach (var raw in urls)
                    {
                        var result = GatewayPlaybackPolicy.ResolveForChannel(channel, raw);
                        Assert.IsTrue(result.IsBlocked, id + " " + (raw ?? "<null>"));
                        Assert.AreEqual("", result.Url, id + " " + (raw ?? "<null>"));
                        Assert.AreEqual("", GatewayPlaybackPolicy.ApplyForChannel(channel, raw));
                    }
                }
                return 0;
            });
        }

        [TestMethod]
        public void ProtectedChannel_WithValidOwner_SignsBoundOriginAndRejectsEverythingElse()
        {
            var source = RtpSource("rtp-protected", "owner-secret");
            WithSettings<int>(s => s.SavedSources.Add(source), () =>
            {
                var channel = new Channel { Name = "Owned", OwnerSourceId = "rtp-protected" };
                const string raw = Origin + "/rtp/239.0.0.1:5000?fcc=1&r2h-token=stale#frag";
                var resolved = GatewayPlaybackPolicy.ResolveForChannel(channel, raw);
                Assert.IsFalse(resolved.IsBlocked);
                Assert.AreEqual(Origin + "/rtp/239.0.0.1:5000?fcc=1&r2h-token=owner-secret#frag", resolved.Url);
                Assert.AreEqual(resolved.Url, GatewayPlaybackPolicy.ApplyForChannel(channel, raw));
                Assert.IsTrue(GatewayPlaybackPolicy.IsProtectedChannel(channel));

                foreach (var blockedRaw in new[]
                {
                    OtherOrigin + "/rtp/239.0.0.1:5000",
                    "https://192.168.1.10:5140/rtp/239.0.0.1:5000",
                    "http://cdn.example/live?x=1",
                    "rtsp://192.168.1.10:5140/live",
                    null
                })
                {
                    var blocked = GatewayPlaybackPolicy.ResolveForChannel(channel, blockedRaw);
                    Assert.IsTrue(blocked.IsBlocked, blockedRaw ?? "<null>");
                    Assert.AreEqual("", blocked.Url);
                }
                return 0;
            });
        }

        [TestMethod]
        public void OrdinaryChannelsAndUnprotectedRtp_KeepTheirUrlsUnchanged()
        {
            var openRtp = RtpSource("rtp-open", null, requiresCredential: false);
            var manual = ManualSource();
            WithSettings<int>(s =>
            {
                s.SavedSources.Add(openRtp);
                s.SavedSources.Add(manual);
            }, () =>
            {
                const string ordinary = "http://cdn.example/live?x=a%3Db&r2h-token=upstream#frag";
                // Only gateway-owned channels carry OwnerSourceId; ordinary M3U channels have none.
                foreach (var channel in new Channel?[] { null, new Channel { Name = "Unowned" }, new Channel { Name = "Manual" } })
                {
                    var resolved = GatewayPlaybackPolicy.ResolveForChannel(channel, ordinary);
                    Assert.IsFalse(resolved.IsBlocked);
                    Assert.AreEqual(ordinary, resolved.Url);
                    Assert.AreEqual(ordinary, GatewayPlaybackPolicy.ApplyForChannel(channel, ordinary));
                }

                // An unprotected rtp2httpd source keeps the previous raw pass-through behaviour.
                const string openRaw = Origin + "/live?x=1&r2h-token=existing";
                var openChannel = new Channel { Name = "Open", OwnerSourceId = "rtp-open" };
                var open = GatewayPlaybackPolicy.ResolveForChannel(openChannel, openRaw);
                Assert.IsFalse(open.IsBlocked);
                Assert.AreEqual(openRaw, open.Url);
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedChannel(openChannel));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedOriginUrl(openRaw));
                Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedOriginUrl(Origin + "/epg.xml"));
                return 0;
            });
        }

        [TestMethod]
        public void TokenlessEnhancements_AreBlockedOnlyOnProtectedOrigin()
        {
            var protectedSource = RtpSource("rtp-protected", "owner-secret");
            WithSettings<int>(s =>
            {
                s.SavedSources.Add(protectedSource);
                s.SavedSources.Add(ManualSource());
                s.SavedSources.Add(RtpSource("rtp-open", null, requiresCredential: false));
            }, () =>
            {
                // Probe / preheat / thumbnail / EPG use the same origin predicate.
                foreach (var raw in new[]
                {
                    Origin + "/live?x=1",
                    Origin + "/rtp/239.0.0.1:5000",
                    Origin + "/epg.xml?r2h-token=stale",
                    Origin + "/snapshot"
                })
                {
                    Assert.IsTrue(GatewayPlaybackPolicy.IsProtectedOriginUrl(raw), raw);
                }

                foreach (var safe in new[]
                {
                    OtherOrigin + "/live",
                    "https://192.168.1.10:5140/live?x=1",
                    "http://cdn.example/live?r2h-token=x",
                    "http://192.168.1.10:8080/live?x=1",
                    "rtsp://192.168.1.10:5140/live",
                    "",
                    null
                })
                {
                    Assert.IsFalse(GatewayPlaybackPolicy.IsProtectedOriginUrl(safe), safe ?? "<null>");
                }
                return 0;
            });
        }

        [TestMethod]
        public void ProtectedHistoryUrl_RequiresLiveResourceOrConfiguredArchivePath()
        {
            WithSettings<int>(s =>
            {
                s.Replay.Enabled = false;
                s.Timeshift.Enabled = false;
            }, () =>
            {
                var channel = new Channel
                {
                    Id = "news", Name = "News", OwnerSourceId = "rtp-protected",
                    CatchupSource = Origin + "/archive/{id}?start={start}&end={end}"
                };
                channel.Sources.Add(new Source { Url = Origin + "/rtp/239.0.0.1:5000" });

                Assert.IsTrue(MainWindowChannelPlaybackActionsViewModel.ChannelCanOwnProtectedHistoryUrl(channel, Origin + "/rtp/239.0.0.1:5000"));
                Assert.IsTrue(MainWindowChannelPlaybackActionsViewModel.ChannelCanOwnProtectedHistoryUrl(channel, Origin + "/rtp/239.0.0.1:5000?playseek=20261218010000-20261218020000"));
                Assert.IsTrue(MainWindowChannelPlaybackActionsViewModel.ChannelCanOwnProtectedHistoryUrl(channel, Origin + "/archive/news?start=20261218010000&end=20261218020000"));

                // A key/name match alone cannot lend a gateway token to an unrelated resource.
                Assert.IsFalse(MainWindowChannelPlaybackActionsViewModel.ChannelCanOwnProtectedHistoryUrl(channel, Origin + "/admin/shutdown"));
                Assert.IsFalse(MainWindowChannelPlaybackActionsViewModel.ChannelCanOwnProtectedHistoryUrl(channel, Origin + "/archive/other?start=x"));
                Assert.IsFalse(MainWindowChannelPlaybackActionsViewModel.ChannelCanOwnProtectedHistoryUrl(channel, OtherOrigin + "/rtp/239.0.0.1:5000"));
                Assert.IsFalse(MainWindowChannelPlaybackActionsViewModel.ChannelCanOwnProtectedHistoryUrl(channel, "https://192.168.1.10:5140/archive/news?start=x"));
                Assert.IsFalse(MainWindowChannelPlaybackActionsViewModel.ChannelCanOwnProtectedHistoryUrl(channel, "http://cdn.example/archive/news?start=x"));
                return 0;
            });
        }
    }
}
