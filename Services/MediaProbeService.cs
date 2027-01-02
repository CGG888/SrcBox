using System;
using System.Diagnostics;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public static class MediaProbeService
    {
        public static async Task<TimeSpan?> ProbeDurationAsync(string localPath)
        {
            if (string.IsNullOrWhiteSpace(localPath))
            {
                Logger.Debug("[Probe] 媒体时长探测跳过 reason=empty_path");
                return null;
            }
            var sw = Stopwatch.StartNew();
            Logger.Debug($"[Probe] 媒体时长探测开始 path={localPath}");
            var mpv = new LibmpvIptvClient.MpvInterop("probe");
            try
            {
                mpv.Create();
                mpv.Initialize();
                var uri = new Uri(localPath, UriKind.Absolute).AbsoluteUri;
                mpv.LoadFile(uri);
                // Poll for duration with smart polling instead of fixed 600ms delay
                var timeout = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < timeout)
                {
                    await Task.Delay(50).ConfigureAwait(false);
                    var len = mpv.GetDouble("duration");
                    if (len.HasValue && len.Value > 0)
                    {
                        try { mpv.Pause(true); } catch { }
                        Logger.Debug($"[Probe] 媒体时长探测成功 path={localPath} durationSec={len.Value:0.###} elapsed={sw.ElapsedMilliseconds}ms");
                        return TimeSpan.FromSeconds(len.Value);
                    }
                }
                Logger.Warn($"[Probe] 媒体时长探测超时 path={localPath} timeoutMs=5000 elapsed={sw.ElapsedMilliseconds}ms reason=no_duration");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Probe] 媒体时长探测失败 path={localPath} elapsed={sw.ElapsedMilliseconds}ms: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                try { mpv.Dispose(); } catch { }
            }
            return null;
        }
    }
}
