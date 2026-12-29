using System;
using System.Collections.Generic;

namespace LibmpvIptvClient.Services.RealtimeSubtitle
{
    /// <summary>
    /// Energy-based voice activity detector for 16 kHz mono audio. Frames are 20 ms; a segment ends
    /// after the configured trailing silence or at the maximum length, and very short noise bursts
    /// are discarded.
    /// </summary>
    public sealed class VadSegmenter
    {
        public const int SampleRate = 16000;
        public const int FrameMs = 20;
        public const int FrameSamples = SampleRate * FrameMs / 1000; // 320

        private readonly short[] _frame = new short[FrameSamples];
        private int _frameCount;
        private readonly List<short> _segment = new();
        private bool _inSpeech;
        private int _silenceSamples;
        private double _noiseFloor = 0.006;

        public int SilenceMs { get; set; } = 500;
        public int MaxSeconds { get; set; } = 6;
        public double Threshold { get; set; } = 0.02;
        public int MinSpeechMs { get; set; } = 240;

        public static double ThresholdForSensitivity(string? sensitivity) => sensitivity switch
        {
            "low" => 0.035,
            "high" => 0.010,
            _ => 0.02
        };

        public void Reset()
        {
            _frameCount = 0;
            _segment.Clear();
            _inSpeech = false;
            _silenceSamples = 0;
            _noiseFloor = 0.006;
        }

        /// <summary>Feeds samples and appends every completed utterance to <paramref name="output"/>.</summary>
        public void Push(short[] samples, int count, IList<short[]> output)
        {
            if (samples == null || count <= 0) return;
            var offset = 0;
            while (offset < count)
            {
                var copy = Math.Min(FrameSamples - _frameCount, count - offset);
                Array.Copy(samples, offset, _frame, _frameCount, copy);
                _frameCount += copy;
                offset += copy;
                if (_frameCount == FrameSamples)
                {
                    ProcessFrame(output);
                    _frameCount = 0;
                }
            }
        }

        /// <summary>Emits a partially buffered segment when stopping or switching channels.</summary>
        public void Flush(IList<short[]> output)
        {
            if (_frameCount > 0)
            {
                Array.Clear(_frame, _frameCount, FrameSamples - _frameCount);
                ProcessFrame(output, finalFrame: true);
                _frameCount = 0;
            }
            FinalizeSegment(output, trimTrailingSilence: true);
        }

        public void Push(short[] samples, IList<short[]> output) => Push(samples, samples?.Length ?? 0, output);

        private void ProcessFrame(IList<short[]> output, bool finalFrame = false)
        {
            double energy = 0;
            for (var i = 0; i < FrameSamples; i++)
            {
                var v = _frame[i] / 32768.0;
                energy += v * v;
            }
            var rms = Math.Sqrt(energy / FrameSamples);
            // Adaptive floor: silence lowers it slowly; loud audio raises it only while not speaking.
            var effectiveThreshold = Math.Min(0.12, Math.Max(Threshold, _noiseFloor * 2.2));
            var speech = rms >= effectiveThreshold;

            if (!_inSpeech)
            {
                if (!speech)
                {
                    _noiseFloor = _noiseFloor * 0.96 + rms * 0.04;
                    return;
                }
                _inSpeech = true;
                _segment.Clear();
                _silenceSamples = 0;
            }

            _segment.AddRange(_frame);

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
                FinalizeSegment(output, trimTrailingSilence: false);
            }
        }

        private void FinalizeSegment(IList<short[]> output, bool trimTrailingSilence)
        {
            if (!_inSpeech)
            {
                _segment.Clear();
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
                output.Add(segment);
            }

            _segment.Clear();
            _inSilenceAfterSegment = true;
            _inSpeech = false;
            _silenceSamples = 0;
        }

        private bool _inSilenceAfterSegment;
    }
}
