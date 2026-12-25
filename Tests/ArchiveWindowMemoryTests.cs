using System;
using System.IO;
using System.Text.Json;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class ArchiveWindowMemoryTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);
        const string Template = "http://h/a.m3u8?playseek=${(b)yyyyMMddHHmmss}-${(e)yyyyMMddHHmmss}";

        static Channel Make(string id = "win1", bool? supported = null)
        {
            var source = new Source { Id = id + "-src", Name = "line", Url = "http://h/live-" + id + ".m3u8" };
            var channel = new Channel
            {
                Id = id, TvgId = id, Name = "Win " + id,
                CatchupSource = Template, CatchupSupported = supported, Tag = source
            };
            channel.Sources.Add(source);
            return channel;
        }

        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-winmem-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        [TestMethod]
        public void Rules_RequireTwoRangeFailuresAndKeepConfiguredDefault()
        {
            var stats = new ArchiveWindowStats();
            Assert.AreEqual(168.0, ArchiveWindowRules.ResolveEffectiveHours(null, 168, T0));

            ArchiveWindowRules.RecordRangeFailure(stats, 60, T0);
            Assert.AreEqual(168.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0),
                "one failure is not enough evidence");

            ArchiveWindowRules.RecordRangeFailure(stats, 55, T0.AddMinutes(1));
            Assert.AreEqual(55.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0.AddMinutes(1)),
                "second failure narrows to the tightest confirmed bound");
            Assert.AreEqual(55.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 72, T0.AddMinutes(1)),
                "the tighter of configured and learned bounds wins");

            var aboveConfigured = new ArchiveWindowStats();
            ArchiveWindowRules.RecordRangeFailure(aboveConfigured, 120, T0);
            ArchiveWindowRules.RecordRangeFailure(aboveConfigured, 120, T0.AddSeconds(1));
            Assert.AreEqual(72.0, ArchiveWindowRules.ResolveEffectiveHours(aboveConfigured, 72, T0.AddMinutes(1)),
                "configured hours still cap a learned bound");
        }

        [TestMethod]
        public void Rules_SuccessAtDeeperStartClearsBoundButShallowerSuccessKeepsIt()
        {
            var stats = new ArchiveWindowStats();
            ArchiveWindowRules.RecordRangeFailure(stats, 60, T0);
            ArchiveWindowRules.RecordRangeFailure(stats, 60, T0.AddSeconds(1));

            ArchiveWindowRules.RecordSuccess(stats, 40, T0.AddMinutes(1));
            Assert.AreEqual(60.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0.AddMinutes(2)));

            ArchiveWindowRules.RecordSuccess(stats, 80, T0.AddMinutes(3));
            Assert.AreEqual(168.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0.AddMinutes(4)),
                "successful playback beyond the bound disproves it");
        }

        [TestMethod]
        public void Rules_EvidenceDecaysAfterHalfLife()
        {
            var stats = new ArchiveWindowStats();
            ArchiveWindowRules.RecordRangeFailure(stats, 50, T0);
            ArchiveWindowRules.RecordRangeFailure(stats, 50, T0.AddSeconds(1));
            Assert.AreEqual(50.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0.AddMinutes(2)));

            Assert.AreEqual(168.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0.AddDays(15)),
                "failure weight halves after 14 days and no longer narrows the window");
        }

        [TestMethod]
        public void Rules_UnsupportedClosesWindowUntilSuccessOrDecay()
        {
            var stats = new ArchiveWindowStats();
            ArchiveWindowRules.RecordUnsupported(stats, T0);
            Assert.AreEqual(0.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0.AddMinutes(1)));

            ArchiveWindowRules.RecordSuccess(stats, 5, T0.AddMinutes(2));
            Assert.AreEqual(168.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0.AddMinutes(3)));

            ArchiveWindowRules.RecordUnsupported(stats, T0.AddDays(5));
            Assert.AreEqual(168.0, ArchiveWindowRules.ResolveEffectiveHours(stats, 168, T0.AddDays(20)),
                "unsupported evidence also decays over time");
        }

        [TestMethod]
        public void Facade_RespectsSwitchAndExplicitUnsupportedFlag()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                var store = new UserDataStore(dir);
                var channel = Make("facade1");

                ArchiveWindowMemory.RecordRangeFailure(store, channel, 40, T0);
                Assert.IsNull(store.PeekArchiveWindowMemory());
                Assert.AreEqual(168.0, ArchiveWindowMemory.GetEffectiveHours(store, channel, 168, T0));

                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
                ArchiveWindowMemory.RecordRangeFailure(store, channel, 40, T0);
                ArchiveWindowMemory.RecordRangeFailure(store, channel, 40, T0.AddSeconds(1));
                Assert.AreEqual(40.0, ArchiveWindowMemory.GetEffectiveHours(store, channel, 168, T0.AddSeconds(2)));

                using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "user_data.json"))))
                    Assert.IsTrue(doc.RootElement.TryGetProperty("ArchiveWindowMemory", out _));
                var reloaded = new UserDataStore(dir);
                Assert.AreEqual(40.0, ArchiveWindowMemory.GetEffectiveHours(reloaded, channel, 168, T0.AddSeconds(2)));

                Assert.AreEqual(0.0, ArchiveWindowMemory.GetEffectiveHours(store, Make("nosup", supported: false), 168, T0));
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }

        [TestMethod]
        public void GuardAndHint_UseLearnedWindow_BeyondBoundBlockedBeforeRequest()
        {
            var original = AppSettings.Current;
            var dir = NewDir();
            try
            {
                AppSettings.Current = new PlaybackSettings();
                AppSettings.Current.Optimizations.EnableArchiveWindowGuard = true;
                AppSettings.Current.Replay.DurationHours = 168;
                var store = new UserDataStore(dir);
                var channel = Make("guardlearn");
                ArchiveWindowMemory.RecordRangeFailure(store, channel, 60, DateTime.UtcNow);
                ArchiveWindowMemory.RecordRangeFailure(store, channel, 60, DateTime.UtcNow);
                var engine = new FakePlayerEngine();
                var shell = new MainShellViewModel();
                shell.InjectServices(new EpgService(), engine, store);
                shell.CurrentChannel = channel;
                shell.PlaybackMode = PlaybackMode.Replay;
                shell.HandlePlaybackTick(0, 0, true);

                Assert.IsTrue(shell.HasArchiveAvailableHint);
                var expected = LibmpvIptvClient.Services.ArchiveAvailableHint.WindowStart(DateTime.Now, 60);
                StringAssert.Contains(shell.ArchiveAvailableHint, expected.ToString("MM-dd HH:mm"));

                shell.ChannelPlaybackActions.PlayCatchupAt(channel, DateTime.Now.AddHours(-70), keepTimeshiftMode: false);
                Assert.AreEqual(0, engine.Played.Count, "70h start is outside the learned 60h window");

                var unsupported = Make("blockedsource", supported: false);
                shell.ChannelPlaybackActions.PlayCatchupAt(unsupported, DateTime.Now.AddHours(-1), keepTimeshiftMode: false);
                Assert.AreEqual(0, engine.Played.Count, "explicitly unsupported source must not send a request");
            }
            finally
            {
                AppSettings.Current = original;
                TryDelete(dir);
            }
        }
    }
}
