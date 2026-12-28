using System;
using System.IO;
using LibmpvIptvClient.Services.Vod;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Isolates disk-backed VOD caches from the developer machine's real LocalAppData so test runs
    /// never read or pollute the user's poster/list cache.
    /// </summary>
    [TestClass]
    public static class TestAssemblySetup
    {
        static string? _dir;

        [AssemblyInitialize]
        public static void Initialize(TestContext context)
        {
            _dir = Path.Combine(Path.GetTempPath(), "srcbox-tests-cache", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            VodListDiskCache.DirectoryOverride = _dir;
            VodListDiskCache.Enabled = false;
            VodPosterDiskCache.DirectoryOverride = _dir;
        }

        [AssemblyCleanup]
        public static void Cleanup()
        {
            VodListDiskCache.DirectoryOverride = null;
            VodPosterDiskCache.DirectoryOverride = null;
            try { if (_dir != null && Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
        }
    }
}
