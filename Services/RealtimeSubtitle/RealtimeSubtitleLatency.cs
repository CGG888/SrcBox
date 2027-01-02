using System;
using System.Collections.Generic;

namespace LibmpvIptvClient.Services.RealtimeSubtitle
{
    public sealed class RealtimeSubtitleLatencySnapshot
    {
        public int PreviewSamples { get; init; }
        public int FinalSamples { get; init; }
        public int TranslationSamples { get; init; }
        public double PreviewP50Ms { get; init; }
        public double PreviewP95Ms { get; init; }
        public double FinalP50Ms { get; init; }
        public double FinalP95Ms { get; init; }
        public double TranslationP50Ms { get; init; }
        public double TranslationP95Ms { get; init; }
    }

    /// <summary>
    /// Thread-safe rolling latency statistics for realtime subtitles. All values are measured from
    /// the end of the corresponding speech audio: preview = ASR ready, final = translation published.
    /// </summary>
    public sealed class RealtimeSubtitleLatencyTracker
    {
        public const int MaxSamples = 200;

        private readonly object _gate = new();
        private readonly List<double> _preview = new();
        private readonly List<double> _final = new();
        private readonly List<double> _translation = new();

        public void RecordPreview(double audioEndToPreviewMs)
        {
            lock (_gate) Add(_preview, audioEndToPreviewMs);
        }

        public void RecordFinal(double audioEndToFinalMs, double translationMs)
        {
            lock (_gate)
            {
                Add(_final, audioEndToFinalMs);
                Add(_translation, translationMs);
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                Diagnostics.Logger.Debug($"[RealtimeSubtitle] 字幕延迟统计已重置 previewSamples={_preview.Count} finalSamples={_final.Count} translationSamples={_translation.Count}");
                _preview.Clear();
                _final.Clear();
                _translation.Clear();
            }
        }

        public RealtimeSubtitleLatencySnapshot Snapshot()
        {
            lock (_gate)
            {
                var preview = Sorted(_preview);
                var final = Sorted(_final);
                var translation = Sorted(_translation);
                var snapshot = new RealtimeSubtitleLatencySnapshot
                {
                    PreviewSamples = preview.Length,
                    FinalSamples = final.Length,
                    TranslationSamples = translation.Length,
                    PreviewP50Ms = Percentile(preview, 0.50),
                    PreviewP95Ms = Percentile(preview, 0.95),
                    FinalP50Ms = Percentile(final, 0.50),
                    FinalP95Ms = Percentile(final, 0.95),
                    TranslationP50Ms = Percentile(translation, 0.50),
                    TranslationP95Ms = Percentile(translation, 0.95)
                };
                Diagnostics.Logger.Debug($"[RealtimeSubtitle] 字幕延迟统计 snapshot= previewP50={snapshot.PreviewP50Ms:0.0}ms previewP95={snapshot.PreviewP95Ms:0.0}ms finalP50={snapshot.FinalP50Ms:0.0}ms finalP95={snapshot.FinalP95Ms:0.0}ms samples={snapshot.PreviewSamples}/{snapshot.FinalSamples}");
                return snapshot;
            }
        }

        private static void Add(List<double> samples, double ms)
        {
            if (double.IsNaN(ms) || double.IsInfinity(ms)) return;
            samples.Add(Math.Max(0, ms));
            if (samples.Count > MaxSamples)
                samples.RemoveRange(0, samples.Count - MaxSamples);
        }

        private static double[] Sorted(List<double> samples)
        {
            var copy = samples.ToArray();
            Array.Sort(copy);
            return copy;
        }

        private static double Percentile(double[] sorted, double percentile)
        {
            if (sorted.Length == 0) return 0;
            if (sorted.Length == 1) return sorted[0];
            var rank = Math.Clamp(percentile, 0, 1) * (sorted.Length - 1);
            var lower = (int)Math.Floor(rank);
            var upper = Math.Min(sorted.Length - 1, lower + 1);
            var weight = rank - lower;
            return sorted[lower] * (1 - weight) + sorted[upper] * weight;
        }
    }
}
