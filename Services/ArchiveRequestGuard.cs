using System;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    public enum ArchiveGuardVerdict
    {
        Allowed = 0,
        Future = 1,
        OutsideWindow = 2
    }

    /// <summary>
    /// Opt-in local pre-check for catch-up / timeshift requests. The effective window starts at
    /// min(configured hours, 168h); per-channel learned narrowing is not part of this check yet.
    /// It never touches the network and never changes the URL syntax.
    /// </summary>
    public static class ArchiveRequestGuard
    {
        public static ArchiveGuardVerdict Validate(DateTime start, DateTime now, int configuredHours)
        {
            // Allow a tiny clock skew for "play from now" / the current programme's start.
            if (start > now.AddSeconds(2))
            {
                Logger.Debug($"[Playback] 归档请求边界校验 start={start:yyyy-MM-dd HH:mm:ss} now={now:yyyy-MM-dd HH:mm:ss} configuredHours={configuredHours} verdict=Future skewSec={(start - now).TotalSeconds:0.#}");
                return ArchiveGuardVerdict.Future;
            }
            var hours = Math.Clamp(configuredHours, 1, ArchiveWindow.MaxHours);
            var verdict = start < now.AddHours(-hours) ? ArchiveGuardVerdict.OutsideWindow : ArchiveGuardVerdict.Allowed;
            Logger.Debug($"[Playback] 归档请求边界校验 start={start:yyyy-MM-dd HH:mm:ss} now={now:yyyy-MM-dd HH:mm:ss} configuredHours={configuredHours} hours={hours} verdict={verdict} ageHours={(now - start).TotalHours:0.##}");
            return verdict;
        }

        public static bool IsAllowed(DateTime start, DateTime now, int configuredHours)
            => Validate(start, now, configuredHours) == ArchiveGuardVerdict.Allowed;
    }
}
