using System;
using System.Collections.Generic;
using System.Linq;

namespace LibmpvIptvClient.Services
{
    public sealed class WarmPoolEntry
    {
        public string Key { get; init; } = "";
        public string Kind { get; init; } = "";
        public string Url { get; init; } = "";
        public string Source { get; init; } = "";
        public int Health { get; set; } = 100;
        public DateTime LastUsedUtc { get; set; }
        public DateTime CooldownUntilUtc { get; set; }
        public double? LastFirstFrameMs { get; set; }
        public int Attempts { get; set; }
        public int Skipped { get; set; }

        public WarmPoolEntry Clone() => new WarmPoolEntry
        {
            Key = Key,
            Kind = Kind,
            Url = Url,
            Source = Source,
            Health = Health,
            LastUsedUtc = LastUsedUtc,
            CooldownUntilUtc = CooldownUntilUtc,
            LastFirstFrameMs = LastFirstFrameMs,
            Attempts = Attempts,
            Skipped = Skipped
        };
    }

    /// <summary>
    /// Opt-in S2-08 unified warm-up table. Connection preheat, DNS preheat and FCC neighbour
    /// selection share URL/kind, cooldown, health, last first-frame time and last-used state.
    /// It never changes the FCC playlist mechanism or the default prefetch count.
    /// </summary>
    public static class WarmPoolService
    {
        public const int MaxEntries = 512;
        /// <summary>Cooldown applied after a failed warm-up so repeated zaps do not retry a dead host.</summary>
        public static readonly TimeSpan FailureCooldown = TimeSpan.FromSeconds(60);
        static readonly object Gate = new object();
        static readonly Dictionary<string, WarmPoolEntry> Entries = new Dictionary<string, WarmPoolEntry>(StringComparer.OrdinalIgnoreCase);

        public static bool TryBegin(string key, string kind, string url, string source, TimeSpan cooldown, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            lock (Gate)
            {
                if (Entries.TryGetValue(key, out var existing))
                {
                    if (existing.CooldownUntilUtc > utcNow)
                    {
                        existing.Skipped++;
                        existing.LastUsedUtc = utcNow;
                        return false;
                    }
                    existing.LastUsedUtc = utcNow;
                    existing.CooldownUntilUtc = utcNow + cooldown;
                    existing.Attempts++;
                    return true;
                }

                if (Entries.Count >= MaxEntries) PruneOldestLocked();
                if (Entries.Count >= MaxEntries) return false;
                Entries[key] = new WarmPoolEntry
                {
                    Key = key,
                    Kind = kind ?? "",
                    Url = url ?? "",
                    Source = source ?? "",
                    LastUsedUtc = utcNow,
                    CooldownUntilUtc = utcNow + cooldown,
                    Attempts = 1
                };
                return true;
            }
        }

        /// <summary>Records a candidate that is used for routing but is not gated by a cooldown (DNS / FCC).</summary>
        public static void RecordUsed(string key, string kind, string url, string source, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            lock (Gate)
            {
                if (Entries.TryGetValue(key, out var existing))
                {
                    existing.LastUsedUtc = utcNow;
                    return;
                }
                if (Entries.Count >= MaxEntries) PruneOldestLocked();
                if (Entries.Count >= MaxEntries) return;
                Entries[key] = new WarmPoolEntry
                {
                    Key = key,
                    Kind = kind ?? "",
                    Url = url ?? "",
                    Source = source ?? "",
                    LastUsedUtc = utcNow
                };
            }
        }

        public static void RecordFirstFrame(string url, double elapsedMs, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            lock (Gate)
            {
                foreach (var entry in Entries.Values)
                {
                    if (!string.Equals(entry.Url, url, StringComparison.OrdinalIgnoreCase)) continue;
                    entry.LastFirstFrameMs = Math.Max(0, elapsedMs);
                    entry.LastUsedUtc = utcNow;
                    if (entry.Health < 100) entry.Health = Math.Min(100, entry.Health + 10);
                }
            }
        }

        public static void RecordResult(string keyOrUrl, bool ok, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(keyOrUrl)) return;
            lock (Gate)
            {
                foreach (var entry in Entries.Values)
                {
                    if (!string.Equals(entry.Key, keyOrUrl, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(entry.Url, keyOrUrl, StringComparison.OrdinalIgnoreCase)) continue;
                    if (ok)
                    {
                        entry.Health = 100;
                    }
                    else
                    {
                        entry.Health = Math.Max(0, entry.Health - 25);
                        entry.LastUsedUtc = utcNow;
                        entry.CooldownUntilUtc = utcNow + FailureCooldown;
                    }
                }
            }
        }

        /// <summary>True while the shared entry is inside a cooldown window (case-insensitive key).</summary>
        public static bool IsCoolingDown(string key, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            lock (Gate)
            {
                return Entries.TryGetValue(key, out var entry) && entry.CooldownUntilUtc > utcNow;
            }
        }

        /// <summary>True when any entry for this URL is cooling down, regardless of the entry kind.</summary>
        public static bool IsUrlCoolingDown(string? url, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            lock (Gate)
            {
                foreach (var entry in Entries.Values)
                {
                    if (entry.CooldownUntilUtc > utcNow
                        && string.Equals(entry.Url, url!.Trim(), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
        }

        public static IReadOnlyList<WarmPoolEntry> Snapshot()
        {
            lock (Gate)
            {
                return Entries.Values
                    .OrderByDescending(e => e.LastUsedUtc)
                    .Select(e => e.Clone())
                    .ToList();
            }
        }

        public static void Clear()
        {
            lock (Gate) Entries.Clear();
        }

        static void PruneOldestLocked()
        {
            var oldest = Entries.Values
                .OrderBy(e => e.LastUsedUtc)
                .Take(Math.Max(1, MaxEntries / 8))
                .Select(e => e.Key)
                .ToList();
            foreach (var key in oldest) Entries.Remove(key);
        }
    }
}
