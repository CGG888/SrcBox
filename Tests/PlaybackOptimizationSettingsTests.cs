using System;
using System.IO;
using System.Text.Json;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class PlaybackOptimizationSettingsTests
    {
        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-opt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        [TestMethod]
        public void Defaults_AreAllOff()
        {
            var opt = new PlaybackOptimizationSettings();

            Assert.IsFalse(opt.EnableCachePhaseOverlay);
            Assert.IsFalse(opt.EnableProbeRecovery);
            Assert.IsFalse(opt.EnableTieredTimeouts);
            Assert.IsFalse(opt.EnableArchiveWindowGuard);
            Assert.IsFalse(opt.EnableWarmPoolTable);
            Assert.IsFalse(opt.IsAnyEnabled);
            Assert.IsFalse(opt.AllEnabled);
        }

        [TestMethod]
        public void Recommend_And_Disable_UpdateAllSwitchesAndTimestamp()
        {
            var opt = new PlaybackOptimizationSettings();
            var now = new DateTime(2026, 12, 26, 2, 0, 0, DateTimeKind.Utc);

            opt.ApplyRecommended(now);

            Assert.IsTrue(opt.AllEnabled);
            Assert.AreEqual(now.ToString("O"), opt.AppliedRecommendationUtc);

            opt.SetAll(false);
            Assert.IsFalse(opt.IsAnyEnabled);
            Assert.AreEqual("", opt.AppliedRecommendationUtc);
        }

        [TestMethod]
        public void LoadFrom_SchemaV2_MigratesToV3WithOptimizationsOff()
        {
            var dir = NewDir();
            try
            {
                var path = Path.Combine(dir, PlaybackSettings.FileName);
                File.WriteAllText(path, """
                {
                  "SettingsSchemaVersion": 2,
                  "SrcBoxCapabilities": { "future": true }
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual(PlaybackSettings.CurrentSchemaVersion, loaded.SettingsSchemaVersion);
                Assert.AreEqual(3, loaded.SettingsSchemaVersion);
                Assert.IsNotNull(loaded.Optimizations);
                Assert.IsFalse(loaded.Optimizations.IsAnyEnabled, "升级不能静默开启任何优化开关");

                loaded.SaveTo(path);
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                Assert.IsTrue(doc.RootElement.TryGetProperty("SrcBoxCapabilities", out _),
                    "新增优化设置不能丢掉未知命名空间");
                Assert.IsFalse(doc.RootElement.GetProperty("Optimizations").GetProperty("EnableCachePhaseOverlay").GetBoolean());
            }
            finally { TryDelete(dir); }
        }

        [TestMethod]
        public void Backup_RoundTripsOnlyOptimizationSwitchesAtomically()
        {
            var dir = NewDir();
            try
            {
                var path = Path.Combine(dir, PlaybackOptimizationBackup.FileName);
                var original = new PlaybackOptimizationSettings
                {
                    EnableCachePhaseOverlay = true,
                    EnableProbeRecovery = false,
                    EnableTieredTimeouts = true,
                    AppliedRecommendationUtc = "stamp"
                };

                Assert.IsTrue(PlaybackOptimizationBackup.TrySave(original, path, out var saveError), saveError);
                Assert.IsFalse(File.Exists(path + ".tmp"));

                var loaded = PlaybackOptimizationBackup.TryLoad(path, out var loadError);
                Assert.IsNotNull(loaded, loadError);
                Assert.IsTrue(loaded!.EnableCachePhaseOverlay);
                Assert.IsFalse(loaded.EnableProbeRecovery);
                Assert.IsTrue(loaded.EnableTieredTimeouts);
                Assert.AreEqual("stamp", loaded.AppliedRecommendationUtc);
            }
            finally { TryDelete(dir); }
        }

        [TestMethod]
        public void Backup_MissingOrDamaged_ReturnsNullWithError()
        {
            var dir = NewDir();
            try
            {
                var missing = Path.Combine(dir, "none.json");
                Assert.IsNull(PlaybackOptimizationBackup.TryLoad(missing, out _));

                var broken = Path.Combine(dir, "broken.json");
                File.WriteAllText(broken, "{ broken");
                Assert.IsNull(PlaybackOptimizationBackup.TryLoad(broken, out var error));
                Assert.IsFalse(string.IsNullOrEmpty(error));
            }
            finally { TryDelete(dir); }
        }

        [TestMethod]
        public void SettingsPlaybackViewModel_RoundTripsOptimizationSwitches()
        {
            var vm = new SettingsPlaybackViewModel();
            var source = new PlaybackSettings
            {
                Optimizations = new PlaybackOptimizationSettings
                {
                    EnableProbeRecovery = true,
                    EnableArchiveWindowGuard = true
                }
            };

            var form = vm.BuildFormState(source);
            var target = new PlaybackSettings();
            vm.UpdateSettings(target, form);

            Assert.IsTrue(target.Optimizations.EnableProbeRecovery);
            Assert.IsTrue(target.Optimizations.EnableArchiveWindowGuard);
            Assert.IsFalse(target.Optimizations.EnableCachePhaseOverlay);
            Assert.AreNotSame(source.Optimizations, form.Optimizations,
                "form must carry a detached copy so editing cannot mutate the live settings");

            var defaultForm = new SettingsPlaybackFormState(
                "auto", "5", "16", "4", "2", "5", false, false, "3", "", "", "0",
                false, false, false, SeekBarStyle.EpgTimeline, ChannelSwitchClickMode.DoubleClick,
                OverlayDisplayMode.Timed, "2", true, 50, false, 50, BrowsePlaybackMode.Thumbnails, "3", "");
            var fallback = new PlaybackSettings();
            vm.UpdateSettings(fallback, defaultForm);
            Assert.IsFalse(fallback.Optimizations.IsAnyEnabled, "legacy callers without the new field keep all switches off");
        }
    }
}
