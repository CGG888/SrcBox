using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>
    /// Shared on-disk cache for raw poster bytes keyed by the absolute image URL. The desktop poster
    /// loader and the web remote poster proxy both go through it, so an image downloaded once is
    /// reused offline and across surfaces. Files are content-addressed by SHA-256, the directory is
    /// bounded by total size and pruned oldest-first. Every IO failure degrades to a cache miss.
    /// </summary>
    internal static class VodPosterDiskCache
    {
        const long MaxTotalBytes = 256L * 1024 * 1024;
        const long PruneTargetBytes = 192L * 1024 * 1024;
        const long MaxFileBytes = 8L * 1024 * 1024;
        const int PruneEveryWrites = 64;

        static int _writesSincePrune;
        static int _pruneGate;

        /// <summary>Overrides the cache directory (tests); null restores the per-user default.</summary>
        internal static string? DirectoryOverride { get; set; }

        internal static string DirectoryPath
        {
            get
            {
                if (!string.IsNullOrEmpty(DirectoryOverride)) return DirectoryOverride!;
                var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
                return Path.Combine(root, "SrcBox", "vod-poster-cache");
            }
        }

        static string PathFor(string url) => Path.Combine(DirectoryPath, Hash(url) + ".img");

        internal static bool TryRead(string url, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            if (string.IsNullOrWhiteSpace(url)) return false;
            try
            {
                var path = PathFor(url);
                if (!File.Exists(path))
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存未命中 url={url} reason=file-missing");
                    return false;
                }
                var length = new FileInfo(path).Length;
                if (length <= 0 || length > MaxFileBytes)
                {
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存无效 url={url} size={length} reason=invalid-size");
                    return false;
                }
                bytes = File.ReadAllBytes(path);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存命中 url={url} bytes={bytes.Length} path={path}");
                return bytes.Length > 0;
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存读取失败 url={url} error={ex.Message}");
                return false;
            }
        }

        internal static void Write(string url, byte[]? bytes)
        {
            if (string.IsNullOrWhiteSpace(url) || bytes == null || bytes.Length == 0 || bytes.Length > MaxFileBytes) return;
            try
            {
                var dir = DirectoryPath;
                Directory.CreateDirectory(dir);
                var path = PathFor(url);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存写入 url={url} bytes={bytes.Length} path={path}");
                if (Interlocked.Increment(ref _writesSincePrune) % PruneEveryWrites == 0)
                    Prune();
            }
            catch (Exception ex)
            {
                // Best effort: a full or read-only disk must never break poster loading.
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存写入失败 url={url} bytes={bytes.Length} error={ex.Message}");
            }
        }

        internal static void Clear()
        {
            try
            {
                var dir = DirectoryPath;
                if (!Directory.Exists(dir)) return;
                foreach (var file in Directory.EnumerateFiles(dir, "*.img"))
                {
                    try { File.Delete(file); } catch { }
                }
                foreach (var file in Directory.EnumerateFiles(dir, "*.tmp"))
                {
                    try { File.Delete(file); } catch { }
                }
                LibmpvIptvClient.Diagnostics.Logger.Info($"[Vod] 海报磁盘缓存已清空 path={dir}");
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存清理失败 error={ex.Message}");
            }
        }

        static void Prune()
        {
            if (Interlocked.Exchange(ref _pruneGate, 1) == 1) return;
            try
            {
                var dir = DirectoryPath;
                if (!Directory.Exists(dir)) return;
                var files = new DirectoryInfo(dir).GetFiles("*.img");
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
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存清理 path={dir} removed={removed} removedBytes={removedBytes} bytesBefore={totalBefore} bytesAfter={total}");
            }
            catch (Exception ex)
            {
                LibmpvIptvClient.Diagnostics.Logger.Debug($"[Vod] 海报磁盘缓存清理失败 error={ex.Message}");
            }
            finally { Interlocked.Exchange(ref _pruneGate, 0); }
        }

        static string Hash(string url)
        {
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(url));
            return Convert.ToHexString(digest).ToLowerInvariant();
        }

        /// <summary>Content type from magic bytes; null when the payload is not a recognised image.</summary>
        internal static string? SniffContentType(byte[]? bytes)
        {
            if (bytes == null || bytes.Length < 12) return null;
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "image/jpeg";
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return "image/png";
            if (bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F') return "image/gif";
            if (bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
                && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
                return "image/webp";
            if (bytes[0] == (byte)'B' && bytes[1] == (byte)'M') return "image/bmp";
            if (bytes.Length >= 16 && bytes[4] == (byte)'f' && bytes[5] == (byte)'t' && bytes[6] == (byte)'y' && bytes[7] == (byte)'p'
                && bytes[8] == (byte)'a' && bytes[9] == (byte)'v' && bytes[10] == (byte)'i'
                && (bytes[11] == (byte)'f' || bytes[11] == (byte)'s'))
                return "image/avif";
            return null;
        }
    }
}
