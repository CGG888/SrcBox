using System;
using System.Collections.Generic;
using System.IO;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Models;
using LibmpvIptvClient.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Verifies the per-channel picture ratio memory: the ratio the user picks for a channel survives
    /// a restart and is applied again when that channel plays, without leaking to other channels.
    /// </summary>
    [TestClass]
    public class ChannelAspectRatioMemoryTests
    {
        private static string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "srcbox-aspect-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static Channel BuildChannel(string name, string tvgId)
        {
            var ch = new Channel { Name = name, TvgId = tvgId };
            ch.Sources.Add(new Source { Url = "http://a/1.m3u8", ChannelId = ch.Id });
            ch.Tag = ch.Sources[0];
            return ch;
        }

        private static MainShellViewModel BuildShell(UserDataStore store)
        {
            var shell = new MainShellViewModel();
            shell.InjectServices(new EpgService(), new FakePlayerEngine(), store);
            return shell;
        }

        [TestMethod]
        public void AspectRatio_IsRememberedPerChannel_AcrossRestart()
        {
            var tempDir = CreateTempDir();
            try
            {
                var store1 = new UserDataStore(tempDir);
                store1.SetAspectRatio("cctv1", "16:9");

                // Fresh process: the store is reloaded from disk.
                var store2 = new UserDataStore(tempDir);
                Assert.AreEqual("16:9", store2.GetAspectRatio("cctv1"));
                Assert.IsNull(store2.GetAspectRatio("cctv2"), "a channel the user never adjusted keeps the default");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [TestMethod]
        public void AspectRatio_Default_RemovesTheEntry()
        {
            var tempDir = CreateTempDir();
            try
            {
                var store = new UserDataStore(tempDir);
                store.SetAspectRatio("cctv1", "fill");
                store.SetAspectRatio("cctv1", "default");
                Assert.IsNull(store.GetAspectRatio("cctv1"));
                Assert.IsNull(new UserDataStore(tempDir).GetAspectRatio("cctv1"));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [TestMethod]
        public void CurrentAspect_Change_IsSavedForThePlayingChannel()
        {
            var tempDir = CreateTempDir();
            try
            {
                var store = new UserDataStore(tempDir);
                var shell = BuildShell(store);
                var channel = BuildChannel("CCTV-1", "cctv1");
                shell.CurrentChannel = channel;

                shell.CurrentAspect = "crop";

                Assert.AreEqual("crop", store.GetAspectRatio("cctv1"));
                Assert.AreEqual("crop", new UserDataStore(tempDir).GetAspectRatio("cctv1"));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [TestMethod]
        public void CurrentAspect_Change_DoesNotLeakToOtherChannels()
        {
            var tempDir = CreateTempDir();
            try
            {
                var store = new UserDataStore(tempDir);
                var shell = BuildShell(store);
                var channelA = BuildChannel("CCTV-1", "cctv1");
                var channelB = BuildChannel("CCTV-2", "cctv2");

                shell.CurrentChannel = channelA;
                shell.CurrentAspect = "16:9";

                shell.CurrentChannel = channelB;
                shell.CurrentAspect = "4:3";

                Assert.AreEqual("16:9", store.GetAspectRatio("cctv1"));
                Assert.AreEqual("4:3", store.GetAspectRatio("cctv2"));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [TestMethod]
        public void CurrentAspect_WithoutChannel_DoesNotThrow()
        {
            var tempDir = CreateTempDir();
            try
            {
                var shell = BuildShell(new UserDataStore(tempDir));
                shell.CurrentAspect = "fill";
                Assert.AreEqual("fill", shell.CurrentAspect);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [TestMethod]
        public void CurrentAspect_WithoutChannel_StillRemembersTheGlobalChoice()
        {
            var tempDir = CreateTempDir();
            try
            {
                var store = new UserDataStore(tempDir);
                var shell = BuildShell(store);

                // The app opened without a playing channel; the user still picks a ratio.
                shell.CurrentAspect = "fill";

                // Fresh process: the global fallback survives even without a channel memory.
                var reloaded = new UserDataStore(tempDir);
                Assert.AreEqual("fill", reloaded.GetGlobalAspectRatio());
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [TestMethod]
        public void CurrentAspect_Default_ClearsTheGlobalChoice()
        {
            var tempDir = CreateTempDir();
            try
            {
                var store = new UserDataStore(tempDir);
                store.SetGlobalAspectRatio("fill");
                store.SetGlobalAspectRatio("default");

                Assert.IsNull(store.GetGlobalAspectRatio());
                Assert.IsNull(new UserDataStore(tempDir).GetGlobalAspectRatio());
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
