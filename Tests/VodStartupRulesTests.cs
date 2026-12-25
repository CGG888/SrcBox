using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class MpegTsProbeRulesTests
    {
        [TestMethod]
        public void Resolve_UsesFastProbeForLanAndRealtimeVodTs()
        {
            var lan = MpegTsProbeRules.Resolve("http://192.168.1.5:8080/vod/play/453081945.ts?tid=abc", PlaybackBufferMode.Vod, recordingMode: false);
            Assert.AreEqual(MpegTsProbeRules.VodRealtimeOrLan, lan);

            var rtp = MpegTsProbeRules.Resolve("http://gateway.example.com/rtp/225.1.1.1:1234", PlaybackBufferMode.Vod, recordingMode: false);
            Assert.AreEqual(MpegTsProbeRules.VodRealtimeOrLan, rtp);

            var loopback = MpegTsProbeRules.Resolve("http://127.0.0.1:8080/vod/play/1.ts", PlaybackBufferMode.Vod, recordingMode: false);
            Assert.AreEqual(MpegTsProbeRules.VodRealtimeOrLan, loopback);

            var private10 = MpegTsProbeRules.Resolve("http://10.0.0.5:8080/vod/1.ts", PlaybackBufferMode.Vod, recordingMode: false);
            Assert.AreEqual(MpegTsProbeRules.VodRealtimeOrLan, private10);
        }

        [TestMethod]
        public void Resolve_KeepsFullTrackProbeForPublicVodTs()
        {
            var httpsPublic = MpegTsProbeRules.Resolve("https://cdn.example.com/movies/4k-hevc.ts?token=xyz", PlaybackBufferMode.Vod, recordingMode: false);
            Assert.AreEqual(MpegTsProbeRules.VodDefault, httpsPublic);

            var ipv4Public = MpegTsProbeRules.Resolve("http://203.0.113.10:8080/streams/multi-audio.ts", PlaybackBufferMode.Vod, recordingMode: false);
            Assert.AreEqual(MpegTsProbeRules.VodDefault, ipv4Public);
        }

        [TestMethod]
        public void Resolve_PreservesLiveAndRecordingProfiles()
        {
            var live = MpegTsProbeRules.Resolve("http://192.168.1.5:8080/live/1.ts", PlaybackBufferMode.Live, recordingMode: false);
            Assert.AreEqual(MpegTsProbeRules.Live, live);

            var rec = MpegTsProbeRules.Resolve("http://192.168.1.5:8080/vod/1.ts", PlaybackBufferMode.Vod, recordingMode: true);
            Assert.AreEqual(MpegTsProbeRules.Recording, rec);
        }
    }

    [TestClass]
    public class VodStartupRulesTests
    {
        [TestMethod]
        public void StartupNotice_DefersWithinOneSecondAndShowsPastGrace()
        {
            Assert.IsFalse(VodStartupRules.ShouldShowStartupNoticeImmediately(isRecovering: false, recoveryStage: 0));
            Assert.IsFalse(VodStartupRules.ShouldShowStartupNotice(isRecovering: false, recoveryStage: 0, alreadyShown: false, elapsedMs: 500));
            Assert.IsFalse(VodStartupRules.ShouldShowStartupNotice(isRecovering: false, recoveryStage: 0, alreadyShown: false, elapsedMs: 999));

            Assert.IsTrue(VodStartupRules.ShouldShowStartupNotice(isRecovering: false, recoveryStage: 0, alreadyShown: false, elapsedMs: 1000));
            Assert.IsFalse(VodStartupRules.ShouldShowStartupNotice(isRecovering: false, recoveryStage: 0, alreadyShown: true, elapsedMs: 1500));
        }

        [TestMethod]
        public void StartupNotice_NeverHidesDuringRecovery()
        {
            Assert.IsTrue(VodStartupRules.ShouldShowStartupNoticeImmediately(isRecovering: true, recoveryStage: 0));
            Assert.IsTrue(VodStartupRules.ShouldShowStartupNoticeImmediately(isRecovering: false, recoveryStage: 1));
            Assert.IsTrue(VodStartupRules.ShouldShowStartupNotice(isRecovering: true, recoveryStage: 0, alreadyShown: false, elapsedMs: 0));
            Assert.IsTrue(VodStartupRules.ShouldShowStartupNotice(isRecovering: false, recoveryStage: 2, alreadyShown: false, elapsedMs: 0));
        }

        [TestMethod]
        public void HasPlaybackStarted_AcceptsDurationLessHttpTsOnceClockAdvances()
        {
            const string url = "http://192.168.1.5:8080/vod/play/453081945.ts?tid=13111";

            // Before MinLoadAgeForStartedMs with unknown duration: wait for the load to settle.
            Assert.IsFalse(VodStartupRules.HasPlaybackStarted(
                timePos: 0.2, duration: null, loadAgeMs: 100,
                idleActive: false, coreIdle: false,
                expectedMediaUrl: url, activeMediaPath: url));

            // After MinLoadAgeForStartedMs with duration unknown/0 and active clock: started.
            Assert.IsTrue(VodStartupRules.HasPlaybackStarted(
                timePos: 0.2, duration: null, loadAgeMs: 250,
                idleActive: false, coreIdle: false,
                expectedMediaUrl: url, activeMediaPath: url));

            Assert.IsTrue(VodStartupRules.HasPlaybackStarted(
                timePos: 0.2, duration: 0, loadAgeMs: 300,
                idleActive: false, coreIdle: false,
                expectedMediaUrl: url, activeMediaPath: url));
        }

        [TestMethod]
        public void HasPlaybackStarted_RejectsResidualPreviousEpisodePosition()
        {
            const string prevUrl = "http://192.168.1.5:8080/vod/play/111.ts?tid=1";
            const string nextUrl = "http://192.168.1.5:8080/vod/play/222.ts?tid=1";

            // 1. mpv still reports the previous episode's path with pos=600s.
            Assert.IsFalse(VodStartupRules.HasPlaybackStarted(
                timePos: 600, duration: 1200, loadAgeMs: 300,
                idleActive: false, coreIdle: false,
                expectedMediaUrl: nextUrl, activeMediaPath: prevUrl,
                previousEpisodePos: 600));

            // 2. mpv is still idle/core-idle while loading the new episode.
            Assert.IsFalse(VodStartupRules.HasPlaybackStarted(
                timePos: 600, duration: 1200, loadAgeMs: 300,
                idleActive: false, coreIdle: true,
                expectedMediaUrl: nextUrl, activeMediaPath: nextUrl));

            Assert.IsFalse(VodStartupRules.HasPlaybackStarted(
                timePos: 600, duration: 1200, loadAgeMs: 300,
                idleActive: true, coreIdle: false,
                expectedMediaUrl: nextUrl, activeMediaPath: nextUrl));

            // 3. Even if activeMediaPath is missing or identical (reconnect), a residual 600s clock is rejected.
            Assert.IsFalse(VodStartupRules.HasPlaybackStarted(
                timePos: 600.2, duration: 1200, loadAgeMs: 300,
                idleActive: false, coreIdle: false,
                expectedMediaUrl: nextUrl, activeMediaPath: null,
                previousEpisodePos: 600));

            // 4. Once the new episode resets near 0 and advances actively, it is accepted.
            Assert.IsTrue(VodStartupRules.HasPlaybackStarted(
                timePos: 0.3, duration: 0, loadAgeMs: 300,
                idleActive: false, coreIdle: false,
                expectedMediaUrl: nextUrl, activeMediaPath: nextUrl,
                previousEpisodePos: 600));
        }
    }
}
