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
                if (!File.Exists(path))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 列表磁盘缓存未命中 key={key} reason=file-missing");
                    return false;
                }
                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > MaxTotalBytes)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 列表磁盘缓存无效 key={key} size={info.Length} reason=invalid-size");
                    return false;
                }
                var json = File.ReadAllText(path, Encoding.UTF8);
                var data = JsonSerializer.Deserialize<VodListSnapshot>(json, JsonOptions);
                if (data == null || data.Version != CurrentVersion || data.Items == null)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 列表磁盘缓存损坏 key={key} version={data?.Version} reason=invalid-format");
                    return false;
                }
                if (DateTime.UtcNow - data.WrittenUtc > MaxAge)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 列表磁盘缓存已过期 key={key} ageSeconds={(DateTime.UtcNow - data.WrittenUtc).TotalSeconds:0}");
                    return false;
                }
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 列表磁盘缓存命中 key={key} items={data.Items.Count} statuses={data.Statuses.Count} hasMore={data.HasMore} path={path}");
                snapshot = data;
                return true;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 列表磁盘缓存读取失败 key={key} error={ex.Message}");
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
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 列表磁盘缓存写入 key={key} items={snapshot.Items.Count} statuses={snapshot.Statuses.Count} hasMore={snapshot.HasMore} path={path}");
                if (Interlocked.Increment(ref _writesSincePrune) % PruneEveryWrites == 0)
                    Prune();
            }
            catch (Exception ex)
            {
                // Best effort: a full or read-only disk must never break list loading.
                LibmpvIptvClient.Diagnostics.Logger.Warn($"[Vod] 列表磁盘缓存写入失败 key={key} error={ex.Message}");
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
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 列表磁盘缓存已清空 path={dir}");
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 列表磁盘缓存清理失败 error={ex.Message}");
            }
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
                var totalBefore = total;
                var removed = 0;
                var removedBytes = 0L;
                Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                foreach (var file in files)
                {
                    if (total <= PruneTargetBytes) break;
                    try
                    {
                        total -= file.Length;
                        removed++;
                        removedBytes += file.Length;
                        file.Delete();
                    }
                    catch { }
                }
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 列表磁盘缓存清理 path={dir} removed={removed} removedBytes={removedBytes} bytesBefore={totalBefore} bytesAfter={total}");
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 列表磁盘缓存清理失败 error={ex.Message}");
            }
            finally { Interlocked.Exchange(ref _pruneGate, 0); }
        }

        static string Hash(string key)
        {
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
            return Convert.ToHexString(digest).ToLowerInvariant();
        }
    }
}
