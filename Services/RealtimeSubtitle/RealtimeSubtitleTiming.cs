using System;
using System.Collections.Generic;

namespace LibmpvIptvClient.Services.RealtimeSubtitle
{
    /// <summary>
    /// Pure timing helpers that align subtitle cards with the captured audio timeline and decide
    /// when a late translation is no longer worth showing.
    /// </summary>
    public static class RealtimeSubtitleTiming
    {
        public const int DefaultStaleThresholdMs = 4000;

        public const int MinReadingHoldMs = 1200;
        public const int MaxReadingHoldMs = 6000;
        private const int ReadingHoldBaseMs = 1200;
        private const int ReadingHoldPerWeightMs = 45;

        /// <summary>
        /// How long a subtitle card stays on screen before the next queued sentence replaces it.
        /// Long enough to read the whole sentence; the live display no longer skips ahead of it.
        /// </summary>
        public static int ReadingHoldMs(string? text)
        {
            var weight = SubtitleTextSegmenter.Weight(text);
            return Math.Clamp(ReadingHoldBaseMs + weight * ReadingHoldPerWeightMs, MinReadingHoldMs, MaxReadingHoldMs);
        }

        /// <summary>
        /// A card is stale when the speech it describes ended more than the threshold ago.
        /// Cards without an audio timestamp are never treated as stale.
        /// </summary>
        public static bool IsStale(DateTime audioEndUtc, DateTime nowUtc, int staleThresholdMs = DefaultStaleThresholdMs)
        {
            if (audioEndUtc == default) return false;
            var threshold = Math.Clamp(staleThresholdMs, 500, 60000);
            return (nowUtc.ToUniversalTime() - audioEndUtc.ToUniversalTime()).TotalMilliseconds > threshold;
        }

        public static bool IsStale(SubtitleDisplay? display, DateTime nowUtc, int staleThresholdMs = DefaultStaleThresholdMs)
            => display != null && IsStale(display.AudioEndUtc, nowUtc, staleThresholdMs);

        /// <summary>
        /// Splits a recognized segment's audio span across its sentence cards by text weight so
        /// each card can be checked against the speech it actually covers.
        /// </summary>
        public static (DateTime Start, DateTime End)[] AllocateSentenceTimes(
            IReadOnlyList<string> sentences,
            DateTime audioStartUtc,
            DateTime audioEndUtc)
        {
            if (sentences == null || sentences.Count == 0)
                return Array.Empty<(DateTime, DateTime)>();

            var result = new (DateTime Start, DateTime End)[sentences.Count];
            if (audioStartUtc == default || audioEndUtc == default || audioEndUtc <= audioStartUtc)
            {
                for (var i = 0; i < result.Length; i++) result[i] = (default, default);
                return result;
            }

            var weights = new int[sentences.Count];
            var totalWeight = 0;
            for (var i = 0; i < sentences.Count; i++)
            {
                weights[i] = Math.Max(1, WeightedLength(sentences[i]));
                totalWeight += weights[i];
            }

            var totalTicks = (audioEndUtc - audioStartUtc).Ticks;
            var cumulative = 0;
            for (var i = 0; i < result.Length; i++)
            {
                var startTicks = audioStartUtc.Ticks + (long)Math.Round(totalTicks * (cumulative / (double)totalWeight));
                cumulative += weights[i];
                var endTicks = i == result.Length - 1
                    ? audioEndUtc.Ticks
                    : audioStartUtc.Ticks + (long)Math.Round(totalTicks * (cumulative / (double)totalWeight));
                result[i] = (
                    new DateTime(startTicks, audioStartUtc.Kind),
                    new DateTime(Math.Max(startTicks, endTicks), audioStartUtc.Kind));
            }
            return result;
        }

        private static int WeightedLength(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 1;
            var units = 0;
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch)) continue;
                units += ch >= 0x2E80 ? 2 : 1;
            }
            return Math.Max(1, units);
        }
    }
}
