using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PlaybackStallWatchdogTests
    {
        static readonly DateTime T0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        static PlaybackStreamSignals Frozen(double pos = 100) => new PlaybackStreamSignals(pos, false, false, false, false, false);

        [TestMethod]
        public void FrozenPosition_BecomesBufferingThenUnresponsive()
        {
            var watchdog = new PlaybackStallWatchdog();

            var first = watchdog.Observe(T0, Frozen());
            Assert.AreEqual(PlaybackStallState.Healthy, first.State);
            Assert.IsFalse(first.ShouldProbe);

            var early = watchdog.Observe(T0.AddSeconds(1.0), Frozen());
            Assert.AreEqual(PlaybackStallState.Healthy, early.State, "below the buffering grace period");

            var buffering = watchdog.Observe(T0.AddSeconds(2.0), Frozen());
            Assert.AreEqual(PlaybackStallState.Buffering, buffering.State);
            Assert.IsFalse(buffering.ShouldProbe);
            Assert.AreEqual(2.0, buffering.StalledSeconds, 0.001);

            var unresponsive = watchdog.Observe(T0.AddSeconds(10.5), Frozen());
            Assert.AreEqual(PlaybackStallState.Unresponsive, unresponsive.State);
            Assert.IsTrue(unresponsive.ShouldProbe, "the first unresponsive tick asks for a probe");
        }

        [TestMethod]
        public void ProbeRequests_AreRateLimitedByTheProbeInterval()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, Frozen());

            Assert.IsTrue(watchdog.Observe(T0.AddSeconds(10.5), Frozen()).ShouldProbe);
            Assert.IsFalse(watchdog.Observe(T0.AddSeconds(11.0), Frozen()).ShouldProbe);
            Assert.IsFalse(watchdog.Observe(T0.AddSeconds(20.0), Frozen()).ShouldProbe);
            Assert.IsTrue(watchdog.Observe(T0.AddSeconds(20.6), Frozen()).ShouldProbe, "a new probe after the 10s interval");
        }

        [TestMethod]
        public void AdvancingPosition_RecoversAndRearmsProbing()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, Frozen(100));
            Assert.AreEqual(PlaybackStallState.Unresponsive, watchdog.Observe(T0.AddSeconds(11), Frozen(100)).State);

            var recovered = watchdog.Observe(T0.AddSeconds(12), Frozen(101));
            Assert.AreEqual(PlaybackStallState.Healthy, recovered.State);
            Assert.AreEqual(0, recovered.StalledSeconds);

            // A new stall after recovery must probe immediately (the previous cycle was reset).
            var stalledAgain = watchdog.Observe(T0.AddSeconds(22.5), Frozen(101));
            Assert.AreEqual(PlaybackStallState.Unresponsive, stalledAgain.State);
            Assert.IsTrue(stalledAgain.ShouldProbe);
        }

        [TestMethod]
        public void TinyPositionJitter_DoesNotCountAsProgress()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, Frozen(100));
            var buffering = watchdog.Observe(T0.AddSeconds(2), Frozen(100.01));
            Assert.AreEqual(PlaybackStallState.Buffering, buffering.State);
        }

        [TestMethod]
        public void PausedForCache_IsBufferingImmediately()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, new PlaybackStreamSignals(100, false, false, true, false, false));
            Assert.AreEqual(PlaybackStallState.Buffering, watchdog.State);
        }

        [TestMethod]
        public void PausedForCache_StaysBufferingWhilePositionStillTrickles()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, Frozen(100));
            var buffering = watchdog.Observe(T0.AddMilliseconds(500),
                new PlaybackStreamSignals(100.3, false, false, true, false, false));

            Assert.AreEqual(PlaybackStallState.Buffering, buffering.State,
                "mpv's cache pause is authoritative even if the last decoded frame advanced time-pos");
        }

        [TestMethod]
        public void PausedForCache_CreepingPositionDoesNotResetBufferingAge()
        {
            var watchdog = new PlaybackStallWatchdog();
            var first = watchdog.Observe(T0.AddMilliseconds(300),
                new PlaybackStreamSignals(100.3, false, false, true, false, false));
            Assert.AreEqual(PlaybackStallState.Buffering, first.State);
            Assert.AreEqual(0, first.StalledSeconds, 0.001);

            // While mpv waits for cache, its last decoded frame can keep reporting small advances.
            // Those samples must not restart the stall anchor or buffering would never reach the
            // probe / retry thresholds.
            var later = watchdog.Observe(T0.AddSeconds(2),
                new PlaybackStreamSignals(100.8, false, false, true, false, false));

            Assert.AreEqual(PlaybackStallState.Buffering, later.State);
            Assert.AreEqual(1.7, later.StalledSeconds, 0.001,
                "buffering age is measured from when the cache pause began");
        }

        [TestMethod]
        public void PausedForCache_Cleared_RecoversBeforeTimePosAdvances()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, new PlaybackStreamSignals(100, false, false, true, false, false));
            Assert.AreEqual(PlaybackStallState.Buffering, watchdog.State);

            // mpv released the cache pause between ticks; time-pos still reports the old position.
            var resumed = watchdog.Observe(T0.AddMilliseconds(500), Frozen(100));
            Assert.AreEqual(PlaybackStallState.Healthy, resumed.State);
            Assert.AreEqual(0, resumed.StalledSeconds);

            // Without paused-for-cache, a genuinely frozen stream still triggers the grace period.
            var frozenAgain = watchdog.Observe(T0.AddSeconds(2.0), Frozen(100));
            Assert.AreEqual(PlaybackStallState.Buffering, frozenAgain.State);
        }

        [TestMethod]
        public void Reset_ClearsPendingCachePauseHandoff()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, new PlaybackStreamSignals(100, false, false, true, false, false));

            watchdog.Reset();

            var healthy = watchdog.Observe(T0.AddMilliseconds(500), Frozen(100));
            Assert.AreEqual(PlaybackStallState.Healthy, healthy.State);
            Assert.AreEqual(PlaybackStallState.Healthy, watchdog.State);
        }

        [TestMethod]
        public void UserPauseEofAndIdle_AreNeverTreatedAsStalls()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, Frozen());
            Assert.AreEqual(PlaybackStallState.Unresponsive, watchdog.Observe(T0.AddSeconds(11), Frozen()).State);

            var paused = new PlaybackStreamSignals(100, UserPaused: true, EofReached: false, PausedForCache: false, CoreIdle: false, IdleActive: false);
            var observation = watchdog.Observe(T0.AddSeconds(12), paused);
            Assert.AreEqual(PlaybackStallState.Healthy, observation.State);

            watchdog.Observe(T0.AddSeconds(13), Frozen());
            Assert.AreEqual(PlaybackStallState.Unresponsive, watchdog.Observe(T0.AddSeconds(23.5), Frozen()).State);

            var eof = new PlaybackStreamSignals(100, false, EofReached: true, false, false, false);
            Assert.AreEqual(PlaybackStallState.Healthy, watchdog.Observe(T0.AddSeconds(24), eof).State);

            watchdog.Observe(T0.AddSeconds(25), Frozen());
            Assert.AreEqual(PlaybackStallState.Unresponsive, watchdog.Observe(T0.AddSeconds(35.5), Frozen()).State);

            var idle = new PlaybackStreamSignals(100, false, false, false, false, IdleActive: true);
            Assert.AreEqual(PlaybackStallState.Healthy, watchdog.Observe(T0.AddSeconds(36), idle).State);
        }

        [TestMethod]
        public void Reset_ClearsStateAndAnchor()
        {
            var watchdog = new PlaybackStallWatchdog();
            watchdog.Observe(T0, Frozen());
            watchdog.Observe(T0.AddSeconds(11), Frozen());
            Assert.AreEqual(PlaybackStallState.Unresponsive, watchdog.State);

            watchdog.Reset();
            Assert.AreEqual(PlaybackStallState.Healthy, watchdog.State);
            Assert.AreEqual(0, watchdog.StalledSeconds);
            Assert.AreEqual(PlaybackStallState.Healthy, watchdog.Observe(T0.AddSeconds(21), Frozen()).State);
        }

        [TestMethod]
        public void Capture_ReadsMpvStallSignalsFromTheEngine()
        {
            var engine = new FakePlayerEngine();
            engine.Properties["paused-for-cache"] = true;
            engine.Properties["core-idle"] = true;
            engine.Properties["idle-active"] = true;

            var signals = PlaybackStallWatchdog.Capture(engine, 12.5, userPaused: false);

            Assert.AreEqual(12.5, signals.TimePos);
            Assert.IsTrue(signals.PausedForCache);
            Assert.IsTrue(signals.CoreIdle);
            Assert.IsTrue(signals.IdleActive);
            Assert.IsFalse(signals.UserPaused);
            Assert.IsFalse(signals.EofReached);
        }

        [TestMethod]
        public void Capture_WithoutEngine_IsHealthyIdle()
        {
            var signals = PlaybackStallWatchdog.Capture(null, null, userPaused: false);
            Assert.IsTrue(signals.IdleActive);
            var observation = new PlaybackStallWatchdog().Observe(T0, signals);
            Assert.AreEqual(PlaybackStallState.Healthy, observation.State);
        }

        [TestMethod]
        public void SlowSourceWithIncomingBytes_StaysBufferingAndNeverProbes()
        {
            var watchdog = new PlaybackStallWatchdog();
            PlaybackStreamSignals Slow(double pos = 100) =>
                new PlaybackStreamSignals(pos, false, false, false, false, false, 35, 512 * 1024, 2.4);

            watchdog.Observe(T0, Slow());
            var later = watchdog.Observe(T0.AddSeconds(12), Slow());

            Assert.AreEqual(PlaybackStallState.Buffering, later.State);
            Assert.IsFalse(later.ShouldProbe);
            Assert.IsTrue(later.DataFlowing);
            Assert.AreEqual(35, later.BufferingPercent);
            Assert.AreEqual(512d * 1024, later.InputRateBytesPerSec);
            Assert.AreEqual(2.4, later.CacheDurationSeconds);

            var evenLater = watchdog.Observe(T0.AddSeconds(30), Slow());
            Assert.AreEqual(PlaybackStallState.Buffering, evenLater.State,
                "a source that keeps delivering bytes must never be called unresponsive");
            Assert.IsFalse(evenLater.ShouldProbe);
        }

        [TestMethod]
        public void StartupWithoutFirstFrame_StaysBufferingDuringStartupGrace()
        {
            var watchdog = new PlaybackStallWatchdog();
            Assert.AreEqual(PlaybackStallState.Healthy, watchdog.Observe(T0, Frozen(0)).State);

            var buffering = watchdog.Observe(T0.AddSeconds(11), Frozen(0));
            Assert.AreEqual(PlaybackStallState.Buffering, buffering.State,
                "no frame decoded yet: startup grace suppresses probing");
            Assert.IsFalse(buffering.ShouldProbe);

            var unresponsive = watchdog.Observe(T0.AddSeconds(PlaybackStallWatchdog.StartupGraceSeconds + 0.5), Frozen(0));
            Assert.AreEqual(PlaybackStallState.Unresponsive, unresponsive.State);
            Assert.IsTrue(unresponsive.ShouldProbe);
        }

        [TestMethod]
        public void DataStopsAfterPlaying_EscalatesOnlyAfterNoDataWindow()
        {
            var watchdog = new PlaybackStallWatchdog();
            PlaybackStreamSignals Flow(double pos) =>
                new PlaybackStreamSignals(pos, false, false, false, false, false, 80, 1_000_000, 5);

            watchdog.Observe(T0, Flow(100));
            watchdog.Observe(T0.AddSeconds(1), Flow(100.5)); // a frame decoded, stream now frozen

            // Network still delivers: buffering only.
            var flowing = watchdog.Observe(T0.AddSeconds(12), Flow(100.5));
            Assert.AreEqual(PlaybackStallState.Buffering, flowing.State);

            // Bytes stop after T0+12; escalation waits for the full no-data window.
            var stillBuffering = watchdog.Observe(T0.AddSeconds(21.5), Frozen(100.5));
            Assert.AreEqual(PlaybackStallState.Buffering, stillBuffering.State);
            Assert.IsFalse(stillBuffering.ShouldProbe);

            var unresponsive = watchdog.Observe(T0.AddSeconds(22.5), Frozen(100.5));
            Assert.AreEqual(PlaybackStallState.Unresponsive, unresponsive.State);
            Assert.IsTrue(unresponsive.ShouldProbe);
        }

        [TestMethod]
        public void Capture_ReadsBufferingProgressAndTransferRate()
        {
            var engine = new FakePlayerEngine();
            engine.Properties["paused-for-cache"] = true;
            engine.Properties["cache-buffering-state"] = 62.5d;
            engine.Properties["raw-input-rate"] = 1048576d;
            engine.Properties["demuxer-cache-time"] = 3.5d;

            var signals = PlaybackStallWatchdog.Capture(engine, 10, userPaused: false);

            Assert.AreEqual(62.5, signals.BufferingPercent);
            Assert.AreEqual(1048576d, signals.InputRateBytesPerSec);
            Assert.AreEqual(3.5, signals.CacheDurationSeconds);
        }

        [TestMethod]
        public void FormatTransferRate_ScalesByUnit()
        {
            Assert.AreEqual("512 KB/s", MainShellViewModel.FormatTransferRate(512 * 1024));
            Assert.AreEqual("1.5 MB/s", MainShellViewModel.FormatTransferRate(1572864));
            Assert.AreEqual("900 B/s", MainShellViewModel.FormatTransferRate(900));
            Assert.AreEqual("0 B/s", MainShellViewModel.FormatTransferRate(double.NaN));
        }
    }

    [TestClass]
    public class PlaybackMediaDetailsTests
    {
        [TestMethod]
        public void CaptureAndFormat_ReportsVideoAudioContainerAndBitrates()
        {
            var engine = new FakePlayerEngine();
            engine.Properties["video-codec"] = "h264";
            engine.Properties["width"] = 1920d;
            engine.Properties["height"] = 1080d;
            engine.Properties["estimated-vf-fps"] = 25d;
            engine.Properties["video-bitrate"] = 4500000d;
            engine.Properties["audio-codec"] = "aac";
            engine.Properties["audio-params/channel-count"] = 2L;
            engine.Properties["audio-samplerate"] = 48000L;
            engine.Properties["audio-bitrate"] = 128000d;
            engine.Properties["file-format"] = "HLS";
            engine.Properties["file-size"] = 12345678d;

            var snapshot = PlaybackMediaDetails.Capture(engine, 3600d);

            Assert.IsTrue(snapshot.HasVideo);
            Assert.IsTrue(snapshot.HasAudio);
            Assert.AreEqual("h264", snapshot.VideoCodec);
            Assert.AreEqual(1920, snapshot.Width);
            Assert.AreEqual(1080, snapshot.Height);
            Assert.AreEqual(25d, snapshot.Fps);
            Assert.AreEqual(4500d, snapshot.VideoBitrateKbps);
            Assert.AreEqual("aac", snapshot.AudioCodec);
            Assert.AreEqual(2, snapshot.AudioChannels);
            Assert.AreEqual(48000, snapshot.AudioSampleRate);
            Assert.AreEqual(128d, snapshot.AudioBitrateKbps);
            Assert.AreEqual("HLS", snapshot.Container);
            Assert.AreEqual(3600d, snapshot.DurationSeconds);
            Assert.AreEqual(12345678d, snapshot.FileSizeBytes);

            var summary = PlaybackMediaDetails.FormatSummary(snapshot);
            Assert.AreEqual(
                "video=h264 1920x1080@25fps 4500kbps | audio=aac 2ch 48000Hz 128kbps | container=HLS | duration=01:00:00(3600s) | size=11.77MiB",
                summary);
        }

        [TestMethod]
        public void Capture_FallsBackToContainerFpsAndAudioOnlyStreams()
        {
            var engine = new FakePlayerEngine();
            engine.Properties["audio-codec"] = "mp3";
            engine.Properties["container-fps"] = 30d;
            engine.Properties["width"] = 1280d;
            engine.Properties["height"] = 720d;

            var snapshot = PlaybackMediaDetails.Capture(engine, null);
            Assert.AreEqual(30d, snapshot.Fps);
            Assert.IsNull(snapshot.AudioChannels);

            var summary = PlaybackMediaDetails.FormatSummary(snapshot);
            Assert.AreEqual("video=unknown 1280x720@30fps | audio=mp3 | container=n/a | duration=n/a", summary);
        }

        [TestMethod]
        public void FormatSummary_WithoutDetails_IsExplicitAboutMissingValues()
        {
            var snapshot = PlaybackMediaDetails.Capture(null, null);
            Assert.IsFalse(snapshot.HasAnyDetails);
            Assert.AreEqual("video=n/a | audio=n/a | container=n/a | duration=n/a", PlaybackMediaDetails.FormatSummary(snapshot));
        }

        [TestMethod]
        public void Capture_IgnoresNonPositiveBitratesAndInvalidNumbers()
        {
            var engine = new FakePlayerEngine();
            engine.Properties["video-bitrate"] = 0d;
            engine.Properties["audio-bitrate"] = -5d;
            engine.Properties["width"] = double.NaN;
            engine.Properties["height"] = 1080d;

            var snapshot = PlaybackMediaDetails.Capture(engine, -1d);
            Assert.IsNull(snapshot.VideoBitrateKbps);
            Assert.IsNull(snapshot.AudioBitrateKbps);
            Assert.AreEqual(0, snapshot.Width);
            Assert.AreEqual(1080, snapshot.Height);
            Assert.IsFalse(snapshot.DurationSeconds.HasValue && snapshot.DurationSeconds.Value > 0);
        }
    }

    [TestClass]
    public class UpstreamReachabilityProbeTests
    {
        [DataTestMethod]
        [DataRow("http://example.com/a.m3u8?token=secret", "example.com", 80, "http")]
        [DataRow("https://example.com/x", "example.com", 443, "https")]
        [DataRow("https://example.com:8443/x", "example.com", 8443, "https")]
        [DataRow("rtsp://user:pass@10.0.0.1/live", "10.0.0.1", 554, "rtsp")]
        public void TryGetEndpoint_ExtractsHostPortAndScheme(string url, string host, int port, string scheme)
        {
            Assert.IsTrue(UpstreamReachabilityProbe.TryGetEndpoint(url, out var h, out var p, out var s));
            Assert.AreEqual(host, h);
            Assert.AreEqual(port, p);
            Assert.AreEqual(scheme, s);
        }

        [TestMethod]
        public void Endpoint_NeverContainsCredentials()
        {
            var result = new UpstreamProbeResult(UpstreamProbeOutcome.Offline, "10.0.0.1", 554, "refused");
            Assert.AreEqual("10.0.0.1:554", result.Endpoint);
            Assert.IsTrue(result.IsOffline);
            Assert.IsFalse(result.IsReachable);
            Assert.IsFalse(result.Endpoint.Contains("pass"));
        }

        [TestMethod]
        public async Task ProbeAsync_UdpIsInconclusiveNotOffline()
        {
            var result = await UpstreamReachabilityProbe.ProbeAsync("udp://239.255.0.1:1234", TimeSpan.FromMilliseconds(200));
            Assert.AreEqual(UpstreamProbeOutcome.Inconclusive, result.Outcome);
            Assert.AreEqual("scheme-udp", result.Detail);
        }

        [TestMethod]
        public async Task ProbeAsync_InvalidUrlIsInconclusive()
        {
            var result = await UpstreamReachabilityProbe.ProbeAsync("not a url", TimeSpan.FromMilliseconds(200));
            Assert.AreEqual(UpstreamProbeOutcome.Inconclusive, result.Outcome);
            Assert.AreEqual("invalid-url", result.Detail);
            Assert.AreEqual("", result.Endpoint);
        }

        [TestMethod]
        public async Task ProbeAsync_ListeningEndpointIsReachable()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accept = Task.Run(async () =>
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    await Task.Delay(50).ConfigureAwait(false);
                }
                catch { }
            });
            try
            {
                var result = await UpstreamReachabilityProbe.ProbeAsync($"http://127.0.0.1:{port}/live.m3u8", TimeSpan.FromSeconds(3));
                Assert.AreEqual(UpstreamProbeOutcome.Reachable, result.Outcome, result.Detail);
                Assert.AreEqual("127.0.0.1", result.Host);
                Assert.AreEqual(port, result.Port);
                Assert.AreEqual($"127.0.0.1:{port}", result.Endpoint);
            }
            finally
            {
                listener.Stop();
                await accept;
            }
        }

        [TestMethod]
        public async Task ProbeAsync_ClosedLoopbackPortIsOffline()
        {
            var temp = new TcpListener(IPAddress.Loopback, 0);
            temp.Start();
            var port = ((IPEndPoint)temp.LocalEndpoint).Port;
            temp.Stop();

            var result = await UpstreamReachabilityProbe.ProbeAsync($"http://127.0.0.1:{port}/live.m3u8", TimeSpan.FromMilliseconds(800));
            Assert.AreEqual(UpstreamProbeOutcome.Offline, result.Outcome, result.Detail);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Detail));
            Assert.AreEqual("127.0.0.1", result.Host);
            Assert.AreEqual(port, result.Port);
        }
    }

    [TestClass]
    public class PlaybackNoticeShellTests
    {
        static readonly DateTime T0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        static MainShellViewModel MakeShell(FakePlayerEngine engine)
        {
            var shell = new MainShellViewModel();
            shell.InjectServices(new EpgService(), engine, null!);
            shell.CurrentChannel = new Channel { Id = "cctv1", TvgId = "cctv1", Name = "CCTV1" };
            shell.CurrentUrl = "http://upstream.test/live.m3u8";
            shell.PlaybackMode = PlaybackMode.Live;
            return shell;
        }

        [TestMethod]
        public void FrozenLiveStream_EntersReconnectWaitAndRecoversOnReload()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            var requests = new List<PlaybackStallProbeRequest>();
            shell.PlaybackStallProbeRequested += r => requests.Add(r);

            shell.ObservePlaybackHealth(100, T0);
            Assert.IsFalse(shell.PlaybackNoticeVisible);
            Assert.AreEqual(PlaybackNoticeKind.None, shell.PlaybackNoticeKind);

            shell.ObservePlaybackHealth(100, T0.AddSeconds(1.0));
            Assert.IsFalse(shell.PlaybackNoticeVisible, "no notice during the grace period");

            shell.ObservePlaybackHealth(100, T0.AddSeconds(2.0));
            Assert.IsTrue(shell.PlaybackNoticeVisible);
            Assert.AreEqual(PlaybackNoticeKind.Buffering, shell.PlaybackNoticeKind);
            Assert.IsFalse(string.IsNullOrWhiteSpace(shell.PlaybackNoticeTitle));
            Assert.IsFalse(string.IsNullOrWhiteSpace(shell.PlaybackNoticeMessage));
            Assert.AreEqual(0, requests.Count, "no probe while merely buffering");
            Assert.IsTrue(shell.RetryPlaybackCommand.CanExecute(null));

            // Still frozen past the no-data window: live playback keeps the channel and enters the
            // bounded reconnect wait instead of showing a dead-end notice.
            shell.ObservePlaybackHealth(100, T0.AddSeconds(11.0));
            Assert.AreEqual(PlaybackNoticeKind.Reconnecting, shell.PlaybackNoticeKind);
            Assert.IsTrue(shell.PlaybackNoticeVisible);
            Assert.AreEqual(1, requests.Count);
            Assert.AreEqual("http://upstream.test/live.m3u8", requests[0].Url);
            Assert.AreEqual("CCTV1", requests[0].ChannelName);
            Assert.AreEqual("Live", requests[0].PlaybackModeName);
            Assert.IsFalse(string.IsNullOrWhiteSpace(shell.PlaybackNoticeMessage));

            // The probe found the host unreachable: the wait continues, the channel is kept.
            shell.ReportUpstreamProbeResult(requests[0].Generation,
                new UpstreamProbeResult(UpstreamProbeOutcome.Offline, "upstream.test", 80, "ConnectionRefused"));
            Assert.AreEqual(PlaybackNoticeKind.Reconnecting, shell.PlaybackNoticeKind);
            Assert.IsTrue(shell.PlaybackNoticeVisible);
            Assert.AreSame(shell.CurrentChannel, shell.CurrentChannel);
            Assert.AreEqual("http://upstream.test/live.m3u8", shell.CurrentUrl);

            // A stale probe result from an older generation is ignored.
            shell.ReportUpstreamProbeResult(requests[0].Generation - 1,
                new UpstreamProbeResult(UpstreamProbeOutcome.Reachable, "upstream.test", 80, "tcp-connected"));

            // First quick retry reloads the same channel URL; once the new stream plays, the notice clears.
            shell.ObservePlaybackHealth(100, T0.AddSeconds(12.0));
            Assert.AreEqual(1, engine.Loads.Count, "the first reconnect attempt reloads the original URL");
            Assert.AreEqual("http://upstream.test/live.m3u8", engine.Loads[0].Url);
            engine.TimePos = 0;
            engine.EofReached = false;
            shell.ObservePlaybackHealth(0, T0.AddSeconds(12.6));
            Assert.AreEqual(PlaybackNoticeKind.Reconnecting, shell.PlaybackNoticeKind,
                "a reload that has not produced a playing stream yet stays in reconnect");
            engine.TimePos = 1.2;
            shell.ObservePlaybackHealth(1.2, T0.AddSeconds(13.0));
            Assert.IsFalse(shell.PlaybackNoticeVisible);
            Assert.AreEqual(PlaybackNoticeKind.None, shell.PlaybackNoticeKind);
        }

        [TestMethod]
        public void ReachableProbe_ExplainsSourceIsSilent()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.PlaybackMode = PlaybackMode.Vod;
            var requests = new List<PlaybackStallProbeRequest>();
            shell.PlaybackStallProbeRequested += r => requests.Add(r);

            shell.ObservePlaybackHealth(50, T0);
            shell.ObservePlaybackHealth(50, T0.AddSeconds(11.0));
            Assert.AreEqual(1, requests.Count);

            shell.ReportUpstreamProbeResult(requests[0].Generation,
                new UpstreamProbeResult(UpstreamProbeOutcome.Reachable, "upstream.test", 80, "tcp-connected"));
            Assert.AreEqual(PlaybackNoticeKind.SourceSilent, shell.PlaybackNoticeKind);
            StringAssert.Contains(shell.PlaybackNoticeMessage, "upstream.test:80");

            // Recovery clears the source notice as well.
            shell.ObservePlaybackHealth(51, T0.AddSeconds(12.0));
            Assert.IsFalse(shell.PlaybackNoticeVisible);
        }

        [TestMethod]
        public void InconclusiveProbeResult_ShowsGenericInterruption()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.PlaybackMode = PlaybackMode.Vod;
            var requests = new List<PlaybackStallProbeRequest>();
            shell.PlaybackStallProbeRequested += r => requests.Add(r);

            shell.ObservePlaybackHealth(50, T0);
            shell.ObservePlaybackHealth(50, T0.AddSeconds(11.0));
            shell.ReportUpstreamProbeResult(requests[0].Generation,
                new UpstreamProbeResult(UpstreamProbeOutcome.Inconclusive, "upstream.test", 80, "weird"));

            Assert.AreEqual(PlaybackNoticeKind.ProbeInconclusive, shell.PlaybackNoticeKind);
            Assert.IsTrue(shell.PlaybackNoticeVisible);
            Assert.IsFalse(string.IsNullOrWhiteSpace(shell.PlaybackNoticeMessage));
        }

        [TestMethod]
        public void NoProbeRunner_FallsBackToInconclusiveNotice()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.PlaybackMode = PlaybackMode.Vod;

            shell.ObservePlaybackHealth(50, T0);
            shell.ObservePlaybackHealth(50, T0.AddSeconds(11.0));

            Assert.AreEqual(PlaybackNoticeKind.ProbeInconclusive, shell.PlaybackNoticeKind);
            Assert.IsTrue(shell.PlaybackNoticeVisible);
        }

        [TestMethod]
        public void PausedOrSeekingStream_DoesNotShowNotice()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.PlaybackMode = PlaybackMode.Vod;

            shell.IsPaused = true;
            shell.ObservePlaybackHealth(50, T0);
            shell.ObservePlaybackHealth(50, T0.AddSeconds(10.0));
            Assert.IsFalse(shell.PlaybackNoticeVisible);

            shell.IsPaused = false;
            shell.ObservePlaybackHealth(50, T0.AddSeconds(11.0));
            shell.ObservePlaybackHealth(50, T0.AddSeconds(21.5));
            Assert.AreEqual(PlaybackNoticeKind.ProbeInconclusive, shell.PlaybackNoticeKind);

            // IsSeeking suppresses the watchdog (seeking legitimately freezes time-pos).
            shell.IsSeeking = true;
            shell.ObservePlaybackHealth(50, T0.AddSeconds(22.0));
            Assert.IsFalse(shell.PlaybackNoticeVisible);
        }

        [TestMethod]
        public void RetryReloadsWithVodCacheProfileAndInvalidatesPendingProbe()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.PlaybackMode = PlaybackMode.Vod;
            shell.CurrentUrl = "http://upstream.test/movie.m3u8";
            var requests = new List<PlaybackStallProbeRequest>();
            shell.PlaybackStallProbeRequested += r => requests.Add(r);

            shell.ObservePlaybackHealth(10, T0);
            shell.ObservePlaybackHealth(10, T0.AddSeconds(11.0));
            var pending = requests[0];

            shell.RetryPlaybackCommand.Execute(null);

            Assert.IsFalse(shell.PlaybackNoticeVisible, "retry clears the notice");
            Assert.AreEqual(1, engine.Loads.Count);
            Assert.AreEqual("http://upstream.test/movie.m3u8", engine.Loads[0].Url);
            Assert.AreEqual(PlaybackBufferMode.Vod, engine.Loads[0].Mode, "retry uses the VOD cache profile");

            // The probe answering after the retry must not resurrect the old notice.
            shell.ReportUpstreamProbeResult(pending.Generation,
                new UpstreamProbeResult(UpstreamProbeOutcome.Offline, "upstream.test", 80, "refused"));
            Assert.IsFalse(shell.PlaybackNoticeVisible);
            Assert.AreEqual(PlaybackNoticeKind.None, shell.PlaybackNoticeKind);
        }

        [TestMethod]
        public void Retry_InVod_DelegatesToResumeAwareHostHandler()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.PlaybackMode = PlaybackMode.Vod;
            shell.CurrentUrl = "http://upstream.test/movie.m3u8";
            var calls = 0;
            shell.RetryVodPlaybackRequested += () => { calls++; return true; };

            shell.ObservePlaybackHealth(10, T0);
            shell.ObservePlaybackHealth(10, T0.AddSeconds(11.0));
            Assert.IsTrue(shell.PlaybackNoticeVisible);

            shell.RetryPlaybackCommand.Execute(null);

            Assert.AreEqual(1, calls, "the host reloads through its resume-aware VOD pipeline");
            Assert.AreEqual(0, engine.Loads.Count,
                "the generic raw reload would restart the episode at zero and must not run");
            Assert.IsFalse(shell.PlaybackNoticeVisible);
            Assert.AreEqual(PlaybackNoticeKind.None, shell.PlaybackNoticeKind);
        }

        [TestMethod]
        public void Retry_InVod_FallsBackToRawReloadWhenHostDoesNotHandleIt()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.PlaybackMode = PlaybackMode.Vod;
            shell.CurrentUrl = "http://upstream.test/movie.m3u8";
            shell.RetryVodPlaybackRequested += () => false;

            shell.ObservePlaybackHealth(10, T0);
            shell.ObservePlaybackHealth(10, T0.AddSeconds(11.0));
            shell.RetryPlaybackCommand.Execute(null);

            Assert.AreEqual(1, engine.Loads.Count);
            Assert.AreEqual(PlaybackBufferMode.Vod, engine.Loads[0].Mode);
        }

        [TestMethod]
        public void NewPlaybackGeneration_ClearsNoticeAndResetsWatchdog()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.ObservePlaybackHealth(10, T0);
            shell.ObservePlaybackHealth(10, T0.AddSeconds(11.0));
            Assert.IsTrue(shell.PlaybackNoticeVisible);

            shell.DispatchPlaybackEvent(new StartVodPlayback("http://upstream.test/other.m3u8", "Other", 1));

            Assert.IsFalse(shell.PlaybackNoticeVisible);
            Assert.AreEqual(PlaybackNoticeKind.None, shell.PlaybackNoticeKind);
            Assert.AreEqual(PlaybackBufferMode.Vod, engine.BufferMode);
        }

        [TestMethod]
        public void CachePauseCleared_HidesBufferingBeforePositionMoves()
        {
            var engine = new FakePlayerEngine();
            engine.Properties["paused-for-cache"] = true;
            var shell = MakeShell(engine);

            shell.ObservePlaybackHealth(100, T0);
            Assert.IsTrue(shell.PlaybackNoticeVisible);
            Assert.AreEqual(PlaybackNoticeKind.Buffering, shell.PlaybackNoticeKind);

            // The engine resumes internally first; the next position sample follows on a later tick.
            engine.Properties["paused-for-cache"] = false;
            shell.ObservePlaybackHealth(100, T0.AddMilliseconds(500));

            Assert.IsFalse(shell.PlaybackNoticeVisible, "the notice must track mpv's actual buffering state");
            Assert.AreEqual(PlaybackNoticeKind.None, shell.PlaybackNoticeKind);
        }

        [TestMethod]
        public void SlowBuffering_ShowsProgressSpeedAndNeverReportsUpstreamUnresponsive()
        {
            var engine = new FakePlayerEngine();
            engine.Properties["raw-input-rate"] = 512 * 1024d;
            engine.Properties["cache-buffering-state"] = 42d;
            engine.Properties["demuxer-cache-time"] = 3.2d;
            var shell = MakeShell(engine);
            var requests = new List<PlaybackStallProbeRequest>();
            shell.PlaybackStallProbeRequested += r => requests.Add(r);

            shell.ObservePlaybackHealth(100, T0);
            shell.ObservePlaybackHealth(100, T0.AddSeconds(2));

            Assert.AreEqual(PlaybackNoticeKind.Buffering, shell.PlaybackNoticeKind);
            Assert.AreEqual(42d, shell.PlaybackNoticeProgress, 0.01);
            Assert.IsFalse(shell.PlaybackNoticeProgressIndeterminate, "a real percentage drives the bar");
            StringAssert.Contains(shell.PlaybackNoticeDetail, "42%");
            StringAssert.Contains(shell.PlaybackNoticeDetail, "512 KB/s");
            StringAssert.Contains(shell.PlaybackNoticeDetail, "3.2");
            Assert.IsFalse(shell.PlaybackNoticeMessage.Contains("暂时中断"),
                "slow-but-alive wording must not claim the upstream stopped");

            shell.ObservePlaybackHealth(100, T0.AddSeconds(15));
            Assert.AreEqual(PlaybackNoticeKind.Buffering, shell.PlaybackNoticeKind);
            Assert.AreEqual(0, requests.Count, "bytes are still arriving: no upstream probe");
            Assert.IsTrue(shell.PlaybackNoticeVisible);
        }

        [TestMethod]
        public void FrozenStream_WithoutMetrics_UsesIndeterminateProgress()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);

            shell.ObservePlaybackHealth(100, T0);
            shell.ObservePlaybackHealth(100, T0.AddSeconds(2));

            Assert.AreEqual(PlaybackNoticeKind.Buffering, shell.PlaybackNoticeKind);
            Assert.IsTrue(shell.PlaybackNoticeProgressIndeterminate);
            Assert.AreEqual("", shell.PlaybackNoticeDetail);
        }

        [TestMethod]
        public void VodSwitch_ResetsStaleTimelineAndUsesCalmLoadingWordingDuringInitialStart()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.SeekValue = 112;
            shell.ElapsedTimeText = "01:52";
            shell.DurationText = "01:52";

            shell.DispatchPlaybackEvent(new StartVodPlayback("http://upstream.test/next.ts", "Next", 1));
            Assert.AreEqual(0, shell.SeekValue);
            Assert.AreEqual("00:00", shell.ElapsedTimeText);
            Assert.AreEqual("00:00", shell.DurationText);

            shell.BeginVodBufferingNotice();
            Assert.IsTrue(shell.PlaybackNoticeVisible);
            Assert.AreEqual(PlaybackNoticeKind.Buffering, shell.PlaybackNoticeKind);
            Assert.IsFalse(shell.PlaybackNoticeMessage.Contains("暂时中断"),
                "initial VOD loading page must not claim upstream interruption at t=0");

            // At 2s with no first frame yet, keep the calm loading wording during the 3.5s grace window.
            shell.ObservePlaybackHealth(null, T0);
            shell.ObservePlaybackHealth(null, T0.AddSeconds(2.0));
            Assert.IsFalse(shell.PlaybackNoticeMessage.Contains("暂时中断"));

            // Past 3.5s without bytes flowing, escalate to the buffering warning wording.
            shell.ObservePlaybackHealth(null, T0.AddSeconds(4.0));
            Assert.IsTrue(shell.PlaybackNoticeMessage.Contains("暂时中断"));

            shell.EndVodBufferingNotice();
            Assert.IsFalse(shell.PlaybackNoticeVisible);
        }

        [TestMethod]
        public void VodSourceSilent_UsesVodWordingWithoutChannelOffAir()
        {
            var engine = new FakePlayerEngine();
            var shell = MakeShell(engine);
            shell.PlaybackMode = PlaybackMode.Vod;
            var requests = new List<PlaybackStallProbeRequest>();
            shell.PlaybackStallProbeRequested += r => requests.Add(r);

            shell.ObservePlaybackHealth(50, T0);
            shell.ObservePlaybackHealth(50, T0.AddSeconds(11));
            shell.ReportUpstreamProbeResult(requests[0].Generation,
                new UpstreamProbeResult(UpstreamProbeOutcome.Reachable, "upstream.test", 80, "tcp-connected"));

            Assert.AreEqual(PlaybackNoticeKind.SourceSilent, shell.PlaybackNoticeKind);
            StringAssert.Contains(shell.PlaybackNoticeMessage, "upstream.test:80");
            Assert.IsFalse(shell.PlaybackNoticeMessage.Contains("停播"));
        }

        [TestMethod]
        public void PlaybackNoticeInputPolicy_NeverInterceptsInputAndFailuresRetryFromSurface()
        {
            Assert.IsFalse(PlaybackNoticeInputPolicy.ShowsRetryAction(PlaybackNoticeKind.Buffering));
            Assert.IsFalse(PlaybackNoticeInputPolicy.ShowsRetryAction(PlaybackNoticeKind.None));
            Assert.IsFalse(PlaybackNoticeInputPolicy.ShouldRetryOnSurfaceClick(true, PlaybackNoticeKind.Buffering));
            Assert.IsFalse(PlaybackNoticeInputPolicy.ShouldRetryOnSurfaceClick(false, PlaybackNoticeKind.Unresponsive));

            foreach (var kind in Enum.GetValues(typeof(PlaybackNoticeKind)).Cast<PlaybackNoticeKind>())
            {
                Assert.IsTrue(PlaybackNoticeInputPolicy.IsClickThrough(kind),
                    $"{kind} must never intercept clicks, hold capture or take foreground");
            }

            foreach (var kind in new[]
                     {
                         PlaybackNoticeKind.Unresponsive,
                         PlaybackNoticeKind.UpstreamOffline,
                         PlaybackNoticeKind.SourceSilent,
                         PlaybackNoticeKind.ProbeInconclusive,
                     })
            {
                Assert.IsTrue(PlaybackNoticeInputPolicy.ShowsRetryAction(kind));
                Assert.IsTrue(PlaybackNoticeInputPolicy.ShouldRetryOnSurfaceClick(true, kind),
                    $"{kind} consumes a click reaching the video surface as retry");
            }
        }
    }

    [TestClass]
    public class PlaybackCacheProfileTests
    {
        static PlaybackSettings Defaults() => new PlaybackSettings();

        static string? ValueOf(PlaybackCacheProfile profile, string key)
        {
            foreach (var kv in profile.ToMpvProperties())
            {
                if (kv.Key == key) return kv.Value;
            }
            return null;
        }

        [TestMethod]
        public void LiveProfile_UsesUserLowLatencySettingsAndLeavesProtocolTuningAlone()
        {
            var profile = PlaybackCacheProfiles.For(PlaybackBufferMode.Live, Defaults());

            Assert.IsTrue(profile.Enabled);
            Assert.AreEqual(5, profile.CacheSecs);
            Assert.AreEqual("16MiB", profile.DemuxerMaxBytes);
            Assert.AreEqual("4MiB", profile.DemuxerMaxBackBytes);
            Assert.IsNull(profile.DemuxerReadaheadSecs);
            Assert.IsNull(profile.NetworkTimeoutSec);
            Assert.IsFalse(profile.CachePause);

            Assert.AreEqual("yes", ValueOf(profile, "cache"));
            Assert.AreEqual("5", ValueOf(profile, "cache-secs"));
            Assert.AreEqual("16MiB", ValueOf(profile, "demuxer-max-bytes"));
            Assert.AreEqual("no", ValueOf(profile, "cache-pause"));
            Assert.AreEqual("no", ValueOf(profile, "cache-pause-initial"));
            Assert.IsNull(ValueOf(profile, "demuxer-readahead-secs"), "live readahead stays with protocol setup");
            Assert.IsNull(ValueOf(profile, "network-timeout"), "unset network timeout stays with protocol setup");
            StringAssert.Contains(profile.Describe(), "mode=Live cache=yes cache-secs=5");
            StringAssert.Contains(profile.Describe(), "readahead=proto network-timeout=proto cache-pause=no");
        }

        [TestMethod]
        public void LiveProfile_DisabledCacheOmitsCacheSecsAndUdpOptimizationEnlargesWindow()
        {
            var disabled = Defaults();
            disabled.CacheSecs = 0;
            var off = PlaybackCacheProfiles.For(PlaybackBufferMode.Live, disabled);
            Assert.IsFalse(off.Enabled);
            Assert.AreEqual("no", ValueOf(off, "cache"));
            Assert.IsNull(ValueOf(off, "cache-secs"));
            StringAssert.Contains(off.Describe(), "cache-secs=n/a");

            var udp = Defaults();
            udp.EnableUdpOptimization = true;
            udp.CacheSecs = 3;
            var optimized = PlaybackCacheProfiles.For(PlaybackBufferMode.Live, udp);
            Assert.IsTrue(optimized.Enabled);
            Assert.AreEqual(12, optimized.CacheSecs);
            Assert.AreEqual("256MiB", optimized.DemuxerMaxBackBytes);
        }

        [TestMethod]
        public void ArchiveModes_EnsureGenerousCacheReadAheadTimeoutAndCachePause()
        {
            var replay = PlaybackCacheProfiles.For(PlaybackBufferMode.Replay, Defaults());
            Assert.AreEqual(30, replay.CacheSecs);
            Assert.AreEqual("128MiB", replay.DemuxerMaxBytes);
            Assert.AreEqual("64MiB", replay.DemuxerMaxBackBytes);
            Assert.AreEqual(12d, replay.DemuxerReadaheadSecs);
            Assert.AreEqual(15, replay.NetworkTimeoutSec);
            Assert.IsTrue(replay.CachePause);
            Assert.AreEqual("30", ValueOf(replay, "cache-secs"));
            Assert.AreEqual("12", ValueOf(replay, "demuxer-readahead-secs"));
            Assert.AreEqual("15", ValueOf(replay, "network-timeout"));
            Assert.AreEqual("yes", ValueOf(replay, "cache-pause"));
            Assert.AreEqual("no", ValueOf(replay, "cache-pause-initial"));
            StringAssert.Contains(replay.Describe(), "mode=Replay cache=yes cache-secs=30");

            var timeshift = PlaybackCacheProfiles.For(PlaybackBufferMode.Timeshift, Defaults());
            Assert.AreEqual(60, timeshift.CacheSecs);
            Assert.AreEqual("256MiB", timeshift.DemuxerMaxBytes);
            Assert.AreEqual("128MiB", timeshift.DemuxerMaxBackBytes);
            Assert.AreEqual(30d, timeshift.DemuxerReadaheadSecs);
            Assert.AreEqual(30, timeshift.NetworkTimeoutSec);
            Assert.IsTrue(timeshift.CachePause);
            Assert.AreEqual("60", ValueOf(timeshift, "cache-secs"));

            var vod = PlaybackCacheProfiles.For(PlaybackBufferMode.Vod, Defaults());
            Assert.AreEqual(120, vod.CacheSecs);
            Assert.AreEqual("160MiB", vod.DemuxerMaxBytes);
            Assert.AreEqual("32MiB", vod.DemuxerMaxBackBytes);
            Assert.AreEqual(20d, vod.DemuxerReadaheadSecs);
            Assert.AreEqual(30, vod.NetworkTimeoutSec);
            Assert.IsTrue(vod.CachePause);
            Assert.IsTrue(vod.CachePauseInitial, "VOD waits briefly for a small initial cache");
            Assert.AreEqual(1.5, vod.CachePauseWaitSecs);
            Assert.AreEqual("120", ValueOf(vod, "cache-secs"));
            Assert.AreEqual("yes", ValueOf(vod, "cache-pause-initial"));
            Assert.AreEqual("1.5", ValueOf(vod, "cache-pause-wait"));

            var high = PlaybackCacheProfiles.For(PlaybackBufferMode.Vod, Defaults(), false, PlaybackPhase.Playing, VodBufferTier.High);
            Assert.AreEqual("256MiB", high.DemuxerMaxBytes);
            Assert.AreEqual("64MiB", high.DemuxerMaxBackBytes);
            Assert.AreEqual(30d, high.DemuxerReadaheadSecs);
            Assert.IsTrue(high.CachePauseInitial);
        }

        [TestMethod]
        public void UserLargerCacheAndTimeout_WinOverMinimums()
        {
            var settings = Defaults();
            settings.CacheSecs = 300;
            settings.MpvNetworkTimeoutSec = 45;
            settings.DemuxerMaxBytesMiB = 64;

            var vod = PlaybackCacheProfiles.For(PlaybackBufferMode.Vod, settings);
            Assert.AreEqual(300, vod.CacheSecs);
            Assert.AreEqual(45, vod.NetworkTimeoutSec);
            Assert.AreEqual("160MiB", vod.DemuxerMaxBytes, "archive budget stays at its own minimum");

            var live = PlaybackCacheProfiles.For(PlaybackBufferMode.Live, settings);
            Assert.AreEqual(300, live.CacheSecs);
            Assert.AreEqual("64MiB", live.DemuxerMaxBytes);
            Assert.AreEqual(45, live.NetworkTimeoutSec);
        }

        [TestMethod]
        public void RecordingPlayer_BuffersDeeplyWithoutPausingOnCacheUnderrun()
        {
            var profile = PlaybackCacheProfiles.For(PlaybackBufferMode.Live, Defaults(), isRecordingPlayer: true);

            Assert.AreEqual(60, profile.CacheSecs);
            Assert.AreEqual("512MiB", profile.DemuxerMaxBytes);
            Assert.AreEqual("256MiB", profile.DemuxerMaxBackBytes);
            Assert.AreEqual(60d, profile.DemuxerReadaheadSecs);
            Assert.IsFalse(profile.CachePause);
            Assert.IsNull(profile.NetworkTimeoutSec);
            Assert.AreEqual("no", ValueOf(profile, "cache-pause"));
        }

        [TestMethod]
        public void PlaybackModeNames_MapToTheRightBufferFamily()
        {
            Assert.AreEqual(PlaybackBufferMode.Replay, PlaybackCacheProfiles.ForPlaybackModeName("Replay"));
            Assert.AreEqual(PlaybackBufferMode.Timeshift, PlaybackCacheProfiles.ForPlaybackModeName("Timeshift"));
            Assert.AreEqual(PlaybackBufferMode.Vod, PlaybackCacheProfiles.ForPlaybackModeName("Vod"));
            Assert.AreEqual(PlaybackBufferMode.Vod, PlaybackCacheProfiles.ForPlaybackModeName("RecordingPlayback"));
            Assert.AreEqual(PlaybackBufferMode.Vod, PlaybackCacheProfiles.ForPlaybackModeName("LocalFile"));
            Assert.AreEqual(PlaybackBufferMode.Live, PlaybackCacheProfiles.ForPlaybackModeName("Live"));
            Assert.AreEqual(PlaybackBufferMode.Live, PlaybackCacheProfiles.ForPlaybackModeName("Stopped"));
            Assert.AreEqual(PlaybackBufferMode.Live, PlaybackCacheProfiles.ForPlaybackModeName(null));
            Assert.AreEqual(PlaybackBufferMode.Live, PlaybackCacheProfiles.ForPlaybackModeName("unknown"));
        }
    }
}
