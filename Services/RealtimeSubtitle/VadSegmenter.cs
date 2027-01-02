using System;
using System.Collections.Generic;

namespace LibmpvIptvClient.Services.RealtimeSubtitle
{
    /// <summary>One finalized utterance with its absolute position on the capture sample timeline.</summary>
    public sealed class AudioSegmentSpan
    {
        public short[] Samples { get; init; } = Array.Empty<short>();
        public long StartSample { get; init; }
        public long EndSample { get; init; }
        public int Length => Samples?.Length ?? 0;
    }

    /// <summary>
    /// Energy-based voice activity detector for 16 kHz mono audio. Frames are 20 ms; a segment ends
    /// after the configured trailing silence or at the maximum length. When the maximum length is
    /// reached the segment is cut at the quietest nearby frame (a natural pause) instead of an
    /// arbitrary point in the middle of a word, and the remaining audio starts the next segment.
    /// </summary>
    public sealed class VadSegmenter
    {
        public const int SampleRate = 16000;
        public const int FrameMs = 20;
        public const int FrameSamples = SampleRate * FrameMs / 1000; // 320

        private readonly short[] _frame = new short[FrameSamples];
        private readonly List<float> _frameRms = new();
        private int _frameCount;
        private readonly List<short> _segment = new();
        private bool _inSpeech;
        private int _silenceSamples;
        private double _noiseFloor = 0.004;
        private long _totalSamples;
        private long _segmentStartSample;

        public int SilenceMs { get; set; } = 350;
        public int MaxSeconds { get; set; } = 4;
        public double Threshold { get; set; } = 0.0012;
        public int MinSpeechMs { get; set; } = 240;

        /// <summary>Total samples accepted since construction or the last <see cref="Reset"/>.</summary>
        public long TotalSamples => _totalSamples;

        public static double ThresholdForSensitivity(string? sensitivity) => sensitivity switch
        {
            "low" => 0.006,
            "high" => 0.0003,
            _ => 0.0012
        };

        public void Reset()
        {
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] VAD 已重置 inSpeech={_inSpeech} bufferedSamples={_segment.Count}");
            _frameCount = 0;
            _segment.Clear();
            _frameRms.Clear();
            _inSpeech = false;
            _silenceSamples = 0;
            _noiseFloor = 0.004;
            _totalSamples = 0;
            _segmentStartSample = 0;
        }

        /// <summary>Feeds samples and appends every completed utterance to <paramref name="output"/>.</summary>
        public void Push(short[] samples, int count, IList<short[]> output)
        {
            if (output == null) return;
            var spans = new List<AudioSegmentSpan>();
            PushCore(samples, count, spans);
            foreach (var span in spans) output.Add(span.Samples);
        }

        /// <summary>Feeds samples and appends every completed utterance with its sample span.</summary>
        public void Push(short[] samples, int count, IList<AudioSegmentSpan> output) => PushCore(samples, count, output);

        /// <summary>Emits a partially buffered segment when stopping or switching channels.</summary>
        public void Flush(IList<short[]> output)
        {
            if (output == null) return;
            var spans = new List<AudioSegmentSpan>();
            FlushCore(spans);
            foreach (var span in spans) output.Add(span.Samples);
        }

        /// <summary>Flushes the buffered segment together with its sample span.</summary>
        public void Flush(IList<AudioSegmentSpan> output) => FlushCore(output);

        public void Push(short[] samples, IList<short[]> output) => Push(samples, samples?.Length ?? 0, output);
        public void Push(short[] samples, IList<AudioSegmentSpan> output) => Push(samples, samples?.Length ?? 0, output);


        /// <summary>
        /// Copies the utterance currently being spoken so streaming partial recognition can show
        /// the original text while the speaker is still talking. Returns false outside speech.
        /// </summary>
        public bool TryGetActiveSegment(out short[] samples, out long startSample)
        {
            samples = Array.Empty<short>();
            startSample = 0;
            var minSpeech = Math.Max(1, MinSpeechMs * SampleRate / 1000);
            if (!_inSpeech || _segment.Count < minSpeech) return false;
            var trim = _silenceSamples > 0 ? Math.Max(0, _silenceSamples - SampleRate / 10) : 0;
            var length = Math.Clamp(_segment.Count - trim, 0, _segment.Count);
            if (length <= 0) return false;
            samples = new short[length];
            _segment.CopyTo(0, samples, 0, length);
            startSample = _segmentStartSample;
            return true;
        }

        private void PushCore(short[] samples, int count, IList<AudioSegmentSpan> output)
        {
            if (samples == null || count <= 0 || output == null) return;
            var offset = 0;
            while (offset < count)
            {
                var copy = Math.Min(FrameSamples - _frameCount, count - offset);
                Array.Copy(samples, offset, _frame, _frameCount, copy);
                _frameCount += copy;
                offset += copy;
                _totalSamples += copy;
                if (_frameCount == FrameSamples)
                {
                    ProcessFrame(output, _totalSamples - FrameSamples, finalFrame: false);
                    _frameCount = 0;
                }
            }
        }

        private void FlushCore(IList<AudioSegmentSpan> output)
        {
            if (output == null) return;
            if (_frameCount > 0)
            {
                var frameStart = Math.Max(0, _totalSamples - _frameCount);
                Array.Clear(_frame, _frameCount, FrameSamples - _frameCount);
                ProcessFrame(output, frameStart, finalFrame: true);
                _frameCount = 0;
            }
            FinalizeSegment(output, trimTrailingSilence: true);
        }

        private void ProcessFrame(IList<AudioSegmentSpan> output, long frameStartSample, bool finalFrame = false)
        {
            double energy = 0;
            for (var i = 0; i < FrameSamples; i++)
            {
                var v = _frame[i] / 32768.0;
                energy += v * v;
            }
            var rms = Math.Sqrt(energy / FrameSamples);
            // Track the ambient level on every frame: falls quickly toward quiet frames and
            // rises very slowly, so continuous speech does not drag the floor up while quiet
            // playback (low system volume) still gets a threshold low enough to detect speech.
            if (rms < _noiseFloor) _noiseFloor = _noiseFloor * 0.7 + rms * 0.3;
            else _noiseFloor = _noiseFloor * 0.9995 + rms * 0.0005;
            _noiseFloor = Math.Max(0.0001, _noiseFloor);
            // Adaptive threshold: relative to the measured ambient level, with a low absolute
            // floor so a quiet channel can still produce segments.
            var effectiveThreshold = Math.Min(0.12, Math.Max(Math.Max(Threshold, 0.00015), _noiseFloor * 1.35));
            var speech = rms >= effectiveThreshold;

            if (!_inSpeech)
            {
                if (!speech) return;
                _inSpeech = true;
                _segment.Clear();
                _frameRms.Clear();
                _silenceSamples = 0;
                _segmentStartSample = frameStartSample;
            }

            _segment.AddRange(_frame);
            _frameRms.Add((float)rms);

            if (speech)
            {
                _silenceSamples = 0;
            }
            else
            {
                _silenceSamples += FrameSamples;
                if (!finalFrame && _silenceSamples >= Math.Max(FrameSamples, SilenceMs * SampleRate / 1000))
                {
                    FinalizeSegment(output, trimTrailingSilence: true);
                    return;
                }
            }

            var maxSamples = Math.Max(SampleRate, MaxSeconds * SampleRate);
            if (!finalFrame && _segment.Count >= maxSamples)
            {
                EmitMaxLengthSplit(output, maxSamples);
            }
        }

        /// <summary>
        /// Reaches the maximum segment length. Picks the quietest frame in the last 1.5 s as the
        /// split point so the cut lands in a breath/pause between words; if speech is continuous,
        /// cuts shortly before the hard limit and keeps the tail for the next segment.
        /// </summary>
        private void EmitMaxLengthSplit(IList<AudioSegmentSpan> output, int maxSamples)
        {
            var totalFrames = Math.Min(_frameRms.Count, _segment.Count / FrameSamples);
            var maxFrames = Math.Max(1, maxSamples / FrameSamples);
            if (totalFrames <= 1)
            {
                FinalizeSegment(output, trimTrailingSilence: false);
                return;
            }

            var minKeepFrames = Math.Min(maxFrames / 2, Math.Max(1, 300 / FrameMs));
            var minSpeechFrames = Math.Max(1, MinSpeechMs / FrameMs);
            var searchEnd = Math.Max(minSpeechFrames, maxFrames - minKeepFrames);
            searchEnd = Math.Min(searchEnd, totalFrames - 1);
            var lookbackFrames = Math.Min(maxFrames / 2, 1500 / FrameMs);
            var searchStart = Math.Max(minSpeechFrames, maxFrames - lookbackFrames);
            searchStart = Math.Min(searchStart, searchEnd);

            var avgRms = 0.0;
            for (var i = searchStart; i <= searchEnd; i++) avgRms += _frameRms[i];
            avgRms /= Math.Max(1, searchEnd - searchStart + 1);

            var cutFrame = -1;
            var bestRms = double.MaxValue;
            for (var i = searchStart; i <= searchEnd; i++)
            {
                var value = _frameRms[i];
                if (value > avgRms * 0.55 && value > 0.012) continue;
                if (value <= bestRms + 1e-6)
                {
                    bestRms = Math.Min(bestRms, value);
                    cutFrame = i;
                }
            }
            if (cutFrame <= 0)
                cutFrame = Math.Min(totalFrames - 1, Math.Max(1, maxFrames - minKeepFrames));

            var cutSamples = cutFrame * FrameSamples;
            if (cutSamples < SampleRate * MinSpeechMs / 1000 || cutSamples >= _segment.Count)
            {
                FinalizeSegment(output, trimTrailingSilence: false);
                return;
            }

            var segment = new short[cutSamples];
            _segment.CopyTo(0, segment, 0, cutSamples);
            output.Add(new AudioSegmentSpan
            {
                Samples = segment,
                StartSample = _segmentStartSample,
                EndSample = _segmentStartSample + cutSamples
            });
            Diagnostics.Logger.Debug($"[RealtimeSubtitle] VAD 达到最大时长分段 startSample={_segmentStartSample} samples={cutSamples} durationMs={cutSamples * 1000 / SampleRate}");

            _segment.RemoveRange(0, cutSamples);
            _frameRms.RemoveRange(0, Math.Min(cutFrame, _frameRms.Count));
            _segmentStartSample += cutSamples;
            _silenceSamples = Math.Min(_silenceSamples, _segment.Count);
            if (_segment.Count == 0)
            {
                _inSpeech = false;
                _silenceSamples = 0;
                _segmentStartSample = 0;
            }
        }

        private void FinalizeSegment(IList<AudioSegmentSpan> output, bool trimTrailingSilence)
        {
            if (!_inSpeech)
            {
                _segment.Clear();
                _frameRms.Clear();
                _silenceSamples = 0;
                return;
            }

            var trim = 0;
            if (trimTrailingSilence && _silenceSamples > 0)
            {
                // Keep 100 ms of trailing silence so soft word endings are not cut off.
                var keepSilence = SampleRate / 10;
                trim = Math.Max(0, _silenceSamples - keepSilence);
            }
            var length = Math.Clamp(_segment.Count - trim, 0, Math.Max(SampleRate, MaxSeconds * SampleRate));
            var speechLike = _segment.Count - _silenceSamples;
            if (length > 0 && speechLike >= Math.Max(1, MinSpeechMs * SampleRate / 1000))
            {
                var segment = new short[length];
                _segment.CopyTo(0, segment, 0, length);
                output.Add(new AudioSegmentSpan
                {
                    Samples = segment,
                    StartSample = _segmentStartSample,
                    EndSample = _segmentStartSample + length
                });
                Diagnostics.Logger.Debug($"[RealtimeSubtitle] VAD 分段完成 startSample={_segmentStartSample} samples={length} durationMs={length * 1000 / SampleRate} speechMs={speechLike * 1000 / SampleRate}");
            }

            _segment.Clear();
            _frameRms.Clear();
            _inSpeech = false;
            _silenceSamples = 0;
            _segmentStartSample = 0;
        }
    }
}
