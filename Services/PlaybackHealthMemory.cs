using System;
using System.Collections.Generic;
using System.Linq;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    /// <summary>Outcome of combining stored playback evidence with the current source health signal.</summary>
    public enum PlaybackHealthVerdict
    {
        Unknown = 0,
        ConfirmedGood = 1,
        ConfirmedBad = 2,
        Cooldown = 3
    }

    /// <summary>Namespaced payload stored in user_data.json only after the opt-in switch is enabled.</summary>
    public class PlaybackHealthMemoryData
    {
        public Dictionary<string, SourcePlaybackStats> Sources { get; set; } = new Dictionary<string, SourcePlaybackStats>();
    }

    /// <summary>Decayed playback evidence for one channel + source pair.</summary>
    public class SourcePlaybackStats
    {
        public double SuccessWeight { get; set; }
        public double FailureWeight { get; set; }
        public double SteadyFailureWeight { get; set; }
        public double FirstFrameWeight { get; set; }
        public double FirstFrameAvgMs { get; set; }
        public int ConsecutiveFailures { get; set; }
        public int Sessions { get; set; }
        public string LastFailureReason { get; set; } = "";
        public DateTime LastOutcomeUtc { get; set; }
        public DateTime LastSessionUtc { get; set; }
        public DateTime LastSuccessUtc { get; set; }
        public DateTime LastFailureUtc { get; set; }
        public DateTime LastUpdatedUtc { get; set; }
    }

    /// <summary>
    /// Pure scoring rules for the opt-in CAP-HEALTH memory: actual playback evidence dominates,
    /// HEAD probes are only a pre-filter. Weights decay with a 14-day half-life so a source that
    /// was bad weeks ago can recover once its recent evidence is good again.
    /// </summary>
    public static class PlaybackHealthRules
    {
        public const double HalfLifeDays = 14.0;
        public const int MaxEntries = 512;
        public const int MinEffectiveSamples = 3;
        public const int MinSessions = 2;
        public const double MinConfidence = 0.6;
        public const double ConfidenceFullSamples = 5.0;
        public const int ShortCooldownFailures = 3;
        public const int LongCooldownFailures = 5;
        public static readonly TimeSpan ShortCooldown = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan LongCooldown = TimeSpan.FromHours(1);
        public static readonly TimeSpan NewSessionGap = TimeSpan.FromMinutes(10);
        public const double FirstFrameExcellentMs = 1000;
        public const double FirstFramePoorMs = 5000;
        public const double FirstFrameWeightCap = 10.0;
        public const double PlayableWeight = 0.5;
        public const double FirstFrameScoreWeight = 0.3;
        public const double SteadyWeight = 0.2;

        public static string NormalizeUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            var s = url.Trim();
            var idx = s.IndexOf('$');
            if (idx > 0) s = s.Substring(0, idx).Trim();
            return s;
        }

        public static string ComposeKey(string? channelKey, string? url)
            => ((channelKey ?? "").Trim() + "|" + NormalizeUrl(url)).ToLowerInvariant();

        static double DecayFactor(DateTime lastUpdatedUtc, DateTime utcNow)
        {
            if (lastUpdatedUtc == default || utcNow <= lastUpdatedUtc) return 1.0;
            var days = (utcNow - lastUpdatedUtc).TotalDays;
            // Whole-day granularity: evidence recorded on the same day keeps its exact weight,
            // so three samples on one day still reach the 0.6 confidence floor.
            if (days < 1.0) return 1.0;
            return Math.Pow(0.5, days / HalfLifeDays);
        }

        static void DecayInPlace(SourcePlaybackStats stats, DateTime utcNow)
        {
            var factor = DecayFactor(stats.LastUpdatedUtc, utcNow);
            if (factor >= 0.9999) return;
            stats.SuccessWeight *= factor;
            stats.FailureWeight *= factor;
            stats.SteadyFailureWeight *= factor;
            stats.FirstFrameWeight *= factor;
        }

        public static void RecordSuccess(SourcePlaybackStats stats, double? firstFrameMs, DateTime utcNow)
        {
            if (stats == null) return;
            DecayInPlace(stats, utcNow);
            TrackSession(stats, utcNow);
            stats.SuccessWeight += 1.0;
            stats.ConsecutiveFailures = 0;
            if (firstFrameMs.HasValue && firstFrameMs.Value > 0
                && !double.IsNaN(firstFrameMs.Value) && !double.IsInfinity(firstFrameMs.Value))
            {
                var total = stats.FirstFrameWeight + 1.0;
                stats.FirstFrameAvgMs = total > 0
                    ? (stats.FirstFrameAvgMs * stats.FirstFrameWeight + firstFrameMs.Value) / total
                    : firstFrameMs.Value;
                stats.FirstFrameWeight = Math.Min(total, FirstFrameWeightCap);
            }
            stats.LastSuccessUtc = utcNow;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
        }

        /// <summary>
        /// Records a failed playback. Non-steady failures (no picture before the source timeout)
        /// feed the consecutive failure cooldown; steady stalls only lower the steady score.
        /// </summary>
        public static void RecordFailure(SourcePlaybackStats stats, string? reason, bool steady, DateTime utcNow)
        {
            if (stats == null) return;
            DecayInPlace(stats, utcNow);
            TrackSession(stats, utcNow);
            if (steady)
            {
                stats.SteadyFailureWeight += 1.0;
            }
            else
            {
                stats.FailureWeight += 1.0;
                stats.ConsecutiveFailures++;
            }
            stats.LastFailureReason = reason ?? "";
            stats.LastFailureUtc = utcNow;
            stats.LastOutcomeUtc = utcNow;
            stats.LastUpdatedUtc = utcNow;
        }

        /// <summary>A new session starts with the first outcome or after a gap of at least 10 minutes.</summary>
        static void TrackSession(SourcePlaybackStats stats, DateTime utcNow)
        {
            if (stats.LastSessionUtc == default || utcNow - stats.LastSessionUtc >= NewSessionGap)
            {
                stats.Sessions++;
                stats.LastSessionUtc = utcNow;
            }
        }

        public static (double Success, double Failure, double SteadyFailure) EffectiveWeights(SourcePlaybackStats stats, DateTime utcNow)
        {
            var factor = DecayFactor(stats.LastUpdatedUtc, utcNow);
            return (stats.SuccessWeight * factor, stats.FailureWeight * factor, stats.SteadyFailureWeight * factor);
        }

        public static double Confidence(SourcePlaybackStats stats, DateTime utcNow)
        {
            var (success, failure, _) = EffectiveWeights(stats, utcNow);
            return Math.Min(1.0, (success + failure) / ConfidenceFullSamples);
        }

        public static bool HasConfidence(SourcePlaybackStats stats, DateTime utcNow)
        {
            var (success, failure, _) = EffectiveWeights(stats, utcNow);
            return success + failure >= MinEffectiveSamples
                && stats.Sessions >= MinSessions
                && Confidence(stats, utcNow) >= MinConfidence;
        }

        public static TimeSpan? ActiveCooldown(SourcePlaybackStats stats, DateTime utcNow)
        {
            if (stats.ConsecutiveFailures < ShortCooldownFailures || stats.LastFailureUtc == default) return null;
            var span = stats.ConsecutiveFailures >= LongCooldownFailures ? LongCooldown : ShortCooldown;
            var remaining = stats.LastFailureUtc + span - utcNow;
            return remaining > TimeSpan.Zero ? remaining : null;
        }

        /// <summary>100 * (0.5 * playable + 0.3 * first-frame + 0.2 * steady); missing evidence is neutral (0.5).</summary>
        public static double ComputeScore(SourcePlaybackStats stats, DateTime utcNow)
        {
            var (success, failure, steadyFailure) = EffectiveWeights(stats, utcNow);
            var playable = success + failure <= 0 ? 0.5 : success / (success + failure);
            var firstFrame = 0.5;
            if (stats.FirstFrameWeight > 0)
            {
                var span = FirstFramePoorMs - FirstFrameExcellentMs;
                firstFrame = Math.Clamp((FirstFramePoorMs - stats.FirstFrameAvgMs) / span, 0.0, 1.0);
            }
            var steady = success + steadyFailure <= 0 ? 0.5 : Math.Clamp(success / (success + steadyFailure), 0.0, 1.0);
            var score = 100.0 * (PlayableWeight * playable + FirstFrameScoreWeight * firstFrame + SteadyWeight * steady);
            return Math.Clamp(score, 0.0, 100.0);
        }

        public static PlaybackHealthVerdict Evaluate(SourcePlaybackStats stats, DateTime utcNow)
        {
            if (stats == null) return PlaybackHealthVerdict.Unknown;
            if (ActiveCooldown(stats, utcNow).HasValue) return PlaybackHealthVerdict.Cooldown;
            if (!HasConfidence(stats, utcNow)) return PlaybackHealthVerdict.Unknown;
            var (success, failure, _) = EffectiveWeights(stats, utcNow);
            var playable = success + failure <= 0 ? 0.5 : success / (success + failure);
            return playable >= 0.5 ? PlaybackHealthVerdict.ConfirmedGood : PlaybackHealthVerdict.ConfirmedBad;
        }
    }

    /// <summary>
    /// Opt-in facade (EnableSourceHealthMemory, default off). When disabled every method is a
    /// no-op and user_data.json keeps no PlaybackHealth node; when enabled it records actual
    /// playback outcomes per channel + source and exposes verdicts for health/degrade decisions.
    /// </summary>
    public static class PlaybackHealthMemory
    {
        public static bool Enabled => AppSettings.Current?.Optimizations?.EnableSourceHealthMemory == true;

        public static void RecordSuccess(UserDataStore? store, string? channelKey, string? url, double? firstFrameMs, DateTime utcNow)
        {
            if (!Enabled)
            {
                Logger.Debug("[Health] 播放证据记录跳过 outcome=success reason=disabled");
                return;
            }
            if (store == null)
            {
                Logger.Debug($"[Health] 播放证据记录跳过 outcome=success reason=no_store channelKey={channelKey ?? ""} url={url ?? ""}");
                return;
            }
            if (string.IsNullOrWhiteSpace(channelKey))
            {
                Logger.Debug($"[Health] 播放证据记录跳过 outcome=success reason=empty_channelKey url={url ?? ""}");
                return;
            }
            if (string.IsNullOrWhiteSpace(url))
            {
                Logger.Debug($"[Health] 播放证据记录跳过 outcome=success reason=empty_url channelKey={channelKey}");
                return;
            }
            var detail = $"outcome=success firstFrameMs={(firstFrameMs.HasValue ? firstFrameMs.Value.ToString("0.#") : "n/a")}";
            TryUpdate(store, channelKey!, url!, detail, stats => PlaybackHealthRules.RecordSuccess(stats, firstFrameMs, utcNow));
        }

        public static void RecordFailure(UserDataStore? store, string? channelKey, string? url, string reason, bool steady, DateTime utcNow)
        {
            if (!Enabled)
            {
                Logger.Debug("[Health] 播放证据记录跳过 outcome=failure reason=disabled");
                return;
            }
            if (store == null)
            {
                Logger.Debug($"[Health] 播放证据记录跳过 outcome=failure reason=no_store channelKey={channelKey ?? ""} url={url ?? ""}");
                return;
            }
            if (string.IsNullOrWhiteSpace(channelKey))
            {
                Logger.Debug($"[Health] 播放证据记录跳过 outcome=failure reason=empty_channelKey url={url ?? ""}");
                return;
            }
            if (string.IsNullOrWhiteSpace(url))
            {
                Logger.Debug($"[Health] 播放证据记录跳过 outcome=failure reason=empty_url channelKey={channelKey}");
                return;
            }
            var detail = $"outcome=failure steady={steady} reason={reason}";
            TryUpdate(store, channelKey!, url!, detail, stats => PlaybackHealthRules.RecordFailure(stats, reason, steady, utcNow));
        }

        public static PlaybackHealthVerdict Evaluate(UserDataStore? store, string? channelKey, string? url, DateTime utcNow)
        {
            if (!Enabled || store == null || string.IsNullOrWhiteSpace(channelKey) || string.IsNullOrWhiteSpace(url))
                return PlaybackHealthVerdict.Unknown;
            try
            {
                var key = PlaybackHealthRules.ComposeKey(channelKey, url);
                lock (store.SyncRoot)
                {
                    var data = store.PeekPlaybackHealthMemory();
                    if (data?.Sources == null || !data.Sources.TryGetValue(key, out var stats) || stats == null)
                    {
                        Logger.Debug($"[Health] 播放健康判定 key={key} verdict=Unknown reason=no_evidence");
                        return PlaybackHealthVerdict.Unknown;
                    }
                    var verdict = PlaybackHealthRules.Evaluate(stats, utcNow);
                    if (Logger.IsLevelEnabled(LogLevel.Debug))
                    {
                        var cooldown = PlaybackHealthRules.ActiveCooldown(stats, utcNow);
                        var cooldownSec = cooldown.HasValue ? ((int)Math.Ceiling(cooldown.Value.TotalSeconds)).ToString() : "none";
                        Logger.Debug($"[Health] 播放健康判定 key={key} verdict={verdict} score={PlaybackHealthRules.ComputeScore(stats, utcNow):0.#} cooldownSec={cooldownSec} consecutiveFailures={stats.ConsecutiveFailures} sessions={stats.Sessions}");
                    }
                    return verdict;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Health] 读取播放证据失败，回退 Unknown channelKey={channelKey} url={url}: {ex.GetType().Name}: {ex.Message}");
                return PlaybackHealthVerdict.Unknown;
            }
        }

        public static bool IsCoolingDown(UserDataStore? store, string? channelKey, string? url, DateTime utcNow)
            => Evaluate(store, channelKey, url, utcNow) == PlaybackHealthVerdict.Cooldown;

        /// <summary>True when the source was confirmed good and its last live playback success is inside the window.</summary>
        public static bool HasRecentSuccess(UserDataStore? store, string? channelKey, string? url, DateTime utcNow, TimeSpan window)
        {
            if (!Enabled || store == null || string.IsNullOrWhiteSpace(channelKey) || string.IsNullOrWhiteSpace(url) || window <= TimeSpan.Zero)
                return false;
            try
            {
                var key = PlaybackHealthRules.ComposeKey(channelKey, url);
                lock (store.SyncRoot)
                {
                    var data = store.PeekPlaybackHealthMemory();
                    if (data?.Sources == null || !data.Sources.TryGetValue(key, out var stats) || stats == null)
                    {
                        Logger.Debug($"[Health] 近期成功证据 key={key} hit=False reason=no_entry");
                        return false;
                    }
                    if (stats.LastSuccessUtc == default)
                    {
                        Logger.Debug($"[Health] 近期成功证据 key={key} hit=False reason=no_success");
                        return false;
                    }
                    var age = utcNow - stats.LastSuccessUtc;
                    if (age > window || age < TimeSpan.FromMinutes(-5))
                    {
                        Logger.Debug($"[Health] 近期成功证据 key={key} hit=False reason=outside_window ageSec={age.TotalSeconds:0} windowSec={window.TotalSeconds:0}");
                        return false;
                    }
                    var verdict = PlaybackHealthRules.Evaluate(stats, utcNow);
                    var hit = verdict == PlaybackHealthVerdict.ConfirmedGood;
                    Logger.Debug($"[Health] 近期成功证据 key={key} hit={hit} verdict={verdict} ageSec={age.TotalSeconds:0} windowSec={window.TotalSeconds:0}");
                    return hit;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Health] 读取近期成功证据失败 channelKey={channelKey} url={url}: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        public static double Score(UserDataStore? store, string? channelKey, string? url, DateTime utcNow)
        {
            if (!Enabled || store == null || string.IsNullOrWhiteSpace(channelKey) || string.IsNullOrWhiteSpace(url))
                return 100.0;
            try
            {
                var key = PlaybackHealthRules.ComposeKey(channelKey, url);
                lock (store.SyncRoot)
                {
                    var data = store.PeekPlaybackHealthMemory();
                    if (data?.Sources == null || !data.Sources.TryGetValue(key, out var stats) || stats == null)
                    {
                        Logger.Debug($"[Health] 播放健康分 key={key} score=100 reason=no_evidence");
                        return 100.0;
                    }
                    var score = PlaybackHealthRules.ComputeScore(stats, utcNow);
                    Logger.Debug($"[Health] 播放健康分 key={key} score={score:0.#}");
                    return score;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Health] 计算播放健康分失败，回退 100 分 channelKey={channelKey} url={url}: {ex.GetType().Name}: {ex.Message}");
                return 100.0;
            }
        }

        static void TryUpdate(UserDataStore store, string channelKey, string url, string detail, Action<SourcePlaybackStats> mutate)
        {
            try
            {
                var key = PlaybackHealthRules.ComposeKey(channelKey, url);
                lock (store.SyncRoot)
                {
                    var data = store.GetOrCreatePlaybackHealthMemory();
                    data.Sources ??= new Dictionary<string, SourcePlaybackStats>();
                    if (!data.Sources.TryGetValue(key, out var stats))
                    {
                        if (data.Sources.Count >= PlaybackHealthRules.MaxEntries) Prune(data);
                        if (data.Sources.Count >= PlaybackHealthRules.MaxEntries)
                        {
                            Logger.Debug($"[Health] 播放证据记录跳过 key={key} reason=capacity limit={PlaybackHealthRules.MaxEntries} count={data.Sources.Count}");
                            return;
                        }
                        stats = new SourcePlaybackStats();
                        data.Sources[key] = stats;
                        Logger.Debug($"[Health] 播放证据新增条目 key={key} count={data.Sources.Count}");
                    }
                    mutate(stats);
                    Logger.Debug($"[Health] 播放证据已记录 key={key} {detail} consecutiveFailures={stats.ConsecutiveFailures} sessions={stats.Sessions} successWeight={stats.SuccessWeight:0.##} failureWeight={stats.FailureWeight:0.##} steadyFailureWeight={stats.SteadyFailureWeight:0.##} firstFrameAvgMs={stats.FirstFrameAvgMs:0.#}");
                }
                store.SavePlaybackHealthMemory();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Health] 记录播放证据失败 channelKey={channelKey} url={url}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        static void Prune(PlaybackHealthMemoryData data)
        {
            var stale = data.Sources
                .OrderBy(kv => kv.Value?.LastOutcomeUtc ?? DateTime.MinValue)
                .Take(Math.Max(1, PlaybackHealthRules.MaxEntries / 8))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in stale) data.Sources.Remove(key);
            Logger.Debug($"[Health] 播放证据裁剪 removed={stale.Count} remaining={data.Sources.Count} limit={PlaybackHealthRules.MaxEntries}");
        }
    }
}
