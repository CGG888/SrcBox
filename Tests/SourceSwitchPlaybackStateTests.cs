using System;
using System.Collections.Generic;
using System.IO;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class SourceSwitchPlaybackStateTests
    {
        static Channel MakeChannel()
        {
            var s1 = new Source { Id = "s1", Name = "组播1", Url = "rtp://239.1.1.1:5000" };
            var s2 = new Source { Id = "s2", Name = "组播2", Url = "rtp://239.1.1.2:5000" };
            var ch = new Channel { Id = "cctv1", Name = "CCTV1", Group = "G", Tag = s1 };
            ch.Sources.Add(s1);
            ch.Sources.Add(s2);
            return ch;
        }

        [TestMethod]
        public void SwitchSourceFromTimeshift_ReturnsToLiveAndRefreshesEpg()
        {
            var original = AppSettings.Current;
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-switch-state-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var store = new UserDataStore(dir);
                var engine = new FakePlayerEngine();
                var shell = new MainShellViewModel();
                shell.InjectServices(new EpgService(), engine, store);
                var ch = MakeChannel();
                shell.Channels = new List<Channel> { ch };
                shell.CurrentChannel = ch;

                // Enter timeshift state: mode + flag + archive window + EPG playing marker.
                var program = new EpgProgram { Title = "节目A", Start = DateTime.Now.AddMinutes(-10), End = DateTime.Now.AddMinutes(50), IsPlaying = true };
                shell.DispatchPlaybackEvent(new StartTimeshiftPlayback("cctv1", DateTime.Now.AddMinutes(-5), program, "http://archive/old"));
                shell.IsTimeshiftActive = true;
                shell.ArchiveRequestedStart = DateTime.Now.AddMinutes(-5);
                shell.ArchiveWindowEnd = DateTime.Now;
                shell.CurrentPlayingProgram = program;
                Assert.AreEqual(PlaybackMode.Timeshift, shell.PlaybackMode);

                var reloads = new List<(Channel Channel, DateTime? Focus)>();
                shell.ChannelPlaybackActions.RequestEpgReload += (c, t) => reloads.Add((c, t));

                shell.MenuActions.SwitchSourceTo(ch.Sources[1]);

                Assert.AreEqual("rtp://239.1.1.2:5000", engine.Played[^1], "new source must be played");
                Assert.AreSame(ch.Sources[1], ch.Tag);
                Assert.AreEqual(PlaybackMode.Live, shell.PlaybackMode, "mode must return to live");
                Assert.IsFalse(shell.IsTimeshiftActive, "timeshift flag must be cleared");
                Assert.IsNull(shell.ArchiveRequestedStart, "archive start must be cleared");
                Assert.IsNull(shell.ArchiveWindowEnd, "archive window must be cleared");
                Assert.IsNull(shell.CurrentPlayingProgram, "replay/timeshift EPG playing marker must be cleared");
                Assert.IsTrue(reloads.Count > 0 && reloads[^1].Focus == null, "EPG must reload at the live edge");
            }
            finally
            {
                AppSettings.Current = original;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [TestMethod]
        public void SwitchSourceFromReplay_ReturnsToLive()
        {
            var original = AppSettings.Current;
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-switch-state-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var store = new UserDataStore(dir);
                var engine = new FakePlayerEngine();
                var shell = new MainShellViewModel();
                shell.InjectServices(new EpgService(), engine, store);
                var ch = MakeChannel();
                shell.Channels = new List<Channel> { ch };
                shell.CurrentChannel = ch;

                var program = new EpgProgram { Title = "节目B", Start = DateTime.Now.AddMinutes(-20), End = DateTime.Now.AddMinutes(40), IsPlaying = true };
                shell.DispatchPlaybackEvent(new StartReplayPlayback("cctv1", program, "http://archive/replay"));
                shell.CurrentPlayingProgram = program;
                shell.ArchiveRequestedStart = DateTime.Now.AddMinutes(-15);
                Assert.AreEqual(PlaybackMode.Replay, shell.PlaybackMode);

                shell.MenuActions.SwitchSourceTo(ch.Sources[1]);

                Assert.AreEqual(PlaybackMode.Live, shell.PlaybackMode, "replay mode must switch back to live");
                Assert.IsFalse(shell.IsTimeshiftActive);
                Assert.IsNull(shell.CurrentPlayingProgram);
                Assert.AreEqual("rtp://239.1.1.2:5000", engine.Played[^1]);
            }
            finally
            {
                AppSettings.Current = original;
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
