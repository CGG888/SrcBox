using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Opt-in S2-11 duplicate suppression for catch-up / timeshift requests (T-05): the same
    /// channel + source + start minute is not requested again within five minutes once the first
    /// request actually produced playback. Failed or unconfirmed requests never enter the cache,
    /// so retries stay possible.
    /// </summary>
    public sealed class ArchiveRequestDedup
    {
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
        public const int MaxEntries = 64;
        readonly Dictionary<string, DateTime> _confirmedUtc = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        public static string ComposeKey(string? channelKey, string? sourceUrl, DateTime start, bool keepTimeshiftMode)
        {
            var minute = new DateTime(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0)
                .ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            var normalizedSource = PlaybackHealthRules.NormalizeUrl(sourceUrl ?? "").ToLowerInvariant();
            return $"{(channelKey ?? "").Trim()}|{normalizedSource}|{minute}|{(keepTimeshiftMode ? "ts" : "replay")}".ToLowerInvariant();
        }

        public bool IsDuplicate(string key, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            Prune(utcNow);
            if (!_confirmedUtc.TryGetValue(key, out var at)) return false;
            var hit = utcNow - at < Window;
            if (hit) Logger.Debug($"[Playback] 归档请求去重命中 windowSec={(int)Window.TotalSeconds}");
            return hit;
        }

        public void Confirm(string key, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            Prune(utcNow);
            if (!_confirmedUtc.ContainsKey(key) && _confirmedUtc.Count >= MaxEntries)
            {
                var oldest = _confirmedUtc.OrderBy(kv => kv.Value).First().Key;
                _confirmedUtc.Remove(oldest);
                Logger.Debug($"[Playback] 归档请求去重缓存淘汰 entryCount={_confirmedUtc.Count}");
            }
            _confirmedUtc[key] = utcNow;
        }

        public void Clear() => _confirmedUtc.Clear();

        void Prune(DateTime utcNow)
        {
            if (_confirmedUtc.Count == 0) return;
            foreach (var entry in _confirmedUtc.Where(kv => utcNow - kv.Value >= Window).Select(kv => kv.Key).ToList())
                _confirmedUtc.Remove(entry);
        }
    }
}
