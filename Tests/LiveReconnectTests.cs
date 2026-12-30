using System;
using System.Collections.Generic;
using System.IO;
using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class LiveReconnectControllerTests
    {
        static readonly DateTime T0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        [TestMethod]
        public void WaitSeconds_DefaultAndClampRange()
        {
            var controller = new LiveReconnectController();
            Assert.AreEqual(30, controller.WaitSeconds);

            Assert.AreEqual(5, LiveReconnectController.ClampWaitSeconds(1));
            Assert.AreEqual(5, LiveReconnectController.ClampWaitSeconds(5));
            Assert.AreEqual(45, LiveReconnectController.ClampWaitSeconds(45));
            Assert.AreEqual(120, LiveReconnectController.ClampWaitSeconds(120));
            Assert.AreEqual(120, LiveReconnectController.ClampWaitSeconds(999));
            Assert.AreEqual(30, LiveReconnectController.ClampWaitSeconds(0));

            controller.Start(T0, 1);
            Assert.AreEqual(5, controller.WaitSeconds, "configured wait is clamped into 5-120 seconds");
            Assert.AreEqual(T0.AddSeconds(5), controller.DeadlineUtc);
        }

        [TestMethod]
        public void Tick_SchedulesQuickFirstRetryBackoffAndExhaustsAtDeadline()
        {
            var controller = new LiveReconnectController();
            controller.Start(T0, 10);

            Assert.AreEqual(LiveReconnectPhase.Waiting, controller.Phase);
            Assert.AreEqual(LiveReconnectAction.Probe, controller.Tick(T0), "probe immediately at wait start");
            controller.MarkProbeIssued(T0);

            Assert.AreEqual(LiveReconnectAction.None, controller.Tick(T0.AddSeconds(0.2)));
            Assert.AreEqual(LiveReconnectAction.IssueAttempt, controller.Tick(T0.AddSeconds(0.5)),
                "first retry is quick so a fast backend restart resumes almost at once");

            controller.MarkAttemptIssued(T0.AddSeconds(0.5));
            Assert.AreEqual(LiveReconnectPhase.Attempting, controller.Phase);
            Assert.AreEqual(1, controller.Attempts);

            controller.MarkAttemptFailed(T0.AddSeconds(1.0));
            Assert.AreEqual(LiveReconnectPhase.Waiting, controller.Phase);
            Assert.AreEqual(T0.AddSeconds(2.0), controller.NextRetryUtc, "first backoff is 1s");
            Assert.AreEqual(LiveReconnectAction.IssueAttempt, controller.Tick(T0.AddSeconds(2.0)));

            controller.MarkAttemptIssued(T0.AddSeconds(2.0));
            controller.MarkAttemptFailed(T0.AddSeconds(2.5));
            Assert.AreEqual(T0.AddSeconds(4.5), controller.NextRetryUtc, "second backoff is 2s");

            controller.MarkAttemptIssued(T0.AddSeconds(4.5));
            Assert.AreEqual(LiveReconnectAction.Exhausted, controller.Tick(T0.AddSeconds(10.0)));
            Assert.AreEqual(LiveReconnectPhase.Exhausted, controller.Phase);
            Assert.AreEqual(0, controller.RemainingSeconds(T0.AddSeconds(10.0)));
        }

        [TestMethod]
        public void ReachableProbe_PullsNextRetryForwardButKeepsMinimumGap()
        {
            var controller = new LiveReconnectController();
            controller.Start(T0, 60);

            // Three quick failures grow the backoff to 4s (next retry at 7.8s).
            controller.MarkAttemptIssued(T0.AddSeconds(0.5));
            controller.MarkAttemptFailed(T0.AddSeconds(0.6));
            controller.MarkAttemptIssued(T0.AddSeconds(1.6));
            controller.MarkAttemptFailed(T0.AddSeconds(1.7));
            controller.MarkAttemptIssued(T0.AddSeconds(3.7));
            controller.MarkAttemptFailed(T0.AddSeconds(3.8));
            Assert.AreEqual(T0.AddSeconds(7.8), controller.NextRetryUtc);

            // Backend comes back at 4.2s: the reachable probe pulls the retry to the minimum gap (4.7s).
            controller.RequestImmediateRetry(T0.AddSeconds(4.2));
            Assert.AreEqual(T0.AddSeconds(4.7), controller.NextRetryUtc);
            Assert.AreEqual(LiveReconnectAction.IssueAttempt, controller.Tick(T0.AddSeconds(4.7)));
        }

        [TestMethod]
        public void SettingsForm_ClampsReconnectWaitIntoSupportedRange()
        {
            var settings = new PlaybackSettings();
            Assert.AreEqual(30, settings.LiveReconnectWaitSec);

            var vm = new SettingsPlaybackViewModel();
            var form = vm.BuildFormState(settings);
            Assert.AreEqual("30", form.LiveReconnectWait);

            vm.UpdateSettings(settings, form with { LiveReconnectWait = "3" });
            Assert.AreEqual(5, settings.LiveReconnectWaitSec);

            vm.UpdateSettings(settings, form with { LiveReconnectWait = "999" });
            Assert.AreEqual(120, settings.LiveReconnectWaitSec);

            vm.UpdateSettings(settings, form with { LiveReconnectWait = "not-a-number" });
            Assert.AreEqual(120, settings.LiveReconnectWaitSec, "invalid input keeps the last valid value");

            vm.UpdateSettings(settings, form with { LiveReconnectWait = "45" });
            Assert.AreEqual(45, settings.LiveReconnectWaitSec);
            Assert.AreEqual("45", vm.BuildFormState(settings).LiveReconnectWait);
        }
    }

    [TestClass]
    public class LiveReconnectShellTests
    {
        static readonly DateTime T0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        const string LiveUrl = "http://upstream.test/live.m3u8";

        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-reconnect-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static (MainShellViewModel Shell, Channel Channel) MakeLiveShell(FakePlayerEngine engine, UserDataStore store)
        {
            var source = new Source { Id = "src-1", Name = "line", Url = LiveUrl };
            var channel = new Channel { Id = "cctv1", TvgId = "cctv1", Name = "CCTV1", Tag = source };
            channel.Sources.Add(source);
            var shell = new MainShellViewModel();
            shell.InjectServices(new EpgService(), engine, store);
            shell.CurrentChannel = channel;
            shell.CurrentUrl = LiveUrl;
            shell.PlaybackMode = PlaybackMode.Live;
            return (shell, channel);
        }

        static T WithSettings<T>(int waitSeconds, Func<T> body)
        {
            var original = AppSettings.Current;
            try
            {
                AppSettings.Current = new PlaybackSettings { LiveReconnectWaitSec = waitSeconds };
                return body();
            }
            finally
            {
                AppSettings.Current = original;
            }
        }

        [TestMethod]
        public void LiveEof_KeepsChannelWaitsAndResumesSameUrl()
        {
            WithSettings(30, () =>
            {
                var dir = NewDir();
                try
                {
                    var engine = new FakePlayerEngine { EofReached = true, TimePos = 100 };
                    var (shell, channel) = MakeLiveShell(engine, new UserDataStore(dir));
                    var requests = new List<PlaybackStallProbeRequest>();
                    shell.PlaybackStallProbeRequested += r => requests.Add(r);

                    shell.ObservePlaybackHealth(100, T0);

                    Assert.AreEqual(PlaybackNoticeKind.Reconnecting, shell.PlaybackNoticeKind);
                    Assert.IsTrue(shell.PlaybackNoticeVisible);
                    Assert.AreSame(channel, shell.CurrentChannel, "the current channel is kept while waiting");
                    Assert.AreEqual(LiveUrl, shell.CurrentUrl);
                    Assert.AreEqual(0, engine.Loads.Count, "no reload before the quick first retry delay");
                    Assert.AreEqual(1, requests.Count, "a probe starts immediately to detect a fast backend recovery");

                    // 0.5s later the first quick retry reloads the original channel URL.
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(0.5));
                    Assert.AreEqual(1, engine.Loads.Count);
                    Assert.AreEqual(LiveUrl, engine.Loads[0].Url);
                    Assert.AreSame(channel, shell.CurrentChannel);
                    Assert.AreEqual(PlaybackNoticeKind.Reconnecting, shell.PlaybackNoticeKind);

                    // The freshly loaded stream plays: the notice clears and the wait state ends.
                    engine.EofReached = false;
                    engine.TimePos = 0;
                    shell.ObservePlaybackHealth(0, T0.AddSeconds(0.7));
                    Assert.AreEqual(PlaybackNoticeKind.Reconnecting, shell.PlaybackNoticeKind,
                        "connected but no playing frame yet is not recovery");
                    engine.TimePos = 1.5;
                    shell.ObservePlaybackHealth(1.5, T0.AddSeconds(1.0));
                    Assert.IsFalse(shell.PlaybackNoticeVisible);
                    Assert.AreEqual(PlaybackNoticeKind.None, shell.PlaybackNoticeKind);
                    Assert.AreEqual(LiveReconnectPhase.Idle, shell.LiveReconnect.Phase);
                    Assert.AreEqual(1, engine.Loads.Count, "recovery stops further retries");
                    return 0;
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });
        }

        [TestMethod]
        public void FastRecovery_ReachableProbeReloadsBeforeBackoffSlot()
        {
            WithSettings(60, () =>
            {
                var dir = NewDir();
                try
                {
                    var engine = new FakePlayerEngine { EofReached = true, TimePos = 100 };
                    var (shell, channel) = MakeLiveShell(engine, new UserDataStore(dir));
                    var requests = new List<PlaybackStallProbeRequest>();
                    shell.PlaybackStallProbeRequested += r => requests.Add(r);

                    // EOF at T0 -> wait starts, probe #1.
                    shell.ObservePlaybackHealth(100, T0);

                    // Attempt 1 at 0.5s fails immediately (stream still EOF).
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(0.5));
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(0.6));
                    // Attempt 2 at 1.6s fails -> backoff 2s -> next retry at 3.7s.
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(1.6));
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(1.7));
                    // Attempt 3 at 3.7s fails -> backoff 4s -> next retry at 7.8s.
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(3.7));
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(3.8));
                    var loadsBeforeProbe = engine.Loads.Count;
                    Assert.AreEqual(3, loadsBeforeProbe);
                    Assert.AreEqual(T0.AddSeconds(7.8), shell.LiveReconnect.NextRetryUtc);

                    // Backend is reachable again: the probe result pulls the retry to the min gap (4.8s).
                    shell.ReportUpstreamProbeResult(shell.PlaybackGenerationForTests,
                        new UpstreamProbeResult(UpstreamProbeOutcome.Reachable, "upstream.test", 80, "tcp-connected"));
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(4.3));
                    Assert.AreEqual(loadsBeforeProbe, engine.Loads.Count, "still respects the 1s minimum gap");
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(4.8));
                    Assert.AreEqual(loadsBeforeProbe + 1, engine.Loads.Count,
                        "a reachable probe reloads well before the 7.8s backoff slot");
                    Assert.AreEqual(LiveUrl, engine.Loads[^1].Url);
                    Assert.AreSame(channel, shell.CurrentChannel);

                    engine.EofReached = false;
                    engine.TimePos = 0;
                    shell.ObservePlaybackHealth(0, T0.AddSeconds(5.0));
                    engine.TimePos = 2.0;
                    shell.ObservePlaybackHealth(2.0, T0.AddSeconds(5.3));
                    Assert.IsFalse(shell.PlaybackNoticeVisible);
                    Assert.AreEqual(LiveReconnectPhase.Idle, shell.LiveReconnect.Phase);
                    return 0;
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });
        }

        [TestMethod]
        public void Unrecoverable_ExhaustsWaitKeepsChannelAndOffersManualRetry()
        {
            WithSettings(5, () =>
            {
                var dir = NewDir();
                try
                {
                    var engine = new FakePlayerEngine { EofReached = true, TimePos = 100 };
                    var (shell, channel) = MakeLiveShell(engine, new UserDataStore(dir));
                    shell.ObservePlaybackHealth(100, T0);

                    // Every reload immediately ends in EOF again; advance through the 5s wait budget.
                    for (var step = 1; step <= 20; step++)
                    {
                        var now = T0.AddMilliseconds(step * 500);
                        if (shell.LiveReconnect.Phase == LiveReconnectPhase.Attempting)
                        {
                            // Simulate the reloaded stream also reaching EOF.
                            engine.EofReached = true;
                            engine.TimePos = 0;
                        }
                        shell.ObservePlaybackHealth(100, now);
                    }

                    Assert.AreEqual(LiveReconnectPhase.Exhausted, shell.LiveReconnect.Phase);
                    Assert.AreEqual(PlaybackNoticeKind.ReconnectExhausted, shell.PlaybackNoticeKind);
                    Assert.IsTrue(shell.PlaybackNoticeVisible);
                    Assert.AreSame(channel, shell.CurrentChannel, "the channel is kept even when recovery fails");
                    Assert.AreEqual(LiveUrl, shell.CurrentUrl);
                    Assert.IsTrue(PlaybackNoticeInputPolicy.ShowsRetryAction(PlaybackNoticeKind.ReconnectExhausted));

                    var loadsAtExhaustion = engine.Loads.Count;
                    Assert.IsTrue(loadsAtExhaustion >= 1, "the wait tried to reload the original channel");
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(15));
                    shell.ObservePlaybackHealth(100, T0.AddSeconds(20));
                    Assert.AreEqual(loadsAtExhaustion, engine.Loads.Count, "automatic retries stop after the wait expires");
                    Assert.AreEqual(PlaybackNoticeKind.ReconnectExhausted, shell.PlaybackNoticeKind);

                    // Manual retry starts a fresh session and reloads the same channel.
                    shell.RetryPlaybackCommand.Execute(null);
                    Assert.AreEqual(loadsAtExhaustion + 1, engine.Loads.Count);
                    Assert.AreEqual(LiveUrl, engine.Loads[^1].Url);
                    Assert.AreSame(channel, shell.CurrentChannel);
                    Assert.IsFalse(shell.PlaybackNoticeVisible);
                    return 0;
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });
        }

        [TestMethod]
        public void PrefetchedNeighborAdvance_StopsNeighborAndReconnectsOriginalChannel()
        {
            WithSettings(30, () =>
            {
                var dir = NewDir();
                try
                {
                    // mpv auto-advanced into the prefetched neighbour channel after the backend dropped.
                    var engine = new FakePlayerEngine { PlayingPrefetchedNeighbor = true, TimePos = 100 };
                    var (shell, channel) = MakeLiveShell(engine, new UserDataStore(dir));
                    shell.PlaybackStallProbeRequested += _ => { };

                    shell.ObservePlaybackHealth(100, T0);

                    Assert.AreEqual(1, engine.StopCount, "the neighbour channel must be stopped immediately");
                    Assert.AreEqual(PlaybackNoticeKind.Reconnecting, shell.PlaybackNoticeKind);
                    Assert.AreSame(channel, shell.CurrentChannel, "the original channel stays current");
                    Assert.AreEqual(LiveUrl, shell.CurrentUrl);
                    Assert.AreEqual(0, engine.Loads.Count, "the reload waits for the quick first retry slot");

                    engine.PlayingPrefetchedNeighbor = false;
                    engine.TimePos = 0;
                    shell.ObservePlaybackHealth(0, T0.AddSeconds(0.5));
                    Assert.AreEqual(1, engine.Loads.Count);
                    Assert.AreEqual(LiveUrl, engine.Loads[0].Url);
                    Assert.AreSame(channel, shell.CurrentChannel);

                    engine.TimePos = 1.5;
                    shell.ObservePlaybackHealth(1.5, T0.AddSeconds(1.0));
                    Assert.IsFalse(shell.PlaybackNoticeVisible);
                    Assert.AreEqual(LiveReconnectPhase.Idle, shell.LiveReconnect.Phase);
                    return 0;
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });
        }

        [TestMethod]
        public void ReconnectWait_KeepsAutoDegradeSuppressedUntilManualRetry()
        {
            WithSettings(5, () =>
            {
                var dir = NewDir();
                try
                {
                    var engine = new FakePlayerEngine { EofReached = true, TimePos = 100 };
                    var (shell, _) = MakeLiveShell(engine, new UserDataStore(dir));
                    shell.ObservePlaybackHealth(100, T0);
                    Assert.IsTrue(shell.ChannelPlaybackActions.SuppressAutoDegrade,
                        "source degrade is suppressed while waiting for recovery");

                    for (var step = 1; step <= 20; step++)
                    {
                        if (shell.LiveReconnect.Phase == LiveReconnectPhase.Attempting)
                        {
                            engine.EofReached = true;
                            engine.TimePos = 0;
                        }
                        shell.ObservePlaybackHealth(100, T0.AddMilliseconds(step * 500));
                    }

                    Assert.AreEqual(LiveReconnectPhase.Exhausted, shell.LiveReconnect.Phase);
                    Assert.IsTrue(shell.IsLiveReconnectHolding);
                    Assert.IsTrue(shell.ChannelPlaybackActions.SuppressAutoDegrade,
                        "an exhausted wait must not fall back to auto-degrading the source");

                    shell.RetryPlaybackCommand.Execute(null);
                    Assert.IsFalse(shell.IsLiveReconnectHolding);
                    Assert.IsFalse(shell.ChannelPlaybackActions.SuppressAutoDegrade,
                        "manual retry returns to the normal playback path");
                    return 0;
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });
        }

        [TestMethod]
        public void MulticastReconnectReload_DoesNotAppendPrefetchedNeighbors()
        {
            WithSettings(30, () =>
            {
                var dir = NewDir();
                try
                {
                    const string multicastUrl = "http://gw.test:8091/rtp/239.1.1.1:5146?fcc=1";
                    var original = AppSettings.Current;
                    try
                    {
                        AppSettings.Current = new PlaybackSettings { LiveReconnectWaitSec = 30, FccPrefetchCount = 2 };
                        var engine = new FakePlayerEngine { EofReached = true, TimePos = 100 };
                        var store = new UserDataStore(dir);
                        var source = new Source { Id = "src-1", Name = "line", Url = multicastUrl };
                        var channel = new Channel { Id = "cctv1", TvgId = "cctv1", Name = "CCTV1", Tag = source };
                        channel.Sources.Add(source);
                        var neighborSource = new Source { Id = "src-2", Name = "line2", Url = "http://gw.test:8091/rtp/239.1.1.2:5146?fcc=1" };
                        var neighbor = new Channel { Id = "cctv2", TvgId = "cctv2", Name = "CCTV2", Tag = neighborSource };
                        neighbor.Sources.Add(neighborSource);

                        var shell = new MainShellViewModel();
                        shell.InjectServices(new EpgService(), engine, store);
                        shell.Channels = new List<Channel> { channel, neighbor };
                        shell.FilteredChannels = new List<Channel> { channel, neighbor };
                        shell.CurrentChannel = channel;
                        shell.CurrentUrl = multicastUrl;
                        shell.PlaybackMode = PlaybackMode.Live;
                        shell.PlaybackStallProbeRequested += _ => { };

                        shell.ObservePlaybackHealth(100, T0);
                        engine.EofReached = false;
                        engine.TimePos = 0;
                        shell.ObservePlaybackHealth(0, T0.AddSeconds(0.5));

                        Assert.AreEqual(1, engine.Loads.Count);
                        Assert.AreEqual(multicastUrl, engine.Loads[0].Url);
                        Assert.AreEqual(0, engine.PrefetchLoads.Count,
                            "a reconnect reload must only load the original channel, never queue neighbour channels");
                        Assert.AreSame(channel, shell.CurrentChannel);
                    }
                    finally
                    {
                        AppSettings.Current = original;
                    }
                    return 0;
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });
        }

        [TestMethod]
        public void VodEof_DoesNotStartLiveReconnect()
        {
            WithSettings(30, () =>
            {
                var dir = NewDir();
                try
                {
                    var engine = new FakePlayerEngine { EofReached = true, TimePos = 10 };
                    var (shell, _) = MakeLiveShell(engine, new UserDataStore(dir));
                    shell.PlaybackMode = PlaybackMode.Vod;

                    shell.ObservePlaybackHealth(10, T0);
                    shell.ObservePlaybackHealth(10, T0.AddSeconds(5));

                    Assert.AreEqual(LiveReconnectPhase.Idle, shell.LiveReconnect.Phase);
                    Assert.AreEqual(0, engine.Loads.Count);
                    return 0;
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            });
        }
    }
}
