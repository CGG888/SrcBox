using System;
using System.Collections.Generic;
using NAudio.Wave;

namespace LibmpvIptvClient.Services.RealtimeSubtitle
{
    /// <summary>
    /// Captures the default Windows output device through WASAPI loopback and converts it to 16 kHz
    /// mono 16-bit PCM. A small streaming linear resampler avoids a Media Foundation dependency and
    /// works for both float and PCM capture formats.
    /// </summary>
    public sealed class AudioLoopbackCapture : IDisposable
    {
        public const int TargetSampleRate = 16000;

        private WasapiLoopbackCapture? _capture;
        private readonly object _gate = new object();
        private readonly List<float> _resampleBuffer = new();
        private double _resamplePosition;
        private double _ratio = 1.0;
        private bool _disposed;

        /// <summary>Raised on the capture thread with 16 kHz mono samples.</summary>
        public event Action<short[]>? SamplesAvailable;
        public event Action<Exception>? Failed;

        public bool IsCapturing { get; private set; }

        public void Start()
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(AudioLoopbackCapture));
                if (IsCapturing) return;
                _resampleBuffer.Clear();
                _resamplePosition = 0;
                _ratio = 1.0;
            }

            WasapiLoopbackCapture? capture = null;
            try
            {
                capture = new WasapiLoopbackCapture();
                var format = capture.WaveFormat;
                lock (_gate)
                {
                    _ratio = format.SampleRate > 0 ? (double)format.SampleRate / TargetSampleRate : 1.0;
                    _capture = capture;
                }
                capture.DataAvailable += OnDataAvailable;
                capture.RecordingStopped += OnRecordingStopped;
                capture.StartRecording();
                IsCapturing = true;
            }
            catch (Exception ex)
            {
                try { if (capture != null) { capture.DataAvailable -= OnDataAvailable; capture.RecordingStopped -= OnRecordingStopped; capture.Dispose(); } } catch { }
                lock (_gate) { _capture = null; }
                IsCapturing = false;
                Failed?.Invoke(ex);
                throw;
            }
        }

        public void Stop()
        {
            WasapiLoopbackCapture? capture;
            lock (_gate)
            {
                capture = _capture;
                _capture = null;
                IsCapturing = false;
            }
            if (capture == null) return;
            try { capture.DataAvailable -= OnDataAvailable; } catch { }
            try { capture.RecordingStopped -= OnRecordingStopped; } catch { }
            try { capture.StopRecording(); } catch { }
            try { capture.Dispose(); } catch { }
            lock (_gate) { _resampleBuffer.Clear(); _resamplePosition = 0; }
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            if (e.Exception != null) Failed?.Invoke(e.Exception);
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            if (e.BytesRecorded <= 0) return;
            try
            {
                var capture = sender as WasapiLoopbackCapture ?? _capture;
                if (capture == null) return;
                var mono = ConvertToMono(e.Buffer, e.BytesRecorded, capture.WaveFormat);
                if (mono.Length == 0) return;
                var pcm = Resample(mono);
                if (pcm.Length > 0) SamplesAvailable?.Invoke(pcm);
            }
            catch (Exception ex)
            {
                Failed?.Invoke(ex);
            }
        }

        private static float[] ConvertToMono(byte[] buffer, int bytesRecorded, WaveFormat format)
        {
            var channels = Math.Max(1, format.Channels);
            var bytesPerSample = Math.Max(1, format.BitsPerSample / 8);
            var frameSize = channels * bytesPerSample;
            if (frameSize <= 0) return Array.Empty<float>();
            var frames = bytesRecorded / frameSize;
            if (frames <= 0) return Array.Empty<float>();

            var result = new float[frames];
            var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat;
            var bits = format.BitsPerSample;

            for (var i = 0; i < frames; i++)
            {
                var frameOffset = i * frameSize;
                double sum = 0;
                for (var ch = 0; ch < channels; ch++)
                {
                    var offset = frameOffset + ch * bytesPerSample;
                    float value;
                    if (isFloat && bits == 32)
                        value = BitConverter.ToSingle(buffer, offset);
                    else if (!isFloat && bits == 16)
                        value = BitConverter.ToInt16(buffer, offset) / 32768f;
                    else if (!isFloat && bits == 24)
                    {
                        int v = buffer[offset] | (buffer[offset + 1] << 8) | ((sbyte)buffer[offset + 2] << 16);
                        value = v / 8388608f;
                    }
                    else if (!isFloat && bits == 32)
                        value = BitConverter.ToInt32(buffer, offset) / 2147483648f;
                    else if (isFloat && bits == 64)
                        value = (float)BitConverter.ToDouble(buffer, offset);
                    else
                        value = 0;
                    sum += value;
                }
                var mono = (float)(sum / channels);
                if (float.IsNaN(mono) || float.IsInfinity(mono)) mono = 0;
                result[i] = Math.Clamp(mono, -1f, 1f);
            }
            return result;
        }

        private short[] Resample(float[] input)
        {
            lock (_gate)
            {
                if (input.Length == 0) return Array.Empty<short>();
                _resampleBuffer.AddRange(input);
                if (_ratio <= 0) _ratio = 1.0;

                var output = new List<short>((int)(_resampleBuffer.Count / _ratio) + 2);
                // Bound the buffer if something stalls; linear interpolation only needs two samples ahead.
                if (_resampleBuffer.Count > TargetSampleRate * 30)
                {
                    _resampleBuffer.RemoveRange(0, _resampleBuffer.Count - TargetSampleRate * 10);
                    _resamplePosition = 0;
                }

                while (_resamplePosition + 1 < _resampleBuffer.Count)
                {
                    var index = (int)_resamplePosition;
                    var frac = _resamplePosition - index;
                    var sample = _resampleBuffer[index] * (1 - frac) + _resampleBuffer[index + 1] * frac;
                    output.Add((short)Math.Clamp(Math.Round(sample * 32767.0), short.MinValue, short.MaxValue));
                    _resamplePosition += _ratio;
                }

                var consume = (int)Math.Floor(_resamplePosition);
                if (consume > 1)
                {
                    // Keep one sample so interpolation continues seamlessly across buffers.
                    var remove = Math.Min(consume - 1, _resampleBuffer.Count - 1);
                    if (remove > 0)
                    {
                        _resampleBuffer.RemoveRange(0, remove);
                        _resamplePosition -= remove;
                    }
                }
                return output.ToArray();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            lock (_gate) { _resampleBuffer.Clear(); }
        }
    }
}
