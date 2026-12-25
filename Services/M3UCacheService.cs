using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services;

public class M3UCacheEntry
{
    /// <summary>Bump this whenever the parsed channel shape changes (groups, logos, ...) so that
    /// caches written by an older parser are discarded instead of being served for the whole TTL.</summary>
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = 1;
    public string Url { get; set; } = "";
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public DateTime CachedAt { get; set; }
    public double CacheTtlHours { get; set; } = 24;
    public string? TvgUrl { get; set; }
}

public class M3UCacheService
{
    private static readonly Lazy<M3UCacheService> _lazy = new Lazy<M3UCacheService>(() => new M3UCacheService());
    public static M3UCacheService Instance => _lazy.Value;

    private readonly string _cacheDir;
    private readonly HttpClient _http;
    private readonly object _lock = new object();
    private readonly System.Threading.SemaphoreSlim _writeGate = new(1, 1);

    private const string CacheFileName = "m3u_cache";
    private const string MetaFileExt = ".meta";

    private M3UCacheService()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SrcBox",
            "m3u_cache"))
    {
    }

    internal M3UCacheService(string cacheDir)
    {
        _cacheDir = cacheDir;
        _http = HttpClientService.Instance.Client;

        try
        {
            if (!Directory.Exists(_cacheDir))
            {
                Directory.CreateDirectory(_cacheDir);
            }
        }
        catch { }
    }

    public string CacheDir => _cacheDir;

    private string GetCacheFilePath(string url)
    {
        var hash = GetUrlHash(url);
        return Path.Combine(_cacheDir, $"{CacheFileName}_{hash}.dat");
    }

    private string GetMetaFilePath(string url)
    {
        var hash = GetUrlHash(url);
        return Path.Combine(_cacheDir, $"{CacheFileName}_{hash}{MetaFileExt}");
    }

    private static string GetUrlHash(string url)
    {
        var bytes = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(bytes);
    }

    public async Task<(List<Channel>? channels, bool fromCache, string? tvgUrl)> LoadFromCacheAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return (null, false, null);

        var cachePath = GetCacheFilePath(url);
        var metaPath = GetMetaFilePath(url);

        try
        {
            if (!File.Exists(cachePath) || !File.Exists(metaPath))
            {
                return (null, false, null);
            }

            M3UCacheEntry? meta = null;
            try
            {
                var metaJson = await File.ReadAllTextAsync(metaPath).ConfigureAwait(false);
                meta = JsonSerializer.Deserialize<M3UCacheEntry>(metaJson);
            }
            catch
            {
                return (null, false, null);
            }

            if (meta == null) return (null, false, null);

            if (meta.SchemaVersion != M3UCacheEntry.CurrentSchemaVersion)
            {
                Logger.Info($"[M3U Cache] Schema {meta.SchemaVersion} != {M3UCacheEntry.CurrentSchemaVersion}, ignoring cache");
                return (null, false, null);
            }

            var ttl = AppSettings.Current?.M3uCacheTtlHours ?? meta.CacheTtlHours;
            bool isCacheExpired = (DateTime.Now - meta.CachedAt).TotalHours > ttl;

            // 缓存未过期：直接使用本地缓存，跳过网络验证
            if (!isCacheExpired)
            {
                try
                {
                    var data = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
                    var options = new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    };
                    var channels = JsonSerializer.Deserialize<List<Channel>>(data, options);
                    if (channels != null)
                    {
                        Logger.Info($"从缓存加载了 {channels.Count} 个频道 (TTL={ttl}h，未过期)");
                        return (channels, true, meta.TvgUrl);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[M3U Cache] Failed to deserialize cache: {ex.Message}");
                }
                return (null, false, null);
            }

            // 缓存已过期：发起 HEAD 验证
            Logger.Info($"M3U缓存已过期 (TTL={ttl}h)，验证服务器...");

            bool needRefresh = false;

            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                bool urlHasDynamicToken = url.Contains("token=", StringComparison.OrdinalIgnoreCase) ||
                                          url.Contains("time=", StringComparison.OrdinalIgnoreCase) ||
                                          url.Contains("ts=", StringComparison.OrdinalIgnoreCase) ||
                                          url.Contains("v=", StringComparison.OrdinalIgnoreCase);

                if (!urlHasDynamicToken)
                {
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Head, url);
                        // Send conditional headers so server returns 304 Not Modified if unchanged
                        if (!string.IsNullOrEmpty(meta.ETag))
                            request.Headers.IfNoneMatch.ParseAdd(meta.ETag);
                        if (!string.IsNullOrEmpty(meta.LastModified) && DateTimeOffset.TryParse(meta.LastModified, out var lmc))
                            request.Headers.IfModifiedSince = lmc;
                        using var response = await _http.SendAsync(request).ConfigureAwait(false);

                        if (response.IsSuccessStatusCode)
                        {
                            var serverEtag = response.Headers.ETag?.Tag;
                            var serverLastModified = response.Content.Headers.LastModified?.ToString();

                            // 优先使用 Last-Modified 比较（更可靠），ETag 作为备用
                            if (!string.IsNullOrEmpty(serverLastModified) && !string.Equals(meta.LastModified, serverLastModified, StringComparison.Ordinal))
                            {
                                Logger.Info("M3U缓存已修改，需要刷新");
                                needRefresh = true;
                            }
                            else if (string.IsNullOrEmpty(serverLastModified) && !string.IsNullOrEmpty(serverEtag) && !string.Equals(meta.ETag, serverEtag, StringComparison.Ordinal))
                            {
                                Logger.Info("M3U缓存ETag已变化，需要刷新");
                                needRefresh = true;
                            }
                            else
                            {
                                // 服务器内容未变，更新缓存时间后继续使用
                                meta.CachedAt = DateTime.Now;
                                var metaJson = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = false });
                                await File.WriteAllTextAsync(metaPath, metaJson).ConfigureAwait(false);
                                Logger.Info("M3U缓存验证通过，已延长TTL");

                                var data = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
                                var options = new JsonSerializerOptions
                                {
                                    PropertyNameCaseInsensitive = true
                                };
                                var channels = JsonSerializer.Deserialize<List<Channel>>(data, options);
                                if (channels != null)
                                {
                                    Logger.Info($"从缓存加载了 {channels.Count} 个频道");
                                    return (channels, true, meta.TvgUrl);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Debug($"[M3U缓存] HEAD请求失败: {ex.Message}，依赖TTL判断");
                    }
                }
                else
                {
                    Logger.Info("M3U URL包含动态参数，依赖TTL判断");
                }
            }
            else if (File.Exists(url))
            {
                var fileInfo = new FileInfo(url);
                var fileLastModified = fileInfo.LastWriteTimeUtc.ToString("O");
                if (!string.Equals(meta.LastModified, fileLastModified, StringComparison.Ordinal))
                {
                    Logger.Info("M3U本地文件已修改，需要刷新");
                    needRefresh = true;
                }
            }

            if (needRefresh)
            {
                return (null, false, null);
            }

            try
            {
                var data = await File.ReadAllBytesAsync(cachePath);
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                var channels = JsonSerializer.Deserialize<List<Channel>>(data, options);
                if (channels != null)
                {
                    Logger.Info($"从缓存加载了 {channels.Count} 个频道");
                    return (channels, true, meta.TvgUrl);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[M3U Cache] Failed to deserialize cache: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"[M3U Cache] Load failed: {ex.Message}");
        }

        return (null, false, null);
    }

    /// <summary>
    /// Reads the last complete cache regardless of its TTL. Used only as a fallback after a normal
    /// load failed to obtain a playlist; an expired or changed source must not leave the user with
    /// an empty channel list while a structurally valid previous snapshot still exists on disk.
    /// </summary>
    public async Task<(List<Channel>? channels, bool fromCache, string? tvgUrl)> LoadLastGoodCacheAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return (null, false, null);
        var cachePath = GetCacheFilePath(url);
        var metaPath = GetMetaFilePath(url);
        try
        {
            if (!File.Exists(cachePath) || !File.Exists(metaPath)) return (null, false, null);
            var meta = JsonSerializer.Deserialize<M3UCacheEntry>(
                await File.ReadAllTextAsync(metaPath).ConfigureAwait(false));
            if (meta == null || meta.SchemaVersion != M3UCacheEntry.CurrentSchemaVersion)
                return (null, false, null);

            var data = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
            var channels = JsonSerializer.Deserialize<List<Channel>>(data,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (channels == null || channels.Count == 0) return (null, false, null);

            Logger.Warn($"从过期缓存回退加载了 {channels.Count} 个频道");
            return (channels, true, meta.TvgUrl);
        }
        catch (Exception ex)
        {
            Logger.Warn($"[M3U Cache] Last-good fallback failed: {ex.Message}");
            return (null, false, null);
        }
    }

    public async Task SaveToCacheAsync(string url, List<Channel> channels, string? etag = null, string? lastModified = null, string? tvgUrl = null)
    {
        if (string.IsNullOrWhiteSpace(url) || channels == null || channels.Count == 0) return;

        var cachePath = GetCacheFilePath(url);
        var metaPath = GetMetaFilePath(url);

        try
        {
            var dir = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var options = new JsonSerializerOptions
            {
                WriteIndented = false
            };
            var data = JsonSerializer.Serialize(channels, options);
            var meta = new M3UCacheEntry
            {
                SchemaVersion = M3UCacheEntry.CurrentSchemaVersion,
                Url = url,
                ETag = etag,
                LastModified = lastModified,
                CachedAt = DateTime.Now,
                CacheTtlHours = AppSettings.Current?.M3uCacheTtlHours ?? 24,
                TvgUrl = tvgUrl
            };
            var metaJson = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = false });
            // Both cache files must never be visible half-written: a concurrent reader could then
            // fail to deserialize the playlist and drop the user back to an empty channel list.
            // Stage each file beside its target, then swap it in; the gate keeps data/meta from
            // two concurrent saves of the same URL crossing over.
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await WriteAllTextAtomicAsync(cachePath, data).ConfigureAwait(false);
                await WriteAllTextAtomicAsync(metaPath, metaJson).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }

            Logger.Info($"已保存 {channels.Count} 个频道到缓存");
        }
        catch (Exception ex)
        {
            Logger.Warn($"[M3U Cache] Save failed: {ex.Message}");
        }
    }

    static async Task WriteAllTextAtomicAsync(string path, string content)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, content, new System.Text.UTF8Encoding(false)).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public async Task<string?> GetServerETagAsync(string url)
    {
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, url);
                using var response = await _http.SendAsync(request);
                if (response.IsSuccessStatusCode)
                {
                    return response.Headers.ETag?.Tag ?? response.Content.Headers.LastModified?.ToString();
                }
            }
        }
        catch { }
        return null;
    }

    public void ClearCache()
    {
        _writeGate.Wait();
        try
        {
            lock (_lock)
            {
                try
                {
                    if (Directory.Exists(_cacheDir))
                    {
                        foreach (var file in Directory.GetFiles(_cacheDir, $"{CacheFileName}_*"))
                        {
                            try { File.Delete(file); } catch { }
                        }
                        Logger.Info("M3U缓存已清除");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[M3U Cache] Clear failed: {ex.Message}");
                }
            }
        }
        finally { _writeGate.Release(); }
    }

    public void RemoveCache(string url)
    {
        _writeGate.Wait();
        try
        {
            try
            {
                var cachePath = GetCacheFilePath(url);
                var metaPath = GetMetaFilePath(url);
                if (File.Exists(cachePath)) File.Delete(cachePath);
                if (File.Exists(metaPath)) File.Delete(metaPath);
            }
            catch { }
        }
        finally { _writeGate.Release(); }
    }
}
