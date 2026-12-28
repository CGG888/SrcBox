using System;
using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    public class ArchiveWindowMemoryData
    {
        public Dictionary<string, ArchiveWindowStats> Channels { get; set; } = new Dictionary<string, ArchiveWindowStats>();
    }

    public class ArchiveWindowStats
    {
        public double RangeFailureWeight { get; set; }
        public double UnsupportedWeight { get; set; }
        /// <summary>Learned upper bound in hours (0 = none); only confirmed range failures set it.</summary>
        public double LearnedUpperHours { get; set; }
        /// <summary>Deepest successfully played archive start in hours; informational lower bound.</summary>
        public double LearnedLowerHours { get; set; }
        public DateTime LastOutcomeUtc { get; set; }
        public DateTime LastUpdatedUtc { get; set; }
    }

    /// <summary>
    /// Pure CAP-TIMESHIFT window-learning rules. Configured hours stay the default; only confirmed
    /// range failures (two weighted failures) narrow the upper bound, a 409 source-unsupported
    /// result closes the window, and later successful playback at a deeper start clears a bound
    /// that proved wrong. Failure evidence decays with a 14-day half-life.
    /// </summary>
    public static class ArchiveWindowRules
    {
        public const double HalfLifeDays = 14.0;
        public const double MinRangeFailureWeight = 2.0;
        public const double MinUnsupportedWeight = 1.0;

        static double DecayFactor(DateTime lastUpdatedUtc, DateTime utcNow)
        {
            if (lastUpdatedUtc == default || utcNow <= lastUpdatedUtc) return 1.0;
            var days = (utcNow - lastUpdatedUtc).TotalDays;
            if (days < 1.0) return 1.0;
            return Math.Pow(0.5, days / HalfLifeDays);
        }

        static void DecayInPlace(ArchiveWindowStats stats, DateTime utcNow)
        {
            var factor = DecayFactor(stats.LastUpdatedUtc, utcNow);
            if (factor >= 0.9999) return;
            stats.RangeFailureWeight *= factor;
            stats.UnsupportedWeight *= factor;
        }

        public static void RecordSuccess(ArchiveWindowStats stats, double depthHours, DateTime utcNow)
        {
            if (stats == null) return;
            DecayInPlace(stats, utcNow);
            var depth = Math.Clamp(depthHours, 0, ArchiveWindow.MaxHours);
            if (depth > stats.LearnedLowerHours) stats.LearnedLowerHours = depth;
            // Success at a depth beyond the learned bound disproves the bound.
            if (stats.LearnedUpperHours > 0 && depth > stats.LearnedUpperHours)
            {
                stats.LearnedUpperHours = 0;
                stats.RangeFailureWeight = 0;
            }
            // A successful archive play proves the source does support catch-up.
            stats.UnsupportedWeight = 0;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
        }

        public static void RecordRangeFailure(ArchiveWindowStats stats, double depthHours, DateTime utcNow)
        {
            if (stats == null) return;
            DecayInPlace(stats, utcNow);
            stats.RangeFailureWeight += 1.0;
            var bound = Math.Clamp(depthHours, 1, ArchiveWindow.MaxHours);
            if (stats.LearnedUpperHours <= 0 || bound < stats.LearnedUpperHours)
                stats.LearnedUpperHours = bound;
            if (stats.LearnedLowerHours >= stats.LearnedUpperHours)
                stats.LearnedLowerHours = 0;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
        }

        public static void RecordUnsupported(ArchiveWindowStats stats, DateTime utcNow)
        {
            if (stats == null) return;
            DecayInPlace(stats, utcNow);
            stats.UnsupportedWeight += 1.0;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
        }

        public static double ResolveEffectiveHours(ArchiveWindowStats? stats, int configuredHours, DateTime utcNow)
        {
            var configured = Math.Clamp(configuredHours, 1, ArchiveWindow.MaxHours);
            if (stats == null) return configured;
            var factor = DecayFactor(stats.LastUpdatedUtc, utcNow);
            if (stats.UnsupportedWeight * factor >= MinUnsupportedWeight) return 0;
            double effective = configured;
            if (stats.LearnedUpperHours > 0 && stats.RangeFailureWeight * factor >= MinRangeFailureWeight)
                effective = Math.Min(effective, Math.Max(1.0, stats.LearnedUpperHours));
            return effective;
        }
    }

    /// <summary>
    /// Opt-in facade under EnableArchiveWindowGuard (default off). Records archive outcomes per
    /// channel + source into user_data.json only after the switch records data, and resolves the
    /// effective hours used by the local guard and the "available back to" hint.
    /// </summary>
    public static class ArchiveWindowMemory
    {
        public const int MaxEntries = 512;

        public static bool Enabled => AppSettings.Current?.Optimizations?.EnableArchiveWindowGuard == true;

        public static string ResolveSourceUrl(Channel? channel)
        {
            if (channel == null) return "";
            var url = channel.Tag?.Url;
            if (string.IsNullOrWhiteSpace(url))
                url = channel.Sources?.FirstOrDefault(s => s != null && !string.IsNullOrWhiteSpace(s.Url))?.Url;
            return PlaybackHealthRules.NormalizeUrl(url ?? "");
        }

        public static double GetEffectiveHours(UserDataStore? store, Channel? channel, int configuredHours, DateTime utcNow)
        {
            var configured = Math.Clamp(configuredHours, 1, ArchiveWindow.MaxHours);
            if (channel == null) return configured;
            if (channel.CatchupSupported == false || channel.Tag?.CatchupSupported == false) return 0;
            if (!Enabled || store == null) return configured;
            try
            {
                var key = PlaybackHealthRules.ComposeKey(UserDataStore.ComputeChannelKey(channel), ResolveSourceUrl(channel));
                lock (store.SyncRoot)
                {
                    var data = store.PeekArchiveWindowMemory();
                    if (data?.Channels == null || !data.Channels.TryGetValue(key, out var stats) || stats == null)
                        return configured;
                    return ArchiveWindowRules.ResolveEffectiveHours(stats, configured, utcNow);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ArchiveWindow] 读取窗口记忆失败: {ex.GetType().Name}");
                return configured;
            }
        }

        public static void RecordSuccess(UserDataStore? store, Channel? channel, double depthHours, DateTime utcNow)
        {
            if (!Enabled || store == null || channel == null) return;
            TryUpdate(store, channel, stats => ArchiveWindowRules.RecordSuccess(stats, depthHours, utcNow));
        }

        public static void RecordRangeFailure(UserDataStore? store, Channel? channel, double depthHours, DateTime utcNow)
        {
            if (!Enabled || store == null || channel == null) return;
            TryUpdate(store, channel, stats => ArchiveWindowRules.RecordRangeFailure(stats, depthHours, utcNow));
        }

        public static void RecordUnsupported(UserDataStore? store, Channel? channel, DateTime utcNow)
        {
            if (!Enabled || store == null || channel == null) return;
            TryUpdate(store, channel, stats => ArchiveWindowRules.RecordUnsupported(stats, utcNow));
        }

        static void TryUpdate(UserDataStore store, Channel channel, Action<ArchiveWindowStats> mutate)
        {
            try
            {
                var channelKey = UserDataStore.ComputeChannelKey(channel);
                var key = PlaybackHealthRules.ComposeKey(channelKey, ResolveSourceUrl(channel));
                if (string.IsNullOrWhiteSpace(key.Replace("|", ""))) return;
                lock (store.SyncRoot)
                {
                    var data = store.GetOrCreateArchiveWindowMemory();
                    data.Channels ??= new Dictionary<string, ArchiveWindowStats>();
                    if (!data.Channels.TryGetValue(key, out var stats))
                    {
                        if (data.Channels.Count >= MaxEntries) Prune(data);
                        if (data.Channels.Count >= MaxEntries) return;
                        stats = new ArchiveWindowStats();
                        data.Channels[key] = stats;
                    }
                    mutate(stats);
                }
                store.SaveArchiveWindowMemory();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ArchiveWindow] 记录窗口记忆失败: {ex.GetType().Name}");
            }
        }

        static void Prune(ArchiveWindowMemoryData data)
        {
            var stale = data.Channels
                .OrderBy(kv => kv.Value?.LastOutcomeUtc ?? DateTime.MinValue)
                .Take(Math.Max(1, MaxEntries / 8))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in stale) data.Channels.Remove(key);
        }
    }
}
