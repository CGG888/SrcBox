using System;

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
            if (start > now.AddSeconds(2)) return ArchiveGuardVerdict.Future;
            var hours = Math.Clamp(configuredHours, 1, ArchiveWindow.MaxHours);
            return start < now.AddHours(-hours) ? ArchiveGuardVerdict.OutsideWindow : ArchiveGuardVerdict.Allowed;
        }

        public static bool IsAllowed(DateTime start, DateTime now, int configuredHours)
            => Validate(start, now, configuredHours) == ArchiveGuardVerdict.Allowed;
    }
}
