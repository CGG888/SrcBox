using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        catch (Exception ex)
        {
            Logger.Debug($"[Playlist] 缓存目录创建失败 path={_cacheDir} error={ex.GetType().Name} message={ex.Message}");
        }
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
        if (string.IsNullOrWhiteSpace(url))
        {
            Logger.Debug("[Playlist] 缓存读取跳过 reason=empty-url");
            return (null, false, null);
        }

        var cachePath = GetCacheFilePath(url);
        var metaPath = GetMetaFilePath(url);

        try
        {
            if (!File.Exists(cachePath) || !File.Exists(metaPath))
            {
                Logger.Debug($"[Playlist] 缓存未命中 reason=no-cache-file data={File.Exists(cachePath)} meta={File.Exists(metaPath)}");
                return (null, false, null);
            }

            M3UCacheEntry? meta = null;
            try
            {
                var metaJson = await File.ReadAllTextAsync(metaPath).ConfigureAwait(false);
                meta = JsonSerializer.Deserialize<M3UCacheEntry>(metaJson);
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Playlist] 缓存元数据解析失败 error={ex.GetType().Name} message={ex.Message}");
                return (null, false, null);
            }

            if (meta == null)
            {
                Logger.Debug("[Playlist] 缓存未命中 reason=empty-meta");
                return (null, false, null);
            }

            if (meta.SchemaVersion != M3UCacheEntry.CurrentSchemaVersion)
            {
                Logger.Debug($"[Playlist] 缓存已忽略 reason=schema-mismatch schema={meta.SchemaVersion} expected={M3UCacheEntry.CurrentSchemaVersion}");
                return (null, false, null);
            }

            var ttl = AppSettings.Current?.M3uCacheTtlHours ?? meta.CacheTtlHours;
            var cacheAgeHours = (DateTime.Now - meta.CachedAt).TotalHours;
            bool isCacheExpired = cacheAgeHours > ttl;

            // 缓存未过期：直接使用本地缓存，跳过网络验证
            if (!isCacheExpired)
            {
                var remainingHours = Math.Max(0, ttl - cacheAgeHours);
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
                        Logger.Info($"[Playlist] 从缓存加载频道 channels={channels.Count} ttl={ttl:F1}h remaining={remainingHours:F1}h bytes={data.Length}");
                        return (channels, true, meta.TvgUrl);
                    }
                    Logger.Debug("[Playlist] 缓存未命中 reason=empty-cache-data");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Playlist] 缓存反序列化失败 error={ex.GetType().Name} message={ex.Message}");
                }
                return (null, false, null);
            }

            // 缓存已过期：发起 HEAD 验证
            Logger.Debug($"[Playlist] 缓存已过期 ttl={ttl:F1}h age={cacheAgeHours:F1}h，开始服务器校验");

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
                    var headSw = Stopwatch.StartNew();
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
                                Logger.Debug($"[Playlist] 缓存已失效 reason=last-modified-changed elapsed={headSw.ElapsedMilliseconds}ms");
                                needRefresh = true;
                            }
                            else if (string.IsNullOrEmpty(serverLastModified) && !string.IsNullOrEmpty(serverEtag) && !string.Equals(meta.ETag, serverEtag, StringComparison.Ordinal))
                            {
                                Logger.Debug($"[Playlist] 缓存已失效 reason=etag-changed elapsed={headSw.ElapsedMilliseconds}ms");
                                needRefresh = true;
                            }
                            else
                            {
                                // 服务器内容未变，更新缓存时间后继续使用
                                meta.CachedAt = DateTime.Now;
                                var metaJson = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = false });
                                await File.WriteAllTextAsync(metaPath, metaJson).ConfigureAwait(false);
                                Logger.Debug($"[Playlist] 缓存校验通过，已延长TTL ttl={ttl:F1}h elapsed={headSw.ElapsedMilliseconds}ms");

                                var data = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
                                var options = new JsonSerializerOptions
                                {
                                    PropertyNameCaseInsensitive = true
                                };
                                var channels = JsonSerializer.Deserialize<List<Channel>>(data, options);
                                if (channels != null)
                                {
                                    Logger.Info($"[Playlist] 从缓存加载频道 channels={channels.Count} ttl={ttl:F1}h remaining={ttl:F1}h bytes={data.Length}");
                                    return (channels, true, meta.TvgUrl);
                                }
                                Logger.Debug("[Playlist] 缓存未命中 reason=empty-cache-data");
                            }
                        }
                        else
                        {
                            Logger.Debug($"[Playlist] 缓存HEAD校验失败 status={(int)response.StatusCode} elapsed={headSw.ElapsedMilliseconds}ms");
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Debug($"[Playlist] 缓存HEAD校验异常 error={ex.GetType().Name} message={ex.Message} elapsed={headSw.ElapsedMilliseconds}ms");
                    }
                }
                else
                {
                    Logger.Debug("[Playlist] 缓存校验跳过 reason=dynamic-token");
                }
            }
            else if (File.Exists(url))
            {
                var fileInfo = new FileInfo(url);
                var fileLastModified = fileInfo.LastWriteTimeUtc.ToString("O");
                if (!string.Equals(meta.LastModified, fileLastModified, StringComparison.Ordinal))
                {
                    Logger.Debug("[Playlist] 缓存已失效 reason=local-file-modified");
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
                    var remainingHours = Math.Max(0, ttl - cacheAgeHours);
                    Logger.Info($"[Playlist] 从缓存加载频道 channels={channels.Count} ttl={ttl:F1}h remaining={remainingHours:F1}h bytes={data.Length}");
                    return (channels, true, meta.TvgUrl);
                }
                Logger.Debug("[Playlist] 缓存未命中 reason=empty-cache-data");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Playlist] 缓存反序列化失败 error={ex.GetType().Name} message={ex.Message}");
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"[Playlist] 缓存读取失败 error={ex.GetType().Name} message={ex.Message}");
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
        if (string.IsNullOrWhiteSpace(url))
        {
            Logger.Debug("[Playlist] 回退缓存读取跳过 reason=empty-url");
            return (null, false, null);
        }
        var cachePath = GetCacheFilePath(url);
        var metaPath = GetMetaFilePath(url);
        try
        {
            if (!File.Exists(cachePath) || !File.Exists(metaPath))
            {
                Logger.Debug("[Playlist] 回退缓存未命中 reason=no-cache-file");
                return (null, false, null);
            }
            var meta = JsonSerializer.Deserialize<M3UCacheEntry>(
                await File.ReadAllTextAsync(metaPath).ConfigureAwait(false));
            if (meta == null || meta.SchemaVersion != M3UCacheEntry.CurrentSchemaVersion)
            {
                Logger.Debug($"[Playlist] 回退缓存未命中 reason=schema-or-meta-invalid schema={meta?.SchemaVersion}");
                return (null, false, null);
            }

            var data = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
            var channels = JsonSerializer.Deserialize<List<Channel>>(data,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (channels == null || channels.Count == 0)
            {
                Logger.Debug("[Playlist] 回退缓存未命中 reason=empty-data");
                return (null, false, null);
            }

            Logger.Warn($"[Playlist] 从过期缓存回退加载频道 channels={channels.Count}");
            return (channels, true, meta.TvgUrl);
        }
        catch (Exception ex)
        {
            Logger.Warn($"[Playlist] 回退缓存读取失败 error={ex.GetType().Name} message={ex.Message}");
            return (null, false, null);
        }
    }

    public async Task SaveToCacheAsync(string url, List<Channel> channels, string? etag = null, string? lastModified = null, string? tvgUrl = null)
    {
        if (string.IsNullOrWhiteSpace(url) || channels == null || channels.Count == 0)
        {
            Logger.Debug($"[Playlist] 缓存保存跳过 reason=empty-input channels={channels?.Count ?? 0}");
            return;
        }

        var cachePath = GetCacheFilePath(url);
        var metaPath = GetMetaFilePath(url);
        var sw = Stopwatch.StartNew();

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

            Logger.Info($"[Playlist] 频道缓存已保存 channels={channels.Count} bytes={data.Length} elapsed={sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            Logger.Warn($"[Playlist] 缓存保存失败 error={ex.GetType().Name} message={ex.Message}");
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
        catch (Exception ex)
        {
            Logger.Debug($"[Playlist] 获取服务器ETag失败 error={ex.GetType().Name} message={ex.Message}");
        }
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
                        int deleted = 0;
                        foreach (var file in Directory.GetFiles(_cacheDir, $"{CacheFileName}_*"))
                        {
                            try
                            {
                                File.Delete(file);
                                deleted++;
                            }
                            catch (Exception ex)
                            {
                                Logger.Debug($"[Playlist] 缓存文件删除失败 file={Path.GetFileName(file)} error={ex.GetType().Name}");
                            }
                        }
                        Logger.Info($"[Playlist] M3U缓存已清除 dir={_cacheDir} files={deleted}");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"[Playlist] 缓存清除失败 error={ex.GetType().Name} message={ex.Message}");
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
                int removed = 0;
                if (File.Exists(cachePath)) { File.Delete(cachePath); removed++; }
                if (File.Exists(metaPath)) { File.Delete(metaPath); removed++; }
                Logger.Debug($"[Playlist] 缓存已移除 url={url} files={removed}");
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Playlist] 缓存移除失败 url={url} error={ex.GetType().Name} message={ex.Message}");
            }
        }
        finally { _writeGate.Release(); }
    }
}
