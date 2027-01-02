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
                Logger.Debug($"[Playback] 归档窗口学习：更深处成功，上界清除 oldUpperHours={stats.LearnedUpperHours:0.#} depthHours={depth:0.##}");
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
            var previousUpper = stats.LearnedUpperHours;
            if (stats.LearnedUpperHours <= 0 || bound < stats.LearnedUpperHours)
                stats.LearnedUpperHours = bound;
            if (stats.LearnedLowerHours >= stats.LearnedUpperHours)
                stats.LearnedLowerHours = 0;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
            Logger.Debug($"[Playback] 归档窗口学习：范围失败 oldUpperHours={previousUpper:0.#} newUpperHours={stats.LearnedUpperHours:0.#} depthHours={bound:0.##} rangeFailureWeight={stats.RangeFailureWeight:0.##} learnedLowerHours={stats.LearnedLowerHours:0.#}");
        }

        public static void RecordUnsupported(ArchiveWindowStats stats, DateTime utcNow)
        {
            if (stats == null) return;
            DecayInPlace(stats, utcNow);
            stats.UnsupportedWeight += 1.0;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
            Logger.Debug($"[Playback] 归档窗口学习：源不支持回看 unsupportedWeight={stats.UnsupportedWeight:0.##}");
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
            if (channel == null)
            {
                Logger.Debug($"[Playback] 归档窗口时长解析跳过 reason=no_channel configured={configured}h");
                return configured;
            }
            if (channel.CatchupSupported == false || channel.Tag?.CatchupSupported == false)
            {
                Logger.Debug($"[Playback] 归档窗口时长解析跳过 channel={channel.Name} reason=source_unsupported configured={configured}h");
                return 0;
            }
            if (!Enabled || store == null)
            {
                Logger.Debug($"[Playback] 归档窗口时长解析跳过 channel={channel.Name} reason={(Enabled ? "no_store" : "disabled")} configured={configured}h");
                return configured;
            }
            try
            {
                var key = PlaybackHealthRules.ComposeKey(UserDataStore.ComputeChannelKey(channel), ResolveSourceUrl(channel));
                lock (store.SyncRoot)
                {
                    var data = store.PeekArchiveWindowMemory();
                    if (data?.Channels == null || !data.Channels.TryGetValue(key, out var stats) || stats == null)
                    {
                        Logger.Debug($"[Playback] 归档窗口记忆未命中 key={key} configured={configured}h effective={configured}h reason=no_entry");
                        return configured;
                    }
                    var effective = ArchiveWindowRules.ResolveEffectiveHours(stats, configured, utcNow);
                    if (Logger.IsLevelEnabled(LogLevel.Debug))
                    {
                        var reason = effective <= 0 ? "source_unsupported" : effective < configured ? "learned_bound" : "configured";
                        Logger.Debug($"[Playback] 归档窗口记忆生效 key={key} configured={configured}h effective={effective:0.#}h reason={reason} learnedUpperHours={stats.LearnedUpperHours:0.#} learnedLowerHours={stats.LearnedLowerHours:0.#} rangeFailureWeight={stats.RangeFailureWeight:0.##} unsupportedWeight={stats.UnsupportedWeight:0.##}");
                    }
                    return effective;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Playback] 读取归档窗口记忆失败，回退配置值 channel={channel.Name} configured={configured}h: {ex.GetType().Name}: {ex.Message}");
                return configured;
            }
        }

        public static void RecordSuccess(UserDataStore? store, Channel? channel, double depthHours, DateTime utcNow)
        {
            if (!Enabled)
            {
                Logger.Debug("[Playback] 归档窗口记忆记录跳过 outcome=success reason=disabled");
                return;
            }
            if (store == null || channel == null)
            {
                Logger.Debug($"[Playback] 归档窗口记忆记录跳过 outcome=success reason=missing_context hasStore={store != null} channel={channel?.Name ?? ""} depthHours={depthHours:0.##}");
                return;
            }
            TryUpdate(store, channel, $"outcome=success depthHours={depthHours:0.##}", stats => ArchiveWindowRules.RecordSuccess(stats, depthHours, utcNow));
        }

        public static void RecordRangeFailure(UserDataStore? store, Channel? channel, double depthHours, DateTime utcNow)
        {
            if (!Enabled)
            {
                Logger.Debug("[Playback] 归档窗口记忆记录跳过 outcome=range_failure reason=disabled");
                return;
            }
            if (store == null || channel == null)
            {
                Logger.Debug($"[Playback] 归档窗口记忆记录跳过 outcome=range_failure reason=missing_context hasStore={store != null} channel={channel?.Name ?? ""} depthHours={depthHours:0.##}");
                return;
            }
            TryUpdate(store, channel, $"outcome=range_failure depthHours={depthHours:0.##}", stats => ArchiveWindowRules.RecordRangeFailure(stats, depthHours, utcNow));
        }

        public static void RecordUnsupported(UserDataStore? store, Channel? channel, DateTime utcNow)
        {
            if (!Enabled)
            {
                Logger.Debug("[Playback] 归档窗口记忆记录跳过 outcome=unsupported reason=disabled");
                return;
            }
            if (store == null || channel == null)
            {
                Logger.Debug($"[Playback] 归档窗口记忆记录跳过 outcome=unsupported reason=missing_context hasStore={store != null} channel={channel?.Name ?? ""}");
                return;
            }
            TryUpdate(store, channel, "outcome=unsupported", stats => ArchiveWindowRules.RecordUnsupported(stats, utcNow));
        }

        static void TryUpdate(UserDataStore store, Channel channel, string detail, Action<ArchiveWindowStats> mutate)
        {
            try
            {
                var channelKey = UserDataStore.ComputeChannelKey(channel);
                var key = PlaybackHealthRules.ComposeKey(channelKey, ResolveSourceUrl(channel));
                if (string.IsNullOrWhiteSpace(key.Replace("|", "")))
                {
                    Logger.Debug($"[Playback] 归档窗口记忆记录跳过 key={key} channel={channel.Name} reason=empty_key");
                    return;
                }
                lock (store.SyncRoot)
                {
                    var data = store.GetOrCreateArchiveWindowMemory();
                    data.Channels ??= new Dictionary<string, ArchiveWindowStats>();
                    if (!data.Channels.TryGetValue(key, out var stats))
                    {
                        if (data.Channels.Count >= MaxEntries) Prune(data);
                        if (data.Channels.Count >= MaxEntries)
                        {
                            Logger.Debug($"[Playback] 归档窗口记忆记录跳过 key={key} reason=capacity limit={MaxEntries} count={data.Channels.Count}");
                            return;
                        }
                        stats = new ArchiveWindowStats();
                        data.Channels[key] = stats;
                        Logger.Debug($"[Playback] 归档窗口记忆新增条目 key={key} count={data.Channels.Count}");
                    }
                    mutate(stats);
                    Logger.Debug($"[Playback] 归档窗口记忆已记录 key={key} {detail} learnedUpperHours={stats.LearnedUpperHours:0.#} learnedLowerHours={stats.LearnedLowerHours:0.#} rangeFailureWeight={stats.RangeFailureWeight:0.##} unsupportedWeight={stats.UnsupportedWeight:0.##}");
                }
                store.SaveArchiveWindowMemory();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Playback] 记录归档窗口记忆失败 channel={channel.Name}: {ex.GetType().Name}: {ex.Message}");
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
            Logger.Debug($"[Playback] 归档窗口记忆裁剪 removed={stale.Count} remaining={data.Channels.Count} limit={MaxEntries}");
        }
    }
}
