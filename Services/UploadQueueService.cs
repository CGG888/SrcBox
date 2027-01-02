using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public class UploadQueueService
    {
        public static UploadQueueService Instance { get; } = new UploadQueueService();
            public static event Action<string>? OnUploaded; // remoteDir
        readonly object _lock = new object();
        readonly List<UploadItem> _items = new List<UploadItem>();
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _notified = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        SemaphoreSlim _sem = new SemaphoreSlim(1, 64);
        volatile bool _running = false;
        int _maxConcurrency = 1;
        int _maxRetry = 3;
        int _backoffMs = 1000;
        int _maxKBps = 0;
        string QueueFile => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "upload_queue.json");
        /// <summary>Last WebDAV configuration used, so an explicit Retry can restart the consumer
        /// without the caller having to pass the configuration again.</summary>
        LibmpvIptvClient.WebDavConfig? _lastWebDav;
        // NEW-11: Fire-and-forget async save to avoid blocking lock with sync I/O
        volatile bool _dirty = false;
        readonly SemaphoreSlim _saveLock = new(1, 1);

        UploadQueueService() { Load(); }

        public void Configure(int maxConcurrency, int maxRetry, int backoffMs, int maxKBps)
        {
            _maxConcurrency = Math.Max(1, maxConcurrency);
            _maxRetry = Math.Max(0, maxRetry);
            _backoffMs = Math.Max(100, backoffMs);
            _maxKBps = Math.Max(0, maxKBps);
            _sem = new SemaphoreSlim(_maxConcurrency, _maxConcurrency);
            try { Logger.Debug($"[WebDAV] 上传队列已配置 concurrency={_maxConcurrency} retry={_maxRetry} backoffMs={_backoffMs} maxKBps={_maxKBps}"); } catch { }
        }

        public bool Enqueue(string localPath, string remoteDir, string fileName, LibmpvIptvClient.WebDavConfig wd, bool deleteLocalOnSuccess = false, string? remoteTempUrl = null, string? logoPath = null)
        {
            if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
            {
                try { Logger.Warn($"[WebDAV] 上传入队失败：文件不存在 local={localPath ?? ""} remoteDir={remoteDir} fileName={fileName}"); } catch { }
                return false;
            }
            var item = new UploadItem
            {
                Id = Guid.NewGuid().ToString("N"),
                LocalPath = localPath,
                RemoteDir = remoteDir,
                FileName = fileName,
                Attempts = 0,
                Status = "pending",
                CreatedUtc = DateTime.UtcNow,
                DeleteLocalOnSuccess = deleteLocalOnSuccess,
                RemoteTempUrl = remoteTempUrl ?? "",
                LogoPath = logoPath ?? ""
            };
            lock (_lock)
            {
                _items.Add(item);
                _dirty = true;
            }
            try { Logger.Info($"[WebDAV] 上传已入队 id={item.Id} file={fileName} local={localPath} size={new FileInfo(localPath).Length} remoteDir={remoteDir} baseUrl={wd.BaseUrl} deleteLocalOnSuccess={deleteLocalOnSuccess} tempUrl={remoteTempUrl ?? ""}"); } catch { }
            _ = TrySaveAsync(); // non-blocking async save
            _lastWebDav = wd;
            _ = RunAsync(wd);
            return true;
        }
        public List<UploadItem> GetSnapshot()
        {
            lock (_lock)
            {
                return _items.Select(x => new UploadItem
                {
                    Id = x.Id,
                    LocalPath = x.LocalPath,
                    RemoteDir = x.RemoteDir,
                    FileName = x.FileName,
                    Attempts = x.Attempts,
                    Status = x.Status,
                    CreatedUtc = x.CreatedUtc,
                    CompletedUtc = x.CompletedUtc,
                    Error = x.Error,
                    DeleteLocalOnSuccess = x.DeleteLocalOnSuccess
                }).ToList();
            }
        }
        public void Retry(string id)
        {
            bool needSave = false;
            string retryFile = "";
            string retryDir = "";
            lock (_lock)
            {
                var it = _items.FirstOrDefault(i => i.Id == id);
                if (it != null)
                {
                    retryFile = it.FileName;
                    retryDir = it.RemoteDir;
                    it.Status = "pending";
                    it.Error = null;
                    // An explicit retry gets the full attempt budget back, otherwise an item that already
                    // burned through its retries would be skipped by the scheduler.
                    it.Attempts = 0;
                    needSave = true;
                }
            }
            if (needSave)
            {
                _dirty = true;
                _ = TrySaveAsync();

                // The consumer only runs while something starts it, so a manual retry has to restart it:
                // previously the item stayed "pending" until a new file was enqueued or the app restarted.
                try { Logger.Info($"[WebDAV] 手动重试上传 id={id} file={retryFile} remoteDir={retryDir} attempts=0 status=pending"); } catch { }
                _ = RunAsync(_lastWebDav);
            }
            else
            {
                try { Logger.Warn($"[WebDAV] 重试失败：未找到上传任务 id={id}"); } catch { }
            }
        }
        public void Remove(string id)
        {
            bool needSave = false;
            bool removed = false;
            lock (_lock)
            {
                removed = _items.RemoveAll(i => i.Id == id) > 0;
                needSave = true;
            }
            if (needSave) { _dirty = true; _ = TrySaveAsync(); }
            if (removed)
                try { Logger.Info($"[WebDAV] 已移除上传任务 id={id}"); } catch { }
            else
                try { Logger.Debug($"[WebDAV] 移除上传任务被忽略：未找到 id={id}"); } catch { }
        }

        async Task RunAsync(LibmpvIptvClient.WebDavConfig? wd)
        {
            wd ??= AppSettings.Current?.WebDav;
            if (wd == null)
            {
                try { Logger.Warn($"[WebDAV] 未配置 WebDAV，上传队列无法开始"); } catch { }
                return;
            }
            if (_running)
            {
                try { Logger.Debug($"[WebDAV] 上传队列消费者已在运行，跳过本次启动 baseUrl={wd.BaseUrl}"); } catch { }
                return;
            }
            _running = true;
            try { Logger.Debug($"[WebDAV] 上传队列消费者启动 baseUrl={wd.BaseUrl} maxConcurrency={_maxConcurrency} maxRetry={_maxRetry} backoffMs={_backoffMs} maxKBps={_maxKBps}"); } catch { }
            try
            {
                while (true)
                {
                    UploadItem? next = null;
                    bool needSave = false;
                    lock (_lock)
                    {
                        next = _items.FirstOrDefault(i => i.Status == "pending" || (i.Status == "failed" && i.Attempts <= _maxRetry));
                        if (next != null)
                        {
                            next.Status = "running"; // 立即占位，避免并发挑中同一项
                            needSave = true;
                        }
                    }
                    if (next == null)
                    {
                        try { Logger.Debug("[WebDAV] 上传队列没有待处理任务，消费者退出"); } catch { }
                        break;
                    }
                    if (needSave) Save();
                    try { Logger.Debug($"[WebDAV] 调度上传任务 id={next.Id} file={next.FileName} local={next.LocalPath} remoteDir={next.RemoteDir} attempts={next.Attempts} maxRetry={_maxRetry}"); } catch { }
                    await _sem.WaitAsync();
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await ProcessItem(next, wd);
                        }
                        finally
                        {
                            _sem.Release();
                        }
                    });
                }
            }
            finally
            {
                _running = false;
                try { Logger.Debug("[WebDAV] 上传队列消费者结束"); } catch { }
            }
        }

        async Task ProcessItem(UploadItem it, LibmpvIptvClient.WebDavConfig wd)
        {
            // 状态已在调度时标为 running
            var cli = new LibmpvIptvClient.Services.WebDavClient(wd);
            var url = cli.Combine(it.RemoteDir.TrimEnd('/') + "/" + it.FileName);
            var elapsedMs = 0L;
            try { Logger.Info($"[WebDAV] 开始上传 file={it.FileName} local={it.LocalPath} url={url} remoteDir={it.RemoteDir} maxKBps={_maxKBps} maxRetry={_maxRetry} localExists={File.Exists(it.LocalPath)}"); } catch { }
            try
            {
                var dirOk = await cli.EnsureCollectionAsync(it.RemoteDir);
                if (!dirOk)
                    try { Logger.Warn($"[WebDAV] 创建远程目录失败 file={it.FileName} remoteDir={it.RemoteDir} url={url}"); } catch { }
            }
            catch (Exception cex)
            {
                try { Logger.Warn($"[WebDAV] 创建远程目录异常 file={it.FileName} remoteDir={it.RemoteDir} error={cex.GetType().Name} message={cex.Message}"); } catch { }
            }
            bool ok = false;
            Exception? ex = null;
            for (; it.Attempts <= _maxRetry; it.Attempts++)
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    try { Logger.Debug($"[WebDAV] 上传尝试 file={it.FileName} url={url} attempt={it.Attempts + 1}/{_maxRetry + 1}"); } catch { }
                    ok = await cli.PutFileAsync(url, it.LocalPath, "video/MP2T", _maxKBps);
                    sw.Stop();
                    if (ok) elapsedMs = sw.ElapsedMilliseconds;
                    try { Logger.Debug($"[WebDAV] 上传尝试结果 file={it.FileName} url={url} attempt={it.Attempts + 1}/{_maxRetry + 1} outcome={(ok ? "ok" : "failed")} elapsed={sw.ElapsedMilliseconds}ms"); } catch { }
                    if (ok) break;
                }
                catch (Exception e)
                {
                    ex = e;
                    try { Logger.Debug($"[WebDAV] 上传尝试异常 file={it.FileName} url={url} attempt={it.Attempts + 1}/{_maxRetry + 1} error={e.GetType().Name} message={e.Message}"); } catch { }
                }
                if (it.Attempts < _maxRetry)
                    try { Logger.Debug($"[WebDAV] 上传失败将重试 file={it.FileName} url={url} nextAttempt={it.Attempts + 2}/{_maxRetry + 1} backoffMs={_backoffMs * (int)Math.Pow(2, Math.Min(6, it.Attempts))}"); } catch { }
                await Task.Delay(_backoffMs * (int)Math.Pow(2, Math.Min(6, it.Attempts)));
            }
            it.Status = ok ? "done" : "failed";
            it.CompletedUtc = ok ? DateTime.UtcNow : null;
            it.Error = ok ? null : (ex?.Message ?? "upload failed");
            _dirty = true;
            _ = TrySaveAsync();
            if (ok)
                try { Logger.Info($"[WebDAV] 上传成功 file={it.FileName} url={url} local={it.LocalPath} elapsed={elapsedMs}ms size={FormatSize(new FileInfo(it.LocalPath).Length)}"); } catch { }
            if (!ok)
            {
                try
                {
                    var channel = ChannelFromRemoteDir(it.RemoteDir);
                    try { Logger.Error($"[WebDAV] 上传失败 file={it.FileName} local={it.LocalPath} url={url} attempts={it.Attempts + 1} error={it.Error}"); } catch { }
                    ToastService.ShowSimple(ToastKind.UploadFailed, channel, it.Error, it.LogoPath, 10000);
                }
                catch { }
            }
            // 上传 sidecar（同名 .json）
            if (ok)
            {
                try
                {
                    var sideLocal = Path.ChangeExtension(it.LocalPath, ".json");
                    if (File.Exists(sideLocal))
                    {
                        var cli2 = new LibmpvIptvClient.Services.WebDavClient(wd);
                        var sideRemote = cli2.Combine(it.RemoteDir.TrimEnd('/') + "/" + Path.ChangeExtension(it.FileName, ".json"));
                        var sideOk = false;
                        try { sideOk = await cli2.PutFileAsync(sideRemote, sideLocal, "application/json", _maxKBps); }
                        catch (Exception sex)
                        {
                            try { Logger.Warn($"[WebDAV] 上传元数据 sidecar 异常 file={it.FileName} url={sideRemote} error={sex.GetType().Name} message={sex.Message}"); } catch { }
                        }
                        try { Logger.Debug($"[WebDAV] 上传元数据 sidecar file={it.FileName} url={sideRemote} ok={sideOk}"); } catch { }
                        if (!sideOk)
                            try { Logger.Warn($"[WebDAV] 上传元数据 sidecar 失败 file={it.FileName} url={sideRemote}"); } catch { }
                    }
                }
                catch (Exception sideEx)
                {
                    try { Logger.Warn($"[WebDAV] 准备上传元数据 sidecar 失败 file={it.FileName} local={it.LocalPath} error={sideEx.GetType().Name} message={sideEx.Message}"); } catch { }
                }
            }
            if (ok && it.DeleteLocalOnSuccess)
            {
                var deleted = false;
                for (int i = 0; i < 3 && !deleted; i++)
                {
                    try
                    {
                        if (File.Exists(it.LocalPath))
                        {
                            File.Delete(it.LocalPath);
                            deleted = !File.Exists(it.LocalPath);
                        }
                        else deleted = true;
                    }
                    catch
                    {
                        await Task.Delay(300 * (i + 1));
                    }
                }
                if (deleted)
                    try { Logger.Info($"[WebDAV] 上传成功后已删除本地录制 file={it.FileName} local={it.LocalPath}"); } catch { }
                else
                    try { Logger.Warn($"[WebDAV] 上传成功但删除本地录制失败 file={it.FileName} local={it.LocalPath}"); } catch { }
            }
            // dual_realtime 残留 .part 清理
            if (ok && !string.IsNullOrWhiteSpace(it.RemoteTempUrl))
            {
                var tempDeleted = false;
                try { tempDeleted = await cli.DeleteAsync(it.RemoteTempUrl); }
                catch (Exception tex)
                {
                    try { Logger.Warn($"[WebDAV] 清理远程临时文件异常 url={it.RemoteTempUrl} error={tex.GetType().Name} message={tex.Message}"); } catch { }
                }
                if (tempDeleted)
                    try { Logger.Debug($"[WebDAV] 已清理远程临时文件 url={it.RemoteTempUrl}"); } catch { }
                else
                    try { Logger.Warn($"[WebDAV] 清理远程临时文件失败 url={it.RemoteTempUrl}"); } catch { }
            }
            // 所有附属动作完成后再广播刷新事件
            if (ok)
            {
                try { OnUploaded?.Invoke(it.RemoteDir); } catch { }
                try { Logger.Debug($"[WebDAV] 已广播上传完成刷新 remoteDir={it.RemoteDir} file={it.FileName}"); } catch { }
            }
            try
            {
                if (ok)
                {
                    var now = DateTime.UtcNow;
                    var last = _notified.GetOrAdd(url, now.AddMinutes(-10));
                    if ((now - last).TotalSeconds > 2)
                    {
                        string? subtitle = null;
                        try
                        {
                            var side = Path.ChangeExtension(it.LocalPath, ".json");
                            if (File.Exists(side))
                            {
                                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(side));
                                if (doc.RootElement.TryGetProperty("title", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String)
                                    subtitle = t.GetString();
                            }
                        }
                        catch { }
                        if (string.IsNullOrWhiteSpace(subtitle)) subtitle = Path.GetFileNameWithoutExtension(it.FileName);
                        // 标题改为频道名（从 RemoteDir 取末级目录名）
                        string titleChan = ChannelFromRemoteDir(it.RemoteDir);
                        LibmpvIptvClient.Services.ToastService.ShowSimple(LibmpvIptvClient.Services.ToastKind.UploadSuccess, titleChan, subtitle, it.LogoPath, 10000);
                        _notified[url] = now;
                        try { Logger.Debug($"[WebDAV] 已显示上传成功提示 file={it.FileName} url={url} title={titleChan} subtitle={subtitle}"); } catch { }
                    }
                }
            }
            catch (Exception tex)
            {
                try { Logger.Warn($"[WebDAV] 上传成功提示处理失败 file={it.FileName} url={url} error={tex.GetType().Name} message={tex.Message}"); } catch { }
            }
        }
        static string ChannelFromRemoteDir(string? remoteDir)
        {
            try
            {
                var parts = (remoteDir ?? "").TrimEnd('/', '\\').Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) return Uri.UnescapeDataString(parts.Last());
            }
            catch { }
            return "SrcBox";
        }
        static string FormatSize(long bytes)
        {
            try
            {
                const long KB = 1024, MB = 1024 * 1024, GB = 1024 * 1024 * 1024;
                if (bytes >= GB) return (bytes / (double)GB).ToString("0.00") + " GB";
                if (bytes >= MB) return (bytes / (double)MB).ToString("0.00") + " MB";
                if (bytes >= KB) return (bytes / (double)KB).ToString("0") + " KB";
                return bytes + " B";
            }
            catch { return bytes.ToString(); }
        }
        static string FormatDuration(long ms)
        {
            try
            {
                if (ms <= 0) return "0.0s";
                return (ms / 1000.0).ToString("0.0") + "s";
            }
            catch { return ms + "ms"; }
        }

        void Save()
        {
            try
            {
                var json = JsonSerializer.Serialize(_items);
                File.WriteAllText(QueueFile, json);
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[WebDAV] 保存上传队列失败 file={QueueFile} count={_items.Count} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        // NEW-11: Async save with lock-free dirty flag and single-flight pattern
        async Task TrySaveAsync()
        {
            if (!_dirty) return;
            if (!await _saveLock.WaitAsync(0).ConfigureAwait(false)) return; // another save in progress, skip
            try
            {
                // Re-check under lock
                if (!_dirty) return;
                List<UploadItem>? snapshot = null;
                lock (_lock)
                {
                    snapshot = _items.ToList();
                }
                _dirty = false;
                await Task.Run(() =>
                {
                    var json = JsonSerializer.Serialize(snapshot);
                    File.WriteAllText(QueueFile, json);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try { Logger.Warn($"[WebDAV] 异步保存上传队列失败 file={QueueFile} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
            finally
            {
                _saveLock.Release();
            }
        }
        void Load()
        {
            try
            {
                if (!File.Exists(QueueFile))
                {
                    try { Logger.Debug($"[WebDAV] 未找到上传队列文件，使用空队列 file={QueueFile}"); } catch { }
                    return;
                }
                var json = File.ReadAllText(QueueFile);
                var arr = JsonSerializer.Deserialize<List<UploadItem>>(json);
                if (arr != null)
                {
                    int resetRunning = 0;
                    foreach (var i in arr) { if (i.Status == "running") { i.Status = "failed"; resetRunning++; } }
                    _items.AddRange(arr);
                    try { Logger.Debug($"[WebDAV] 上传队列已加载 file={QueueFile} count={_items.Count} pending={_items.Count(i => i.Status == "pending")} failed={_items.Count(i => i.Status == "failed")} resetRunning={resetRunning}"); } catch { }
                }
            }
            catch (Exception ex)
            {
                // An unreadable queue file used to clear the pending uploads without any trace.
                try { Logger.Error($"[WebDAV] 读取上传队列失败 file={QueueFile} error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }

        public class UploadItem
        {
            public string Id { get; set; } = "";
            public string LocalPath { get; set; } = "";
            public string RemoteDir { get; set; } = "";
            public string FileName { get; set; } = "";
            public int Attempts { get; set; }
            public string Status { get; set; } = "pending";
            public DateTime CreatedUtc { get; set; }
            public DateTime? CompletedUtc { get; set; }
            public string? Error { get; set; }
            public bool DeleteLocalOnSuccess { get; set; }
            public string RemoteTempUrl { get; set; } = "";
            public string LogoPath { get; set; } = "";
        }
    }
}
