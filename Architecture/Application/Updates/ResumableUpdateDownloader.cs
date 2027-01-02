using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services;

namespace LibmpvIptvClient.Architecture.Application.Updates;

public enum UpdateDownloadStage
{
    Downloading = 0,
    Verifying = 1,
    Retrying = 2,
    SwitchingSource = 3,
    Completed = 4,
}

public sealed class UpdateDownloadRequest
{
    public UpdateChannel Channel { get; init; }
    public ReleaseInfo Release { get; init; } = new();
    public IReadOnlyList<UpdateDownloadSource> Sources { get; init; } = Array.Empty<UpdateDownloadSource>();
}

public sealed class UpdateDownloadProgress
{
    public long ReceivedBytes { get; init; }
    public long TotalBytes { get; init; }
    public double BytesPerSecond { get; init; }
    public int SourceIndex { get; init; }
    public string SourceLabel { get; init; } = "";
    public UpdateDownloadStage Stage { get; init; } = UpdateDownloadStage.Downloading;
    public string Message { get; init; } = "";
}

public sealed class UpdateDownloadResult
{
    public bool Success { get; init; }
    public bool Canceled { get; init; }
    public string ErrorMessage { get; init; } = "";
    public CompletedUpdatePackage? Package { get; init; }
}

public interface IUpdateDownloader
{
    Task<UpdateDownloadResult> DownloadAsync(UpdateDownloadRequest request, IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Resumable updater downloader. Writes a <c>.part</c> file plus self-describing metadata below the
/// package store, continues with HTTP Range requests (across pause/resume, source switches and app
/// restarts), verifies the finished file and only then renames it to the final installer name.
/// </summary>
public sealed class ResumableUpdateDownloader : IUpdateDownloader, IDisposable
{
    public const int MaxRetriesPerSource = 3;
    private const long ReserveBytes = 64L * 1024 * 1024;

    private readonly UpdatePackageStore _store;
    private readonly HttpClient _proxyClient;
    private readonly HttpClient _directClient;
    private readonly bool _ownsClients;
    private readonly Func<string, long> _freeSpace;
    private readonly Func<int, TimeSpan> _retryDelay;
    private readonly TimeSpan _readIdleTimeout;

    public ResumableUpdateDownloader(UpdatePackageStore store)
        : this(store, CreateProxyClient(), CreateDirectClient(), ownsClients: true, null, null, null)
    {
    }

    /// <summary>Test seam: injects the clients (and optionally disk space / retry delays).</summary>
    public ResumableUpdateDownloader(UpdatePackageStore store, HttpClient proxyClient, HttpClient directClient,
        bool ownsClients = false, Func<string, long>? freeSpace = null, Func<int, TimeSpan>? retryDelay = null, TimeSpan? readIdleTimeout = null)
    {
        _store = store;
        _proxyClient = proxyClient;
        _directClient = directClient;
        _ownsClients = ownsClients;
        _freeSpace = freeSpace ?? GetAvailableFreeSpace;
        _retryDelay = retryDelay ?? (attempt => TimeSpan.FromSeconds(1 << Math.Clamp(attempt, 0, 4)));
        _readIdleTimeout = readIdleTimeout ?? TimeSpan.FromSeconds(20);
    }

    public static HttpClient CreateProxyClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            Proxy = new RegistryProxyProvider(),
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SrcBox/Updater");
        return client;
    }

    public static HttpClient CreateDirectClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SrcBox/Updater");
        return client;
    }

    public async Task<UpdateDownloadResult> DownloadAsync(UpdateDownloadRequest request, IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var release = request.Release;
        var channel = request.Channel;
        var ct = cancellationToken;
        if (string.IsNullOrWhiteSpace(release.Version) || string.IsNullOrWhiteSpace(release.DownloadUrl) || request.Sources.Count == 0)
        {
            Logger.Warn($"[Update] 下载参数无效: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} url={release.DownloadUrl} sources={request.Sources.Count} outcome=failed");
            return Failure("下载地址无效");
        }

        Logger.Info($"[Update] 下载任务开始: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} file={release.FileName} url={release.DownloadUrl} sha256={release.Sha256} sources={request.Sources.Count} source_labels={string.Join(" | ", request.Sources.Select(s => s.Label))} outcome=start");

        try
        {
            // R3: a new version on this channel invalidates leftovers of older partial downloads.
            try { _store.CleanupOlderPartials(channel, release.Version); } catch (Exception ex) { Logger.Debug($"[Update] 清理旧版本断点文件失败: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} reason={ex.Message} outcome=ignored"); }

            var completed = _store.TryGetCompleted(channel, release);
            if (completed != null)
            {
                Logger.Info($"[Update] 已存在校验通过的安装包，跳过下载: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} path={completed.FilePath} size_mb={completed.SizeBytes / 1024.0 / 1024.0:0.0} outcome=reused");
                return new UpdateDownloadResult { Success = true, Package = completed };
            }

            var fileName = UpdatePackageStore.ResolveFileName(release);
            var finalPath = _store.GetFinalPath(channel, release.Version, fileName);
            var partPath = finalPath + UpdatePackageStore.PartSuffix;
            var packageDir = Path.GetDirectoryName(finalPath) ?? _store.RootDirectory;
            Directory.CreateDirectory(packageDir);

            var meta = _store.TryReadMetadata(channel, release.Version);
            if (meta == null)
            {
                // A part file without trustworthy metadata cannot be resumed safely.
                try
                {
                    if (File.Exists(partPath))
                    {
                        Logger.Warn($"[Update] 断点元数据缺失，删除不安全的临时文件并重新下载: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} path={partPath} size_bytes={PartLength(partPath)} outcome=restart");
                        File.Delete(partPath);
                    }
                }
                catch (Exception ex) { Logger.Debug($"[Update] 删除无元数据的临时文件失败: path={partPath} reason={ex.Message} outcome=ignored"); }
                meta = _store.CreateMetadata(channel, release, fileName);
            }
            else
            {
                meta.Release = UpdatePackageStore.CopyRelease(release, channel);
                var existingLength = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
                if (existingLength > 0 && meta.TotalBytes > 0 && existingLength > meta.TotalBytes)
                {
                    Logger.Warn($"[Update] 断点文件大小超过预期，删除后重新下载: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} existing_bytes={existingLength} total_bytes={meta.TotalBytes} path={partPath} outcome=restart");
                    try { File.Delete(partPath); } catch (Exception ex) { Logger.Debug($"[Update] 删除超限断点文件失败: path={partPath} reason={ex.Message} outcome=ignored"); }
                }
                _store.SaveMetadata(channel, meta);
            }
            Logger.Debug($"[Update] 断点状态已就绪: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} part_path={partPath} part_bytes={PartLength(partPath)} total_bytes={meta.TotalBytes} resume={(PartLength(partPath) > 0)}");

            string lastError = "";
            for (var sourceIndex = 0; sourceIndex < request.Sources.Count; sourceIndex++)
            {
                ct.ThrowIfCancellationRequested();
                var source = request.Sources[sourceIndex];
                var client = source.Direct ? _directClient : _proxyClient;
                Logger.Debug($"[Update] 尝试下载线路: source_index={sourceIndex} label={source.Label} url={source.Url} direct={source.Direct} part_bytes={PartLength(partPath)} total_bytes={meta.TotalBytes}");

                if (sourceIndex > 0)
                {
                    Logger.Info($"[Update] 下载线路已切换: source_index={sourceIndex} label={source.Label} url={source.Url} received_bytes={PartLength(partPath)} total_bytes={meta.TotalBytes} outcome=switched");
                    Report(progress, new UpdateDownloadProgress
                    {
                        Stage = UpdateDownloadStage.SwitchingSource,
                        SourceIndex = sourceIndex,
                        SourceLabel = source.Label,
                        ReceivedBytes = PartLength(partPath),
                        TotalBytes = meta.TotalBytes,
                        Message = source.Label,
                    });
                }

                var attempt = 0;
                while (true)
                {
                    if (ct.IsCancellationRequested)
                    {
                        Logger.Info($"[Update] 下载已取消: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} source={source.Label} received_bytes={PartLength(partPath)} total_bytes={meta.TotalBytes} outcome=cancelled");
                        return Canceled();
                    }
                    try
                    {
                        var package = await DownloadOnceAsync(client, source, channel, release, fileName, finalPath, partPath, packageDir, meta, progress, sourceIndex, ct).ConfigureAwait(false);
                        return new UpdateDownloadResult { Success = true, Package = package };
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        Logger.Info($"[Update] 下载已取消: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} source={source.Label} received_bytes={PartLength(partPath)} total_bytes={meta.TotalBytes} outcome=cancelled");
                        return Canceled();
                    }
                    catch (UpdateDownloadAbortException abort)
                    {
                        Logger.Warn($"[Update] 下载中止: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} source={source.Label} reason={abort.Message} received_bytes={PartLength(partPath)} total_bytes={meta.TotalBytes} outcome=aborted");
                        return Failure(abort.Message);
                    }
                    catch (UpdateDownloadSourceException sourceProblem)
                    {
                        lastError = sourceProblem.Message;
                        Logger.Warn($"[Update] 下载线路不可用: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} source_index={sourceIndex} label={source.Label} url={source.Url} reason={lastError} outcome=source_failed");
                        break; // next source
                    }
                    catch (Exception ex) when (IsRetryable(ex, ct))
                    {
                        lastError = ex.Message;
                        attempt++;
                        Logger.Debug($"[Update] 下载重试: attempt={attempt}/{MaxRetriesPerSource} source={source.Label} url={source.Url} received_bytes={PartLength(partPath)} total_bytes={meta.TotalBytes} reason={ex.Message} outcome=retry");
                        if (attempt > MaxRetriesPerSource) break; // next source
                        Report(progress, new UpdateDownloadProgress
                        {
                            Stage = UpdateDownloadStage.Retrying,
                            SourceIndex = sourceIndex,
                            SourceLabel = source.Label,
                            ReceivedBytes = PartLength(partPath),
                            TotalBytes = meta.TotalBytes,
                            Message = ex.Message,
                        });
                        try { await Task.Delay(_retryDelay(attempt - 1), ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return Canceled(); }
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                        Logger.Warn($"[Update] 下载线路失败: source={source.Label} url={source.Url} received_bytes={PartLength(partPath)} total_bytes={meta.TotalBytes} reason={ex.Message} outcome=source_failed");
                        break; // next source
                    }
                }
            }

            var finalError = string.IsNullOrWhiteSpace(lastError) ? ResxLocalizer.Get("Update_DownloadFailedShort", "下载失败") : lastError;
            Logger.Error($"[Update] 所有下载线路均失败: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} sources={request.Sources.Count} reason={finalError} outcome=failed");
            return Failure(finalError);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Logger.Info($"[Update] 下载任务已取消: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} outcome=cancelled");
            return Canceled();
        }
        catch (Exception ex)
        {
            Logger.Error($"[Update] 下载任务异常: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} reason={ex.Message} outcome=failed");
            return Failure(ex.Message);
        }
    }

    private async Task<CompletedUpdatePackage> DownloadOnceAsync(HttpClient client, UpdateDownloadSource source, UpdateChannel channel,
        ReleaseInfo release, string fileName, string finalPath, string partPath, string packageDir, UpdatePackageMetadata meta,
        IProgress<UpdateDownloadProgress>? progress, int sourceIndex, CancellationToken ct)
    {
        var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (existing > 0 && meta.TotalBytes > 0 && existing > meta.TotalBytes)
        {
            TryDelete(partPath);
            existing = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
        request.Headers.TryAddWithoutValidation("User-Agent", "SrcBox/Updater");
        if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
        Logger.Debug($"[Update] 发起下载请求: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} label={source.Label} url={source.Url} existing_bytes={existing} range={(existing > 0)} total_expected={meta.TotalBytes}");

        using var resp = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // The server says the requested offset is past the end. If the partial already covers the
            // whole asset, finish it; otherwise the partial is unusable and the next attempt restarts.
            if (meta.TotalBytes > 0 && existing >= meta.TotalBytes)
            {
                Logger.Info($"[Update] 服务器返回 416 且分段已完整，进入校验: version={release.Version} label={source.Label} existing_bytes={existing} total_bytes={meta.TotalBytes} outcome=verify");
                return await FinishAsync(channel, release, fileName, finalPath, partPath, meta, existing, progress, ct).ConfigureAwait(false);
            }
            Logger.Warn($"[Update] 断点位置无效，删除分段后重新下载: version={release.Version} label={source.Label} url={source.Url} existing_bytes={existing} total_bytes={meta.TotalBytes} outcome=restart");
            TryDelete(partPath);
            throw new UpdateDownloadRetryException("断点位置无效，正在重新下载");
        }

        if (!resp.IsSuccessStatusCode)
        {
            var code = (int)resp.StatusCode;
            if (code == 408 || code == 429 || code >= 500)
            {
                Logger.Debug($"[Update] 下载接口返回可重试状态: version={release.Version} label={source.Label} url={source.Url} status={code} outcome=retry");
                throw new UpdateDownloadRetryException($"HTTP {code}");
            }
            Logger.Warn($"[Update] 下载接口返回失败状态: version={release.Version} label={source.Label} url={source.Url} status={code} outcome=failed");
            throw new UpdateDownloadSourceException($"HTTP {code}");
        }

        long total;
        bool appending;
        if (resp.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = resp.Content.Headers.ContentRange;
            if (range == null || !range.From.HasValue)
            {
                Logger.Warn($"[Update] 续传响应缺少有效 Range，删除分段后重新下载: version={release.Version} label={source.Label} url={source.Url} existing_bytes={existing} outcome=restart");
                TryDelete(partPath);
                throw new UpdateDownloadRetryException("续传响应无效，正在重新下载");
            }
            if (existing > 0 && range.From.Value == existing)
            {
                appending = true;
                total = range.Length ?? resp.Content.Headers.ContentLength ?? meta.TotalBytes;
                if (range.Length.HasValue && meta.TotalBytes > 0 && meta.TotalBytes != range.Length.Value)
                {
                    Logger.Warn($"[Update] 服务器资源大小已变化，删除分段后重新下载: version={release.Version} label={source.Label} url={source.Url} total_bytes={meta.TotalBytes} remote_total={range.Length.Value} outcome=restart");
                    TryDelete(partPath);
                    throw new UpdateDownloadRetryException("服务器资源已变化，正在重新下载");
                }
                Logger.Debug($"[Update] 续传响应有效: version={release.Version} label={source.Label} range_from={range.From.Value} existing_bytes={existing} total_bytes={total} outcome=resume");
            }
            else if (range.From.Value == 0)
            {
                appending = false;
                existing = 0;
                total = range.Length ?? resp.Content.Headers.ContentLength ?? 0;
            }
            else
            {
                Logger.Warn($"[Update] 续传范围不匹配，删除分段后重新下载: version={release.Version} label={source.Label} url={source.Url} existing_bytes={existing} range_from={range.From.Value} outcome=restart");
                TryDelete(partPath);
                throw new UpdateDownloadRetryException("续传范围不匹配，正在重新下载");
            }
        }
        else
        {
            // 200 OK: either a fresh download or a server that ignored the Range header; start over.
            if (existing > 0)
                Logger.Warn($"[Update] 服务器未按 Range 返回，改为从头重新下载: version={release.Version} label={source.Label} url={source.Url} existing_bytes={existing} status={(int)resp.StatusCode} outcome=restart");
            else
                Logger.Debug($"[Update] 下载请求返回完整响应，开始全新下载: version={release.Version} label={source.Label} url={source.Url} total_bytes={resp.Content.Headers.ContentLength ?? meta.TotalBytes}");
            appending = false;
            existing = 0;
            total = resp.Content.Headers.ContentLength ?? meta.TotalBytes;
        }

        var startOffset = appending ? existing : 0;
        if (total > 0)
        {
            var needed = Math.Max(0, total - startOffset);
            var available = _freeSpace(packageDir);
            if (available != long.MaxValue && (needed > available || available - needed < ReserveBytes))
            {
                Logger.Warn($"[Update] 磁盘可用空间不足，下载中止: version={release.Version} label={source.Label} needed_bytes={needed} available_bytes={available} reserve_bytes={ReserveBytes} dir={packageDir} outcome=aborted");
                throw new UpdateDownloadAbortException(ResxLocalizer.Get("Update_InsufficientSpace", "磁盘可用空间不足，无法下载更新。"));
            }
        }

        meta.Release = UpdatePackageStore.CopyRelease(release, channel);
        if (total > 0) meta.TotalBytes = total;
        var etag = resp.Headers.ETag?.Tag;
        if (!string.IsNullOrWhiteSpace(etag)) meta.ETag = etag;
        var lastModified = resp.Content.Headers.LastModified?.ToString("R");
        if (!string.IsNullOrWhiteSpace(lastModified)) meta.LastModified = lastModified;
        meta.State = "downloading";
        _store.SaveMetadata(channel, meta);
        Logger.Info($"[Update] 安装包写入开始: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} label={source.Label} url={source.Url} start_offset={startOffset} total_bytes={total} resume={appending} part_path={partPath} outcome=start");

        long received = startOffset;
        using (var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        using (var output = new FileStream(partPath, appending ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            var sw = Stopwatch.StartNew();
            var lastSample = TimeSpan.Zero;
            var lastBytes = received;
            var lastReport = TimeSpan.Zero;
            double speed = 0;
            var nextPercentLog = 10;

            while (true)
            {
                int read;
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    idle.CancelAfter(_readIdleTimeout);
                    try
                    {
                        read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), idle.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new UpdateDownloadRetryException("下载超时");
                    }
                }
                if (read == 0) break;

                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
                if (total > 0)
                {
                    var percent = (int)Math.Min(100, received * 100 / total);
                    if (percent >= nextPercentLog)
                    {
                        Logger.Info($"[Update] 下载进度里程碑: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} percent={nextPercentLog} received_bytes={received} total_bytes={total} source={source.Label} outcome=progress");
                        nextPercentLog = nextPercentLog == 10 ? 50 : int.MaxValue;
                    }
                }

                var elapsed = sw.Elapsed;
                if ((elapsed - lastSample).TotalMilliseconds >= 250)
                {
                    var seconds = Math.Max(0.001, (elapsed - lastSample).TotalSeconds);
                    speed = (received - lastBytes) / seconds;
                    lastBytes = received;
                    lastSample = elapsed;
                }

                if ((elapsed - lastReport).TotalMilliseconds >= 150)
                {
                    lastReport = elapsed;
                    Report(progress, new UpdateDownloadProgress
                    {
                        Stage = UpdateDownloadStage.Downloading,
                        SourceIndex = sourceIndex,
                        SourceLabel = source.Label,
                        ReceivedBytes = received,
                        TotalBytes = total > 0 ? total : 0,
                        BytesPerSecond = speed,
                    });
                }
            }

            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        if (total > 0 && received != total)
        {
            Logger.Warn($"[Update] 下载不完整，将使用断点续传: version={release.Version} label={source.Label} url={source.Url} received_bytes={received} total_bytes={total} outcome=incomplete");
            throw new UpdateDownloadRetryException("下载不完整，正在续传");
        }

        return await FinishAsync(channel, release, fileName, finalPath, partPath, meta, received, progress, ct).ConfigureAwait(false);
    }

    private async Task<CompletedUpdatePackage> FinishAsync(UpdateChannel channel, ReleaseInfo release, string fileName, string finalPath,
        string partPath, UpdatePackageMetadata meta, long received, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        Report(progress, new UpdateDownloadProgress
        {
            Stage = UpdateDownloadStage.Verifying,
            ReceivedBytes = received,
            TotalBytes = meta.TotalBytes > 0 ? meta.TotalBytes : received,
        });

        var sha = (release.Sha256 ?? "").Trim();
        if (sha.Length > 0)
        {
            Logger.Info($"[Update] 安装包校验开始: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} file={fileName} expected_sha256={sha} size_bytes={received} outcome=start");
            var actual = await Task.Run(() => HashFile(partPath), ct).ConfigureAwait(false);
            if (!string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase))
            {
                Logger.Warn($"[Update] 安装包 SHA-256 校验失败，删除分段后重新下载: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} file={fileName} expected_sha256={sha} actual_sha256={actual} path={partPath} outcome=restart");
                TryDelete(partPath);
                throw new UpdateDownloadRetryException("安装包校验失败，正在重新下载");
            }
            Logger.Info($"[Update] 安装包 SHA-256 校验通过: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} file={fileName} sha256={actual} outcome=ok");
        }
        else
        {
            Logger.Debug($"[Update] 发布信息未提供 SHA-256，跳过完整性校验: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} file={fileName} size_bytes={received}");
        }

        meta.TotalBytes = received;
        var package = _store.MarkCompleted(channel, release.Version, fileName, meta);
        if (package == null)
        {
            Logger.Error($"[Update] 安装包保存失败: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} file={fileName} path={finalPath} outcome=failed");
            throw new UpdateDownloadRetryException("安装包保存失败");
        }

        // R2: once the new installer is verified, the previous version on this channel is removed.
        try { _store.CleanupOlderInChannel(channel, release.Version); } catch (Exception ex) { Logger.Debug($"[Update] 清理旧版本安装包失败: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} reason={ex.Message} outcome=ignored"); }

        Report(progress, new UpdateDownloadProgress
        {
            Stage = UpdateDownloadStage.Completed,
            ReceivedBytes = received,
            TotalBytes = received,
        });
        Logger.Info($"[Update] 安装包下载完成: channel={UpdateChannelOptions.ToTag(channel)} version={release.Version} file={fileName} path={package.FilePath} size_bytes={received} size_mb={received / 1024.0 / 1024.0:0.0} outcome=ok");
        return package;
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool IsRetryable(Exception ex, CancellationToken ct)
    {
        if (ex is UpdateDownloadRetryException) return true;
        if (ex is UpdateDownloadAbortException || ex is UpdateDownloadSourceException) return false;
        if (ex is OperationCanceledException) return !ct.IsCancellationRequested;
        return ex is HttpRequestException or IOException or TimeoutException or System.Net.Sockets.SocketException;
    }

    private void Report(IProgress<UpdateDownloadProgress>? progress, UpdateDownloadProgress value)
    {
        try { progress?.Report(value); } catch { }
    }

    private static long PartLength(string partPath)
    {
        try { return File.Exists(partPath) ? new FileInfo(partPath).Length : 0; } catch { return 0; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static long GetAvailableFreeSpace(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root)) return long.MaxValue;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return long.MaxValue;
        }
    }

    private static UpdateDownloadResult Failure(string message) => new() { Success = false, ErrorMessage = message };
    private static UpdateDownloadResult Canceled() => new() { Success = false, Canceled = true };

    public void Dispose()
    {
        if (!_ownsClients) return;
        try { _proxyClient.Dispose(); } catch { }
        try { _directClient.Dispose(); } catch { }
        Logger.Debug("[Update] 可续传下载器已释放: clients_disposed=true outcome=ok");
    }

    private sealed class UpdateDownloadRetryException : Exception
    {
        public UpdateDownloadRetryException(string message) : base(message) { }
    }

    private sealed class UpdateDownloadAbortException : Exception
    {
        public UpdateDownloadAbortException(string message) : base(message) { }
    }

    private sealed class UpdateDownloadSourceException : Exception
    {
        public UpdateDownloadSourceException(string message) : base(message) { }
    }
}
