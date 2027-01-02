using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;
using System.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public class LogoCacheService
    {
        private static readonly Lazy<LogoCacheService> _lazy = new Lazy<LogoCacheService>(() => new LogoCacheService());
        public static LogoCacheService Instance => _lazy.Value;

        /// <summary>Concurrent downloads during the warmup pass (keeps a huge playlist from firing one
        /// request per channel at the same moment).</summary>
        const int WarmupConcurrency = 8;
        private readonly HttpClient _http = HttpClientService.Instance.Client;

        /// <summary>Directory holding the cached logo files. Exposed so callers can restrict what may be
        /// served from it (the WebRemote /logo/ endpoint).</summary>
        public string CacheDirectory => CacheDir;

        private string CacheDir
        {
            get
            {
                var custom = AppSettings.Current?.Logo?.CacheDir;
                if (!string.IsNullOrWhiteSpace(custom)) return custom;
                string exeDir = "";
                try { exeDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule?.FileName ?? "") ?? ""; } catch { }
                if (string.IsNullOrWhiteSpace(exeDir))
                {
                    try { exeDir = AppContext.BaseDirectory; } catch { }
                }
                return Path.Combine(exeDir, "logo-cache");
            }
        }
        private TimeSpan Ttl => TimeSpan.FromHours(Math.Max(1, AppSettings.Current?.Logo?.CacheTtlHours ?? 24));
        private long MaxBytes => Math.Max(50, AppSettings.Current?.Logo?.CacheMaxMiB ?? 200) * 1024L * 1024L;
        private const string NegExt = ".neg";

        public string? GetCachedPath(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                Logger.Debug("[Logo] 缓存查询跳过 reason=empty-url");
                return null;
            }
            var hash = Sha1(url);
            var dir = CacheDir;
            if (!Directory.Exists(dir))
            {
                Logger.Debug("[Logo] 缓存查询未命中 reason=no-cache-dir");
                return null;
            }

            try
            {
                var ext = GetExtensionFromUrl(url);
                var hashPath = Path.Combine(dir, hash + ext);
                if (File.Exists(hashPath))
                {
                    var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(hashPath);
                    if (age < Ttl)
                    {
                        Logger.Debug($"[Logo] 缓存命中 url={url} level=hash age={age.TotalHours:F1}h ttl={Ttl.TotalHours:F0}h");
                        return hashPath;
                    }
                }

                // The stored file may carry a different extension than the url, so the name is matched
                // without it - which is also why the negative marker (<sha1>.neg) used to be handed out as
                // if it were the logo: the web remote then asked the player for a file that is not an image.
                var found = FindCachedFile(dir, hash, Ttl);
                if (!string.IsNullOrEmpty(found))
                {
                    Logger.Debug($"[Logo] 缓存命中 url={url} level=fallback file={Path.GetFileName(found)}");
                    return found;
                }
                Logger.Debug($"[Logo] 缓存未命中 url={url}");
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Logo] 缓存查询异常 url={url} error={ex.GetType().Name} message={ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// Looks for a cached logo of <paramref name="hash"/> in <paramref name="dir"/>, ignoring the
        /// extension of the stored file but never returning the negative marker or an expired entry.
        /// </summary>
        internal static string? FindCachedFile(string dir, string hash, TimeSpan ttl)
        {
            try
            {
                foreach (var file in Directory.GetFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    if (Path.GetFileName(file).StartsWith(".")) continue;
                    if (!IsUsableLogoFile(file)) continue;
                    if (!Path.GetFileNameWithoutExtension(file).Equals(hash, StringComparison.OrdinalIgnoreCase)) continue;
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) >= ttl) continue;
                    return file;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// True when a cached file may be shown as a logo. The negative marker next to the images records
        /// that a logo could not be downloaded; it is not an image and must never be served or decoded.
        /// </summary>
        internal static bool IsUsableLogoFile(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            return !Path.GetExtension(path).Equals(NegExt, StringComparison.OrdinalIgnoreCase);
        }

        public async Task<string?> GetLogoPathAsync(string channelName, string logoUrl)
        {
            if (AppSettings.Current?.Logo?.EnableCache != true)
            {
                Logger.Debug("[Logo] 缓存未启用，跳过台标缓存查找");
                return null;
            }
            if (string.IsNullOrWhiteSpace(logoUrl))
            {
                Logger.Debug("[Logo] 台标地址为空，跳过");
                return null;
            }

            var dir = EnsureCacheDir();
            if (string.IsNullOrWhiteSpace(dir))
            {
                Logger.Debug("[Logo] 缓存目录不可用，跳过台标缓存查找");
                return null;
            }

            if (IsNegative(logoUrl))
            {
                Logger.Debug($"[Logo] 负缓存命中 url={logoUrl}");
                return null;
            }

            var hash = Sha1(logoUrl);
            var ext = GetExtensionFromUrl(logoUrl);
            var hashPath = Path.Combine(dir, hash + ext);

            if (File.Exists(hashPath))
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(hashPath);
                if (age < Ttl)
                {
                    Logger.Debug($"[Logo] 缓存命中 url={logoUrl} level=hash age={age.TotalHours:F1}h ttl={Ttl.TotalHours:F0}h");
                    return hashPath;
                }
            }

            if (!string.IsNullOrWhiteSpace(channelName))
            {
                var sanitized = SanitizeFileName(channelName);
                var namePath = Path.Combine(dir, sanitized + ext);

                if (File.Exists(namePath))
                {
                    var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(namePath);
                    if (age < Ttl)
                    {
                        Logger.Debug($"[Logo] 备选命中 url={logoUrl} level=name name={channelName} age={age.TotalHours:F1}h ttl={Ttl.TotalHours:F0}h");
                        return namePath;
                    }
                }
            }

            Logger.Debug($"[Logo] 缓存未命中 name={channelName}，开始下载");
            return await DownloadLogoAsync(logoUrl, channelName, dir);
        }

        private async Task<string?> DownloadLogoAsync(string url, string channelName, string dir)
        {
            var tmp = Path.Combine(dir, ".dl_" + Guid.NewGuid().ToString("N"));
            var sw = Stopwatch.StartNew();
            long downloadedBytes = 0;
            int httpStatus = 0;
            try
            {
                using (var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        try { Logger.Warn($"[Logo] 台标下载失败 url={url} status={(int)resp.StatusCode} elapsed={sw.ElapsedMilliseconds}ms"); } catch { }
                        MarkNegative(url);
                        return null;
                    }
                    using (var fs = File.Create(tmp))
                    {
                        await resp.Content.CopyToAsync(fs);
                        downloadedBytes = fs.Length;
                    }
                    httpStatus = (int)resp.StatusCode;
                }

                var hash = Sha1(url);
                var ext = GetExtensionFromUrl(url);
                string targetPath;

                if (!string.IsNullOrWhiteSpace(channelName))
                {
                    var sanitized = SanitizeFileName(channelName);
                    var namePath = Path.Combine(dir, sanitized + ext);
                    if (!File.Exists(namePath))
                    {
                        targetPath = namePath;
                    }
                    else
                    {
                        var existingHash = HashFile(namePath);
                        if (existingHash == hash)
                        {
                            targetPath = namePath;
                        }
                        else
                        {
                            targetPath = Path.Combine(dir, hash + ext);
                        }
                    }
                }
                else
                {
                    targetPath = Path.Combine(dir, hash + ext);
                }

                if (File.Exists(targetPath) && !targetPath.Equals(tmp)) File.Delete(targetPath);
                if (!tmp.Equals(targetPath)) File.Move(tmp, targetPath);
                _ = Task.Run(() => TryCleanup()); // NEW-16: TryCleanup has internal try-catch
                try { Logger.Debug($"[Logo] 台标下载完成 url={url} status={httpStatus} bytes={downloadedBytes} elapsed={sw.ElapsedMilliseconds}ms"); } catch { }
                return targetPath;
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[Logo] 台标下载异常 url={url} error={ex.GetType().Name} message={ex.Message} elapsed={sw.ElapsedMilliseconds}ms"); } catch { }
                MarkNegative(url);
            }
            finally
            {
                if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
            }
            return null;
        }

        public async Task WarmupAndSwapAsync(IEnumerable<Channel> list)
        {
            var sw = Stopwatch.StartNew();
            var enableCache = AppSettings.Current?.Logo?.EnableCache;
            if (enableCache != true)
            {
                try { Logger.Debug($"[Logo] 预热跳过 reason=cache-disabled enableCache={enableCache}"); } catch { }
                return;
            }
            var total = list.Count();
            try { Logger.Debug($"[Logo] 预热开始 channels={total} concurrency={WarmupConcurrency}"); } catch { }
            int ok = 0, fail = 0, attempted = 0;
            var tasks = new List<Task>();
            // Bound the fan-out: a large playlist used to start one request per channel at once, which
            // floods the connection pool and gets the logo host to rate limit or block us.
            using var gate = new SemaphoreSlim(WarmupConcurrency, WarmupConcurrency);
            foreach (var ch in list)
            {
                var logo = ch?.Logo ?? "";
                if (string.IsNullOrWhiteSpace(logo)) continue;
                attempted++;
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var local = await GetLogoPathAsync(ch.Name, logo);

                        // The templated url may use a name variant the repository does not ship; walk the
                        // alternates (cleaned name first, raw name last) before giving up.
                        if (string.IsNullOrWhiteSpace(local) && ch.LogoAlternates != null && ch.LogoAlternates.Count > 0)
                        {
                            foreach (var alt in ch.LogoAlternates.ToList())
                            {
                                if (string.IsNullOrWhiteSpace(alt)) continue;
                                local = await GetLogoPathAsync(ch.Name, alt);
                                if (!string.IsNullOrWhiteSpace(local)) break;
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(local))
                        {
                            System.Threading.Interlocked.Increment(ref ok);
                            try
                            {
                                // BeginInvoke: this runs on a download thread and must not wait for the UI
                                // thread (the old Invoke blocked it on every single successful logo).
                                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                                if (dispatcher != null) dispatcher.BeginInvoke(new Action(() => ch.Logo = local));
                            }
                            catch (Exception ex)
                            {
                                try { Logger.Debug($"[Logo] 台标回写UI失败 channel={ch.Name} error={ex.GetType().Name}"); } catch { }
                            }
                        }
                        else
                        {
                            System.Threading.Interlocked.Increment(ref fail);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Threading.Interlocked.Increment(ref fail);
                        try { Logger.Debug($"[Logo] 预热单条异常 channel={ch.Name} error={ex.GetType().Name} message={ex.Message}"); } catch { }
                    }
                    finally { gate.Release(); }
                }));
            }
            try { await Task.WhenAll(tasks); } catch (Exception ex) { try { Logger.Debug($"[Logo] 预热等待异常 error={ex.GetType().Name} message={ex.Message}"); } catch { } }
            try
            {
                if (fail > 0)
                    Logger.Warn($"[Logo] 台标预热失败汇总 failed={fail} ok={ok} attempted={attempted} elapsed={sw.ElapsedMilliseconds}ms");
                Logger.Info($"[Logo] 预热完成 channels={total} attempted={attempted} ok={ok} failed={fail} elapsed={sw.ElapsedMilliseconds}ms");
            }
            catch { }
        }

        private string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name);
            foreach (var c in invalid)
            {
                sb.Replace(c, '_');
            }
            var sanitized = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(sanitized)) return Sha1(name).Substring(0, 12);
            return sanitized;
        }

        private string GetExtensionFromUrl(string url)
        {
            try
            {
                var uri = new Uri(url);
                var ext = Path.GetExtension(uri.AbsolutePath);
                if (!string.IsNullOrWhiteSpace(ext) && ext.Length <= 5) return ext.ToLower();
                if (url.Contains(".png", StringComparison.OrdinalIgnoreCase)) return ".png";
                if (url.Contains(".jpg", StringComparison.OrdinalIgnoreCase)) return ".jpg";
                if (url.Contains(".jpeg", StringComparison.OrdinalIgnoreCase)) return ".jpg";
                if (url.Contains(".gif", StringComparison.OrdinalIgnoreCase)) return ".gif";
                if (url.Contains(".webp", StringComparison.OrdinalIgnoreCase)) return ".png";
            }
            catch { }
            return ".png";
        }

        private string HashFile(string path)
        {
            try
            {
                using var sha1 = SHA1.Create();
                using var fs = File.OpenRead(path);
                var hash = sha1.ComputeHash(fs);
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
            catch { return ""; }
        }

        private static readonly TimeSpan NegTtl = TimeSpan.FromMinutes(2);

        private static bool IsPrivateOrLocalUrl(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && RegistryProxyProvider.IsPrivateOrLocalUri(uri);
        }

        public bool IsNegative(string url)
        {
            try
            {
                var dir = EnsureCacheDir();
                var marker = Path.Combine(dir, Sha1(url) + NegExt);
                if (IsPrivateOrLocalUrl(url))
                {
                    if (File.Exists(marker))
                    {
                        try { File.Delete(marker); } catch { }
                    }
                    return false;
                }
                if (File.Exists(marker))
                {
                    var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(marker);
                    if (age < NegTtl) return true;
                    try { File.Delete(marker); } catch { }
                }
            }
            catch { }
            return false;
        }

        public void MarkNegative(string url)
        {
            if (IsPrivateOrLocalUrl(url)) return;
            try
            {
                var dir = EnsureCacheDir();
                var marker = Path.Combine(dir, Sha1(url) + NegExt);
                File.WriteAllText(marker, "neg");
            }
            catch { }
        }

        private string EnsureCacheDir()
        {
            var dir = CacheDir;
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".probe");
                using (File.Create(probe)) { }
                File.Delete(probe);
                return dir;
            }
            catch (UnauthorizedAccessException)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(AppSettings.Current?.Logo?.CacheDir))
                    {
                        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SrcBox", "logo-cache");
                        Directory.CreateDirectory(fallback);
                        AppSettings.Current.Logo.CacheDir = fallback;
                        AppSettings.Current.Save();
                        try { Logger.Warn($"[Logo] 缓存目录已切换 path={fallback} reason=unauthorized"); } catch { }
                        return fallback;
                    }
                }
                catch (Exception ex)
                {
                    try { Logger.Debug($"[Logo] 缓存目录切换失败 error={ex.GetType().Name} message={ex.Message}"); } catch { }
                }
            }
            catch (Exception ex)
            {
                try { Logger.Debug($"[Logo] 缓存目录不可用 path={dir} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            return dir;
        }

        private void TryCleanup()
        {
            try
            {
                if (!Directory.Exists(CacheDir)) return;
                var files = new DirectoryInfo(CacheDir).GetFiles("*", SearchOption.TopDirectoryOnly)
                    .Where(f => f.Extension.ToLower() != NegExt)
                    .ToArray();
                long total = 0;
                foreach (var f in files) total += f.Length;
                if (total <= MaxBytes) return;
                Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                foreach (var f in files)
                {
                    if (total <= MaxBytes) break;
                    try
                    {
                        total -= f.Length;
                        f.Delete();
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static string Sha1(string s)
        {
            using var sha1 = SHA1.Create();
            var bytes = sha1.ComputeHash(Encoding.UTF8.GetBytes(s));
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }
    }
}
