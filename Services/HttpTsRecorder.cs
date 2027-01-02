using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public static class HttpTsRecorder
    {
        public static async Task StartAsync(HttpClient http, string url, string filePath, CancellationToken token)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                if (!resp.IsSuccessStatusCode)
                {
                    try { Logger.Warn($"[Recording] HTTP TS 录制连接失败 url={url} file={filePath} status={(int)resp.StatusCode} reason={resp.ReasonPhrase} elapsed={sw.ElapsedMilliseconds}ms"); } catch { }
                    return;
                }
                var ct = resp.Content.Headers.ContentType?.MediaType ?? "";
                try { Logger.Info($"[Recording] HTTP TS 录制开始 url={url} file={filePath} contentType={ct} status={(int)resp.StatusCode}"); } catch { }
                using var src = await resp.Content.ReadAsStreamAsync(token);
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                using var dst = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read, 1024 * 64, useAsync: true);
                var buf = new byte[1024 * 64];
                long totalBytes = 0;
                while (!token.IsCancellationRequested)
                {
                    var n = await src.ReadAsync(buf, 0, buf.Length, token);
                    if (n <= 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, n), token);
                    totalBytes += n;
                }
                await dst.FlushAsync(token);
                try { Logger.Info($"[Recording] HTTP TS 录制结束 url={url} file={filePath} bytes={totalBytes} diskSize={new FileInfo(filePath).Length} elapsed={sw.ElapsedMilliseconds}ms reason={(token.IsCancellationRequested ? "canceled" : "stream_ended")}"); } catch { }
            }
            catch (OperationCanceledException)
            {
                try { Logger.Debug($"[Recording] HTTP TS 录制已取消 url={url} file={filePath} elapsed={sw.ElapsedMilliseconds}ms"); } catch { }
            }
            catch (Exception ex)
            {
                try { Logger.Error($"[Recording] HTTP TS 录制异常 url={url} file={filePath} elapsed={sw.ElapsedMilliseconds}ms error={ex.GetType().Name} message={ex.Message}"); } catch { }
            }
        }
        public static bool IsHttpTsLike(string url, string? contentTypeHint = null)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var u = url.ToLowerInvariant();
            if (u.StartsWith("http://") || u.StartsWith("https://"))
            {
                if (u.EndsWith(".m3u8")) { try { Logger.Debug($"[Recording] HTTP TS 判定 url={url} contentType={contentTypeHint ?? ""} result=false reason=m3u8_playlist"); } catch { } return false; }
                if (u.Contains("/rtp/")) { try { Logger.Debug($"[Recording] HTTP TS 判定 url={url} contentType={contentTypeHint ?? ""} result=true reason=rtp_path"); } catch { } return true; }
                if (u.EndsWith(".ts")) { try { Logger.Debug($"[Recording] HTTP TS 判定 url={url} contentType={contentTypeHint ?? ""} result=true reason=ts_extension"); } catch { } return true; }
                if (!string.IsNullOrEmpty(contentTypeHint))
                {
                    var ct = contentTypeHint.ToLowerInvariant();
                    if (ct.Contains("video/mp2t") || ct.Contains("application/octet-stream")) { try { Logger.Debug($"[Recording] HTTP TS 判定 url={url} contentType={contentTypeHint} result=true reason=content_type"); } catch { } return true; }
                    if (ct.Contains("application/vnd.apple.mpegurl")) { try { Logger.Debug($"[Recording] HTTP TS 判定 url={url} contentType={contentTypeHint} result=false reason=mpegurl_content_type"); } catch { } return false; }
                }
                try { Logger.Debug($"[Recording] HTTP TS 判定 url={url} contentType={contentTypeHint ?? ""} result=true reason=default_try"); } catch { }
                return true; // 默认尽量尝试
            }
            return false;
        }
    }
}
