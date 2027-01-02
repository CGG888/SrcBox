using System;
using System.Collections.Generic;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>Client-side soft limiter: protects the user's keys from bursts that would trip provider quotas.</summary>
    public sealed class TranslationRateLimiter
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, Queue<DateTime>> _rpmWindows = new();
        private readonly TranslationUsageStore? _usage;

        public TranslationRateLimiter(TranslationUsageStore? usage = null)
        {
            _usage = usage;
        }

        public bool TryAcquire(TranslationProviderConfig config)
        {
            if (config.Rpm > 0)
            {
                lock (_gate)
                {
                    if (!_rpmWindows.TryGetValue(config.Id, out var window))
                    {
                        window = new Queue<DateTime>();
                        _rpmWindows[config.Id] = window;
                    }
                    var cutoff = DateTime.UtcNow.AddMinutes(-1);
                    while (window.Count > 0 && window.Peek() <= cutoff) window.Dequeue();
                    if (window.Count >= config.Rpm)
                    {
                        Diagnostics.Logger.Debug($"[Translation] 本地 RPM 限流 providerId={config.Id} rpm={config.Rpm} windowRequests={window.Count}");
                        return false;
                    }
                }
            }
            if (config.Rpd > 0 && _usage != null && _usage.GetTodayRequests(config.Id) >= config.Rpd)
            {
                Diagnostics.Logger.Debug($"[Translation] 本地 RPD 限流 providerId={config.Id} rpd={config.Rpd} todayRequests={_usage.GetTodayRequests(config.Id)}");
                return false;
            }
            return true;
        }

        public void Record(string providerId)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            lock (_gate)
            {
                if (!_rpmWindows.TryGetValue(providerId, out var window))
                {
                    window = new Queue<DateTime>();
                    _rpmWindows[providerId] = window;
                }
                window.Enqueue(DateTime.UtcNow);
            }
        }

        public void Reset(string? providerId = null)
        {
            lock (_gate)
            {
                if (providerId == null) _rpmWindows.Clear();
                else _rpmWindows.Remove(providerId);
                Diagnostics.Logger.Debug($"[Translation] 本地限流记录已重置 providerId={providerId ?? "all"}");
            }
        }
    }
}
