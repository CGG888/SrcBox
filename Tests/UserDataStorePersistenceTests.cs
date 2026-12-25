using System;
using System.IO;
using System.Text.Json;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// user_data.json holds favorites, history and per-channel memory. Saves must be atomic and a
    /// damaged primary file must fall back to the previous complete copy instead of wiping the data.
    /// </summary>
    [TestClass]
    public class UserDataStorePersistenceTests
    {
        static string NewDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-userdata-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void TryDeleteDir(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        [TestMethod]
        public void Save_Overwriting_CreatesBackupAndLeavesNoTemporaryFile()
        {
            var dir = NewDir();
            try
            {
                var store = new UserDataStore(dir);
                store.SetFavorite("cctv1", true);
                store.SetFavorite("cctv2", true);

                var dataPath = Path.Combine(dir, "user_data.json");
                Assert.IsTrue(File.Exists(dataPath));
                Assert.IsTrue(File.Exists(dataPath + ".bak"), "覆盖保存必须留下上一份完整文件");
                Assert.IsFalse(File.Exists(dataPath + ".tmp"), "临时文件必须清理");

                var reloaded = new UserDataStore(dir);
                Assert.IsTrue(reloaded.IsFavorite("cctv1"));
                Assert.IsTrue(reloaded.IsFavorite("cctv2"));
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void Load_DamagedPrimary_RecoversLastBackupInsteadOfResettingEverything()
        {
            var dir = NewDir();
            try
            {
                var dataPath = Path.Combine(dir, "user_data.json");
                var store = new UserDataStore(dir);
                store.SetFavorite("before-second-save", true);   // primary written
                store.SetFavorite("after-second-save", true);    // previous primary becomes .bak

                File.WriteAllText(dataPath, "{ truncated json");

                var recovered = new UserDataStore(dir);

                Assert.IsTrue(File.Exists(dataPath + ".broken"), "损坏文件必须保留用于排查");
                Assert.IsTrue(recovered.IsFavorite("before-second-save"), "应从 .bak 恢复上一份完整数据");
                Assert.IsFalse(recovered.IsFavorite("after-second-save"));
                using var doc = JsonDocument.Parse(File.ReadAllText(dataPath));
                Assert.AreEqual(1, doc.RootElement.GetProperty("Version").GetInt32(),
                    "恢复后主文件应是有效 JSON，而不是保持损坏状态");
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void Load_And_Save_PreserveUnknownTopLevelNamespaces()
        {
            var dir = NewDir();
            try
            {
                var dataPath = Path.Combine(dir, "user_data.json");
                File.WriteAllText(dataPath, """
                {
                  "Version": 1,
                  "Favorites": [ "old" ],
                  "SrcBoxSignals": { "catchup": { "maxOkHours": 48 } }
                }
                """);

                var store = new UserDataStore(dir);
                store.SetFavorite("new", true);
                store.Save();

                using var doc = JsonDocument.Parse(File.ReadAllText(dataPath));
                Assert.AreEqual(48,
                    doc.RootElement.GetProperty("SrcBoxSignals").GetProperty("catchup").GetProperty("maxOkHours").GetInt32(),
                    "未知命名空间必须原样保留，不能因一次收藏保存被删掉");
                Assert.IsTrue(store.IsFavorite("old"));
                Assert.IsTrue(store.IsFavorite("new"));
            }
            finally { TryDeleteDir(dir); }
        }

        [TestMethod]
        public void Load_DamagedPrimaryWithoutBackup_StartsEmptyButKeepsBrokenCopy()
        {
            var dir = NewDir();
            try
            {
                var dataPath = Path.Combine(dir, "user_data.json");
                File.WriteAllText(dataPath, "not json at all");

                var store = new UserDataStore(dir);

                Assert.AreEqual(0, store.GetFavorites().Count);
                Assert.IsTrue(File.Exists(dataPath + ".broken"));
            }
            finally { TryDeleteDir(dir); }
        }
    }
}
