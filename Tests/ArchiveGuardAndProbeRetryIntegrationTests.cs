using System;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ArchiveGuardAndProbeRetryIntegrationTests
    {
        const string CatchupTemplate = "http://h/x.m3u8?starttime=${(b)yyyyMMddHHmmss}&endtime=${(e)yyyyMMddHHmmss}";

        static Channel MakeChannel() => new Channel
        {
            Id = "guard1",
            TvgId = "guard1",
            Name = "Guard Channel",
            CatchupSource = CatchupTemplate
        };

        static (MainShellViewModel Shell, FakePlayerEngine Engine, Channel Channel) MakeShell()
        {
            var engine = new FakePlayerEngine();
            var shell = new MainShellViewModel();
            shell.InjectServices(new EpgService(), engine, null!);
            var channel = MakeChannel();
            shell.CurrentChannel = channel;
            shell.CurrentUrl = "http://h/live.m3u8";
            return (shell, engine, channel);
        }

        static EpgProgram Program(DateTime start, DateTime end, string title = "P")
            => new EpgProgram { Title = title, Start = start, End = end };

        [TestMethod]
        public void ArchiveGuard_FutureProgram_SendsNoRequestWhenOptedIn()
        {
            var original = AppSettings.Current;
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
                var (shell, engine, channel) = MakeShell();
                var now = DateTime.Now;

                shell.ChannelPlaybackActions.PlayCatchup(channel, Program(now.AddMinutes(10), now.AddMinutes(40)));

                Assert.AreEqual(0, engine.Played.Count, "a future programme must be blocked before any URL reaches mpv");
                Assert.AreEqual(0, engine.Loads.Count);
            }
            finally { AppSettings.Current = original; }
        }

        [TestMethod]
        public void ArchiveGuard_OutOfConfiguredWindow_SendsNoRequest()
        {
            var original = AppSettings.Current;
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
                AppSettings.Current.Replay.DurationHours = 72;
                var (shell, engine, channel) = MakeShell();
                var now = DateTime.Now;

                shell.ChannelPlaybackActions.PlayCatchup(channel, Program(now.AddHours(-80), now.AddHours(-79)));

                Assert.AreEqual(0, engine.Played.Count);
            }
            finally { AppSettings.Current = original; }
        }

        [TestMethod]
        public void ArchiveGuard_InWindowProgram_StillPlaysNormally()
        {
            var original = AppSettings.Current;
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
                var (shell, engine, channel) = MakeShell();
                var now = DateTime.Now;

                shell.ChannelPlaybackActions.PlayCatchup(channel, Program(now.AddMinutes(-20), now.AddMinutes(-10)));

                Assert.AreEqual(1, engine.Played.Count);
                StringAssert.Contains(engine.Played[0], "starttime=");
            }
            finally { AppSettings.Current = original; }
        }

        [TestMethod]
        public void ArchiveGuard_Off_KeepsLegacyBehaviourForFutureProgram()
        {
            var original = AppSettings.Current;
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var (shell, engine, channel) = MakeShell();
                var now = DateTime.Now;

                shell.ChannelPlaybackActions.PlayCatchup(channel, Program(now.AddMinutes(10), now.AddMinutes(40)));

                Assert.AreEqual(1, engine.Played.Count, "with the switch off the legacy request must go through");
            }
            finally { AppSettings.Current = original; }
        }

        [TestMethod]
        public void RetryPlaybackWithProbe_ArchiveMode_SetsOverrideAndReusesTheArchiveRetryPath()
        {
            var original = AppSettings.Current;
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableProbeRecovery = true;
                var (shell, engine, _) = MakeShell();
                shell.PlaybackMode = PlaybackMode.Replay;
                shell.CurrentUrl = "http://h/archive.m3u8?starttime=1&endtime=2";

                var ok = shell.ChannelPlaybackActions.RetryPlaybackWithProbe("262144", "1.0");

                Assert.IsTrue(ok);
                Assert.AreEqual(("262144", "1.0"), engine.LastProbeOverride);
                Assert.AreEqual(1, engine.Played.Count);
                Assert.AreEqual(PlaybackBufferMode.Replay, engine.BufferMode);
            }
            finally { AppSettings.Current = original; }
        }
    }
}
