using System;
using System.IO;
using LibmpvIptvClient;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Settings persistence: writes must be atomic, failures must be visible and a damaged file must not
    /// silently reset the user's whole configuration. The tests use an explicit path so they never touch
    /// the real user_settings.json.
    /// </summary>
    [TestClass]
    public class SettingsPersistenceTests
    {
        static string NewPath(out string dir)
        {
            dir = Path.Combine(Path.GetTempPath(), "srcbox-settings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, PlaybackSettings.FileName);
        }

        [TestMethod]
        public void SaveTo_ThenLoadFrom_RoundTripsTheValues()
        {
            var path = NewPath(out var dir);
            try
            {
                var settings = new PlaybackSettings
                {
                    Language = "en-US",
                    ThemeMode = "dark",
                    ShowChannelList = false,
                    ShowEpgPanel = true,
                    FccPrefetchCount = 2,
                    Decoder = "d3d11va"
                };
                settings.Epg.Url = "http://epg.example/x.xml";
                settings.Timeshift.DurationHours = 9;

                settings.SaveTo(path);
                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual("en-US", loaded.Language);
                Assert.AreEqual("dark", loaded.ThemeMode);
                Assert.IsFalse(loaded.ShowChannelList);
                Assert.IsTrue(loaded.ShowEpgPanel);
                Assert.AreEqual(2, loaded.FccPrefetchCount);
                Assert.AreEqual("d3d11va", loaded.Decoder);
                Assert.AreEqual("http://epg.example/x.xml", loaded.Epg.Url);
                Assert.AreEqual(9, loaded.Timeshift.DurationHours);
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void SaveTo_LeavesNoTemporaryFileBehind()
        {
            var path = NewPath(out var dir);
            try
            {
                new PlaybackSettings().SaveTo(path);
                new PlaybackSettings { Language = "ru-RU" }.SaveTo(path);   // second save goes through Replace

                Assert.IsTrue(File.Exists(path));
                Assert.IsFalse(File.Exists(path + ".tmp"), "临时文件必须被清理");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void SaveTo_OverwritingCreatesABackupOfThePreviousFile()
        {
            var path = NewPath(out var dir);
            try
            {
                new PlaybackSettings { Language = "zh-CN" }.SaveTo(path);
                new PlaybackSettings { Language = "zh-TW" }.SaveTo(path);

                Assert.AreEqual("zh-TW", PlaybackSettings.LoadFrom(path).Language);
                Assert.IsTrue(File.Exists(path + ".bak"), "覆盖写入应留下上一份备份");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_DamagedFile_IsBackedUpInsteadOfSilentlyDropped()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, "{ this is not valid json ");

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.IsNotNull(loaded);
                Assert.AreEqual("", loaded.Epg.Url, "损坏文件应回退到默认设置");
                Assert.IsTrue(File.Exists(path), "原始损坏文件应保留");
                Assert.IsTrue(File.Exists(path + ".broken"), "损坏文件必须另存一份以便排查");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_MissingFile_ReturnsDefaultsWithoutCreatingABackup()
        {
            var path = NewPath(out var dir);
            try
            {
                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.IsNotNull(loaded);
                Assert.IsFalse(File.Exists(path + ".broken"), "缺文件不算损坏，不应生成 .broken");
                Assert.IsFalse(File.Exists(path), "读取不应凭空创建配置文件");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_MigratesLegacyTopLevelKeys()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "CustomEpgUrl": "http://old/epg.xml",
                  "CustomLogoUrl": "http://old/logo/",
                  "TimeshiftHours": 2
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual("http://old/epg.xml", loaded.Epg.Url, "旧配置里的 CustomEpgUrl 必须迁移");
                Assert.AreEqual("http://old/logo/", loaded.Logo.Url, "旧配置里的 CustomLogoUrl 必须迁移");
                Assert.AreEqual(2, loaded.Timeshift.DurationHours, "旧配置里的 TimeshiftHours 必须迁移");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_PrefersTheCurrentNestedKeysOverLegacyOnes()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "Epg": { "Url": "http://new/epg.xml" },
                  "CustomEpgUrl": "http://old/epg.xml",
                  "Timeshift": { "DurationHours": 8 },
                  "TimeshiftHours": 2
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual("http://new/epg.xml", loaded.Epg.Url);
                Assert.AreEqual(8, loaded.Timeshift.DurationHours);
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_ToleratesLegacyKeysWithUnexpectedTypes()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "CustomEpgUrl": 123,
                  "TimeshiftHours": "3"
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual("", loaded.Epg.Url, "非字符串的旧 key 应被忽略而不是抛异常");
                Assert.AreEqual(3, loaded.Timeshift.DurationHours, "字符串形式的数字应能迁移");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_MigratesTheLegacyDefaultVolumeOnce()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "Volume": 50
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual(100, loaded.Volume, 0.001, "旧默认音量 50 应一次性迁移到 100（立方曲线下约为 -18 dB）");
                Assert.AreEqual(PlaybackSettings.CurrentSchemaVersion, loaded.SettingsSchemaVersion);
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_KeepsAVolumeTheUserChose()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "Volume": 30
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual(30, loaded.Volume, 0.001, "用户自己调过的音量不能被迁移覆盖");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_DoesNotRemigrateAFileSavedByTheCurrentSchema()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "SettingsSchemaVersion": 1,
                  "Volume": 50
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual(50, loaded.Volume, 0.001, "当前 schema 下用户故意设的 50 必须保留");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_MigratesVodDefaultsAndProxyPresetsFromSchemaV1()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "SettingsSchemaVersion": 1,
                  "Vod": {
                    "Enabled": true,
                    "DefaultPlayMode": 0,
                    "AutoNextEpisode": true,
                    "ShowPrimaryWhenEmpty": true,
                    "DoubanDataProxy": 2,
                    "DoubanImageProxy": 1,
                    "LegalConsentVersion": 1
                  }
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);

                Assert.AreEqual(PlaybackSettings.CurrentSchemaVersion, loaded.SettingsSchemaVersion);
                Assert.IsNotNull(loaded.Vod);
                Assert.IsTrue(loaded.Vod!.Enabled, "migration must not silently turn an existing setup off");
                Assert.IsFalse(loaded.Vod.HasLegalConsent, "the new consent is explicit, never inherited");
                Assert.AreEqual(VodPlayMode.PlayerPage, loaded.Vod.DefaultPlayMode);
                Assert.IsFalse(loaded.Vod.AutoNextEpisode);
                Assert.IsFalse(loaded.Vod.ShowPrimaryWhenEmpty);
                Assert.AreEqual(DoubanDataProxy.Direct, loaded.Vod.DoubanDataProxy);
                Assert.AreEqual(DoubanImageProxy.Direct, loaded.Vod.DoubanImageProxy);
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void SaveTo_PreservesUnknownTopLevelKeysWrittenByNewerBuilds()
        {
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "Language": "zh-CN",
                  "SrcBoxCapabilities": { "cachePhaseOverlay": "shadow" },
                  "FutureFlag": 42
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);
                loaded.Language = "en-US";
                loaded.SaveTo(path);

                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                Assert.AreEqual("en-US", doc.RootElement.GetProperty("Language").GetString());
                Assert.AreEqual("shadow",
                    doc.RootElement.GetProperty("SrcBoxCapabilities").GetProperty("cachePhaseOverlay").GetString(),
                    "old builds must carry newer namespaced settings forward untouched");
                Assert.AreEqual(42, doc.RootElement.GetProperty("FutureFlag").GetInt32());
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void LoadFrom_Schema2VolumeSettings_SurviveMigrationAndResave()
        {
            // Regression: an installed build saved Volume=40, VolumeGain=20, VolumeMax=400 under schema 2.
            // Opening that file in a newer build must not reset the volume settings while migrating to schema 3.
            var path = NewPath(out var dir);
            try
            {
                File.WriteAllText(path, """
                {
                  "Volume": 40,
                  "VolumeGain": 20,
                  "VolumeMax": 400,
                  "SettingsSchemaVersion": 2
                }
                """);

                var loaded = PlaybackSettings.LoadFrom(path);
                Assert.AreEqual(3, loaded.SettingsSchemaVersion);
                Assert.AreEqual(40, loaded.Volume);
                Assert.AreEqual(20, loaded.VolumeGain);
                Assert.AreEqual(400, loaded.VolumeMax);
                Assert.IsFalse(loaded.Optimizations.EnableAudioLimiterChain);

                loaded.SaveTo(path);
                var reloaded = PlaybackSettings.LoadFrom(path);
                Assert.AreEqual(40, reloaded.Volume);
                Assert.AreEqual(20, reloaded.VolumeGain);
                Assert.AreEqual(400, reloaded.VolumeMax);
            }
            finally { TryDeleteDir(dir); }
        }

        static void TryDeleteDir(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
