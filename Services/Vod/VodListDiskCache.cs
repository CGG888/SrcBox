using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>Serializable snapshot of one list page (home / category) for the disk cache.</summary>
    internal sealed class VodListSnapshot
    {
        public int Version { get; set; } = 1;
        public DateTime WrittenUtc { get; set; }
        public List<VodItem> Items { get; set; } = new();
        public List<VodSearchStatus> Statuses { get; set; } = new();
        public List<VodCategorySubOption> SubCategories { get; set; } = new();
        public bool HasMore { get; set; }
    }

    /// <summary>
    /// Disk cache for list pages used by stale-while-revalidate. Entries are keyed by the same
    /// signature the aggregator uses for its memory cache (sites, sort, page size, filters, adult
    /// filter state), written atomically, bounded by total size and ignored when expired or corrupt.
    /// Every IO failure degrades to a cache miss: the cache never throws.
    /// </summary>
    internal static class VodListDiskCache
    {
        const int CurrentVersion = 1;
        internal static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);
        const long MaxTotalBytes = 50L * 1024 * 1024;
        const long PruneTargetBytes = 32L * 1024 * 1024;
        const int PruneEveryWrites = 16;

        static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
        static int _writesSincePrune;
        static int _pruneGate;

        /// <summary>Overrides the cache directory (tests); null restores the per-user default.</summary>
        internal static string? DirectoryOverride { get; set; }

        /// <summary>Tests disable disk persistence by default so runs stay hermetic.</summary>
        internal static bool Enabled { get; set; } = true;

        internal static string DirectoryPath
        {
            get
            {
                if (!string.IsNullOrEmpty(DirectoryOverride)) return DirectoryOverride!;
                var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
                return Path.Combine(root, "SrcBox", "vod-list-cache");
            }
        }

        static string PathFor(string key) => Path.Combine(DirectoryPath, Hash(key) + ".json");

        internal static bool TryRead(string key, out VodListSnapshot? snapshot)
        {
            snapshot = null;
            if (!Enabled || string.IsNullOrWhiteSpace(key)) return false;
            try
            {
                var path = PathFor(key);
                if (!File.Exists(path)) return false;
                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > MaxTotalBytes) return false;
                var json = File.ReadAllText(path, Encoding.UTF8);
                var data = JsonSerializer.Deserialize<VodListSnapshot>(json, JsonOptions);
                if (data == null || data.Version != CurrentVersion || data.Items == null) return false;
                if (DateTime.UtcNow - data.WrittenUtc > MaxAge) return false;
                snapshot = data;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static void Write(string key, VodListSnapshot snapshot)
        {
            if (!Enabled || string.IsNullOrWhiteSpace(key) || snapshot == null) return;
            try
            {
                snapshot.Version = CurrentVersion;
                snapshot.WrittenUtc = DateTime.UtcNow;
                var dir = DirectoryPath;
                Directory.CreateDirectory(dir);
                var path = PathFor(key);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var json = JsonSerializer.Serialize(snapshot, JsonOptions);
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
                if (Interlocked.Increment(ref _writesSincePrune) % PruneEveryWrites == 0)
                    Prune();
            }
            catch
            {
                // Best effort: a full or read-only disk must never break list loading.
            }
        }

        internal static void Clear()
        {
            if (!Enabled) return;
            try
            {
                var dir = DirectoryPath;
                if (!Directory.Exists(dir)) return;
                foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
                {
                    try { File.Delete(file); } catch { }
                }
                foreach (var file in Directory.EnumerateFiles(dir, "*.tmp"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
            catch { }
        }

        static void Prune()
        {
            if (Interlocked.Exchange(ref _pruneGate, 1) == 1) return;
            try
            {
                var dir = DirectoryPath;
                if (!Directory.Exists(dir)) return;
                var files = new DirectoryInfo(dir).GetFiles("*.json");
                long total = 0;
                foreach (var file in files) total += file.Length;
                if (total <= MaxTotalBytes) return;
                Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                foreach (var file in files)
                {
                    if (total <= PruneTargetBytes) break;
                    try
                    {
                        total -= file.Length;
                        file.Delete();
                    }
                    catch { }
                }
            }
            catch { }
            finally { Interlocked.Exchange(ref _pruneGate, 0); }
        }

        static string Hash(string key)
        {
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
            return Convert.ToHexString(digest).ToLowerInvariant();
        }
    }
}
