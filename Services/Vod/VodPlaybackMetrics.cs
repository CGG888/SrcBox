using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LibmpvIptvClient.Services.Vod
{
    /// <summary>Thresholds for runtime playback health decisions (auto line fallback, 4K buffer tier).</summary>
    public static class VodPlaybackHealthRules
    {
        public const int UnderrunThreshold = 3;
        public const double UnderrunWindowSeconds = 60;
        public const double RecoveryCooldownSeconds = 90;
        public const double HighHeightPx = 2160;
        public const double HighBitrateBps = 12_000_000;

        /// <summary>True when mpv reports a 4K frame size or a high video bitrate.</summary>
        public static bool IsHighBitrate(double? height, double? videoBitrateBps)
        {
            if (height.HasValue && double.IsFinite(height.Value) && height.Value >= HighHeightPx) return true;
            if (videoBitrateBps.HasValue && double.IsFinite(videoBitrateBps.Value) && videoBitrateBps.Value >= HighBitrateBps) return true;
            return false;
        }

        /// <summary>
        /// Decides whether sustained stutter justifies switching to another line. Requires several
        /// underruns inside the sliding window, an alternative line, no recovery in progress and a
        /// cooldown so a permanently slow CDN does not cause a line-switch loop.
        /// </summary>
        public static bool ShouldEscalate(
            int underrunsInWindow,
            double secondsSinceLastRecovery,
            bool hasAlternativeLine,
            bool recovering)
        {
            if (!hasAlternativeLine || recovering) return false;
            if (underrunsInWindow < UnderrunThreshold) return false;
            if (secondsSinceLastRecovery >= 0 && secondsSinceLastRecovery < RecoveryCooldownSeconds) return false;
            return true;
        }
    }

    /// <summary>
    /// Per-episode playback quality samples collected from mpv on the UI thread: first-frame time,
    /// underrun count, cache depth and throughput. Used for diagnostics and runtime auto-fallback.
    /// </summary>
    public sealed class VodPlaybackMetrics
    {
        readonly Queue<DateTime> _underruns = new();
        bool _wasPausedForCache;
        bool _started;
        int _samples;
        double _cacheSum;
        double _cacheSamples;

        public double FirstFrameMs { get; private set; } = -1;
        public int Underruns { get; private set; }
        public double MinCacheSeconds { get; private set; } = double.NaN;
        public double MaxCacheSeconds { get; private set; }
        public double MaxCacheSpeedBps { get; private set; }
        public long DroppedFrames { get; private set; }
        public int Samples => _samples;
        public bool HasFirstFrame => _started;

        public void Begin()
        {
            _underruns.Clear();
            _wasPausedForCache = false;
            _started = false;
            _samples = 0;
            _cacheSum = 0;
            _cacheSamples = 0;
            FirstFrameMs = -1;
            Underruns = 0;
            MinCacheSeconds = double.NaN;
            MaxCacheSeconds = 0;
            MaxCacheSpeedBps = 0;
            DroppedFrames = 0;
        }

        public void MarkFirstFrame(double milliseconds)
        {
            if (_started) return;
            _started = true;
            FirstFrameMs = Math.Max(0, milliseconds);
        }

        /// <summary>Records one tick. Returns true on the transition into a cache underrun.</summary>
        public bool Sample(double? cacheSeconds, double? cacheSpeedBps, bool pausedForCache, long? droppedFrames, DateTime nowUtc)
        {
            _samples++;
            if (cacheSeconds.HasValue && double.IsFinite(cacheSeconds.Value))
            {
                var value = Math.Max(0, cacheSeconds.Value);
                MinCacheSeconds = double.IsNaN(MinCacheSeconds) ? value : Math.Min(MinCacheSeconds, value);
                MaxCacheSeconds = Math.Max(MaxCacheSeconds, value);
                _cacheSum += value;
                _cacheSamples++;
            }
            if (cacheSpeedBps.HasValue && double.IsFinite(cacheSpeedBps.Value))
                MaxCacheSpeedBps = Math.Max(MaxCacheSpeedBps, Math.Max(0, cacheSpeedBps.Value));
            if (droppedFrames.HasValue && droppedFrames.Value > DroppedFrames)
                DroppedFrames = droppedFrames.Value;

            var underrunStarted = pausedForCache && !_wasPausedForCache;
            _wasPausedForCache = pausedForCache;
            if (underrunStarted)
            {
                Underruns++;
                _underruns.Enqueue(nowUtc);
            }
            var cutoff = nowUtc - TimeSpan.FromSeconds(VodPlaybackHealthRules.UnderrunWindowSeconds);
            while (_underruns.Count > 0 && _underruns.Peek() < cutoff) _underruns.Dequeue();
            return underrunStarted;
        }

        public int UnderrunsWithin(DateTime nowUtc)
        {
            var cutoff = nowUtc - TimeSpan.FromSeconds(VodPlaybackHealthRules.UnderrunWindowSeconds);
            return _underruns.Count(t => t >= cutoff);
        }

        public double AverageCacheSeconds => _cacheSamples > 0 ? _cacheSum / _cacheSamples : 0;

        public string Describe()
        {
            var inv = CultureInfo.InvariantCulture;
            return string.Format(inv,
                "firstFrameMs={0} underruns={1} cacheAvg={2:0.0}s cacheMin={3:0.0}s speedMax={4:0.0}KB/s dropped={5} samples={6}",
                FirstFrameMs >= 0 ? FirstFrameMs.ToString("0", inv) : "n/a",
                Underruns,
                AverageCacheSeconds,
                double.IsNaN(MinCacheSeconds) ? 0 : MinCacheSeconds,
                MaxCacheSpeedBps / 1024d,
                DroppedFrames,
                _samples);
        }
    }
}
