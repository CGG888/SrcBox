using System;
using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    /// <summary>Namespaced payload stored in user_data.json only after the opt-in probe memory records data.</summary>
    public class PlaybackProbeMemoryData
    {
        public Dictionary<string, SourceProbeMemoryStats> Sources { get; set; } = new Dictionary<string, SourceProbeMemoryStats>();
    }

    /// <summary>Decayed probe-recovery evidence for one channel + source pair.</summary>
    public class SourceProbeMemoryStats
    {
        public double SilentStartWeight { get; set; }
        public double StableSuccessWeight { get; set; }
        public double StableFailureWeight { get; set; }
        public int Sessions { get; set; }
        public DateTime LastSessionUtc { get; set; }
        public DateTime LastUpdatedUtc { get; set; }
        public DateTime LastOutcomeUtc { get; set; }
    }

    /// <summary>
    /// Pure writeback rules for CAP-PROBE source memory: a source only gets the stable probe tier
    /// on its next start after it actually needed recovery, gathered at least three outcomes over
    /// two sessions with confidence >= 0.6 and a stable-success ratio >= 0.6. Evidence decays with
    /// the same 14-day half-life as the health memory.
    /// </summary>
    public static class PlaybackProbeRules
    {
        public const int MinOutcomes = 3;
        public const int MinSessions = 2;
        public const double MinConfidence = 0.6;
        public const double MinStableSuccessRatio = 0.6;
        public const double HalfLifeDays = 14.0;

        static double DecayFactor(DateTime lastUpdatedUtc, DateTime utcNow)
        {
            if (lastUpdatedUtc == default || utcNow <= lastUpdatedUtc) return 1.0;
            var days = (utcNow - lastUpdatedUtc).TotalDays;
            if (days < 1.0) return 1.0;
            return Math.Pow(0.5, days / HalfLifeDays);
        }

        static void DecayInPlace(SourceProbeMemoryStats stats, DateTime utcNow)
        {
            var factor = DecayFactor(stats.LastUpdatedUtc, utcNow);
            if (factor >= 0.9999) return;
            stats.SilentStartWeight *= factor;
            stats.StableSuccessWeight *= factor;
            stats.StableFailureWeight *= factor;
        }

        static void TrackSession(SourceProbeMemoryStats stats, DateTime utcNow)
        {
            if (stats.LastSessionUtc == default || utcNow - stats.LastSessionUtc >= PlaybackHealthRules.NewSessionGap)
            {
                stats.Sessions++;
                stats.LastSessionUtc = utcNow;
            }
        }

        public static void RecordSilentStart(SourceProbeMemoryStats stats, DateTime utcNow)
        {
            if (stats == null) return;
            DecayInPlace(stats, utcNow);
            TrackSession(stats, utcNow);
            stats.SilentStartWeight += 1.0;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
        }

        public static void RecordStableOutcome(SourceProbeMemoryStats stats, bool success, DateTime utcNow)
        {
            if (stats == null) return;
            DecayInPlace(stats, utcNow);
            TrackSession(stats, utcNow);
            if (success) stats.StableSuccessWeight += 1.0;
            else stats.StableFailureWeight += 1.0;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
        }

        public static (double Silent, double Success, double Failure) EffectiveWeights(SourceProbeMemoryStats stats, DateTime utcNow)
        {
            var factor = DecayFactor(stats.LastUpdatedUtc, utcNow);
            return (stats.SilentStartWeight * factor, stats.StableSuccessWeight * factor, stats.StableFailureWeight * factor);
        }

        public static bool ShouldRecommendStable(SourceProbeMemoryStats? stats, DateTime utcNow)
        {
            if (stats == null) return false;
            var (silent, success, failure) = EffectiveWeights(stats, utcNow);
            if (silent <= 0) return false;
            var outcomes = success + failure;
            if (outcomes < MinOutcomes) return false;
            if (stats.Sessions < MinSessions) return false;
            if (Math.Min(1.0, outcomes / PlaybackHealthRules.ConfidenceFullSamples) < MinConfidence) return false;
            return success / outcomes >= MinStableSuccessRatio;
        }
    }

    /// <summary>
    /// Opt-in CAP-PROBE memory facade (EnableProbeRecovery, default off). When disabled every
    /// call is a no-op and user_data.json keeps no PlaybackProbeMemory node; when enabled it
    /// remembers which channel + source needed the stable probe tier so the next live start can
    /// skip the fast tier that already failed silently.
    /// </summary>
    public static class PlaybackProbeMemory
    {
        public const int MaxEntries = 512;

        public static bool Enabled => AppSettings.Current?.Optimizations?.EnableProbeRecovery == true;

        public static void RecordSilentStart(UserDataStore? store, string? channelKey, string? url, DateTime utcNow)
        {
            if (!Enabled || store == null || string.IsNullOrWhiteSpace(channelKey) || string.IsNullOrWhiteSpace(url)) return;
            TryUpdate(store, channelKey!, url!, stats => PlaybackProbeRules.RecordSilentStart(stats, utcNow));
        }

        public static void RecordStableOutcome(UserDataStore? store, string? channelKey, string? url, bool success, DateTime utcNow)
        {
            if (!Enabled || store == null || string.IsNullOrWhiteSpace(channelKey) || string.IsNullOrWhiteSpace(url)) return;
            TryUpdate(store, channelKey!, url!, stats => PlaybackProbeRules.RecordStableOutcome(stats, success, utcNow));
        }

        public static bool ShouldStartWithStableProbe(UserDataStore? store, string? channelKey, string? url, DateTime utcNow)
        {
            if (!Enabled || store == null || string.IsNullOrWhiteSpace(channelKey) || string.IsNullOrWhiteSpace(url)) return false;
            try
            {
                var key = PlaybackHealthRules.ComposeKey(channelKey, url);
                lock (store.SyncRoot)
                {
                    var data = store.PeekPlaybackProbeMemory();
                    if (data?.Sources == null || !data.Sources.TryGetValue(key, out var stats) || stats == null)
                        return false;
                    return PlaybackProbeRules.ShouldRecommendStable(stats, utcNow);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ProbeMemory] 读取探测记忆失败: {ex.GetType().Name}");
                return false;
            }
        }

        static void TryUpdate(UserDataStore store, string channelKey, string url, Action<SourceProbeMemoryStats> mutate)
        {
            try
            {
                var key = PlaybackHealthRules.ComposeKey(channelKey, url);
                lock (store.SyncRoot)
                {
                    var data = store.GetOrCreatePlaybackProbeMemory();
                    data.Sources ??= new Dictionary<string, SourceProbeMemoryStats>();
                    if (!data.Sources.TryGetValue(key, out var stats))
                    {
                        if (data.Sources.Count >= MaxEntries) Prune(data);
                        if (data.Sources.Count >= MaxEntries) return;
                        stats = new SourceProbeMemoryStats();
                        data.Sources[key] = stats;
                    }
                    mutate(stats);
                }
                store.SavePlaybackProbeMemory();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[ProbeMemory] 记录探测记忆失败: {ex.GetType().Name}");
            }
        }

        static void Prune(PlaybackProbeMemoryData data)
        {
            var stale = data.Sources
                .OrderBy(kv => kv.Value?.LastOutcomeUtc ?? DateTime.MinValue)
                .Take(Math.Max(1, MaxEntries / 8))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in stale) data.Sources.Remove(key);
        }
    }
}
