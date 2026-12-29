using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Services.WebRemote.Voice;

namespace LibmpvIptvClient.Services.RealtimeSubtitle
{
    public sealed class SpeechSegmentResult
    {
        public string Text { get; init; } = "";
        public string DetectedLanguage { get; init; } = "";
        public string RawText { get; init; } = "";
        public DateTime AudioStartUtc { get; init; }
        public DateTime AudioEndUtc { get; init; }
    }

    /// <summary>
    /// Runs the audio pipeline: WASAPI loopback -> VAD segmentation -> single-worker local
    /// SenseVoice recognition. One utterance in flight at a time keeps CPU and memory predictable.
    /// </summary>
    public sealed class RealtimeSpeechService : IDisposable
    {
        private sealed class QueuedAudioSegment
        {
            public short[] Samples { get; init; } = Array.Empty<short>();
            public DateTime AudioStartUtc { get; init; }
            public DateTime AudioEndUtc { get; init; }
        }

        private readonly object _gate = new();
        private AudioLoopbackCapture? _capture;
        private VadSegmenter _vad = new VadSegmenter();
        private Channel<QueuedAudioSegment>? _queue;
        private CancellationTokenSource? _cts;
        private Task? _worker;
        private long _vadOriginSample;
        private int _runId;
        private volatile bool _paused;

        public event Action<SpeechSegmentResult>? SegmentRecognized;
        public event Action<Exception>? Error;

        public bool IsRunning { get; private set; }
        public bool IsPaused => _paused;

        public void Start(RealtimeTranslationConfig config)
        {
            config ??= new RealtimeTranslationConfig();
            config.Normalize();

            Stop();

            if (!VoiceModelStore.IsInstalled(null))
                throw new InvalidOperationException("The offline speech recognition model is not installed.");

            var vad = new VadSegmenter
            {
                SilenceMs = Math.Clamp(config.SegmentSilenceMs, 250, 2000),
                MaxSeconds = Math.Clamp(config.SegmentMaxSeconds, 2, 15),
                Threshold = VadSegmenter.ThresholdForSensitivity(config.VadSensitivity)
            };
            // Never drop recognized speech: every utterance must be transcribed and translated,
            // even when recognition temporarily falls behind the speaker.
            var queue = Channel.CreateUnbounded<QueuedAudioSegment>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true
            });
            var cts = new CancellationTokenSource();
            int runId;
            lock (_gate)
            {
                runId = ++_runId;
                _vad = vad;
                _queue = queue;
                _cts = cts;
                _vadOriginSample = 0;
                _paused = false;
            }

            _worker = Task.Run(() => WorkerLoopAsync(queue, cts.Token, runId));

            var capture = new AudioLoopbackCapture();
            capture.ChunkAvailable += OnChunkAvailable;
            capture.Failed += OnCaptureFailed;
            _capture = capture;
            try
            {
                capture.Start();
            }
            catch
            {
                Stop();
                throw;
            }
            IsRunning = true;

            // Warm the recognizer off the UI thread so the first sentence is not held up by model load.
            try { OfflineSpeechRecognizer.Warm(null); } catch { }
        }

        public void Stop()
        {
            AudioLoopbackCapture? capture;
            Channel<QueuedAudioSegment>? queue;
            CancellationTokenSource? cts;
            lock (_gate)
            {
                _runId++;
                capture = _capture;
                _capture = null;
                queue = _queue;
                _queue = null;
                cts = _cts;
                _cts = null;
                IsRunning = false;
                _paused = false;
            }

            if (capture != null)
            {
                capture.ChunkAvailable -= OnChunkAvailable;
                capture.Failed -= OnCaptureFailed;
                try { capture.Stop(); } catch { }
                try { capture.Dispose(); } catch { }
            }
            try { queue?.Writer.TryComplete(); } catch { }
            try { cts?.Cancel(); } catch { }
            try { cts?.Dispose(); } catch { }
        }

        public void SetPaused(bool paused)
        {
            _paused = paused;
            lock (_gate)
            {
                // Drop the partial utterance so paused audio is never stitched to resumed audio.
                try { _vad.Reset(); } catch { }
                if (paused && _queue != null)
                {
                    while (_queue.Reader.TryRead(out _)) { }
                }
            }
        }

        private void OnChunkAvailable(CapturedAudioChunk chunk)
        {
            if (_paused || chunk == null || chunk.Samples == null || chunk.Samples.Length == 0) return;
            try
            {
                var spans = new List<AudioSegmentSpan>();
                Channel<QueuedAudioSegment>? queue;
                long origin;
                lock (_gate)
                {
                    if (_queue == null) return;
                    // Reset() restarts the VAD sample counter; re-anchor it to the capture timeline.
                    if (_vad.TotalSamples == 0) _vadOriginSample = chunk.StartSample;
                    origin = _vadOriginSample;
                    _vad.Push(chunk.Samples, chunk.Samples.Length, spans);
                    queue = _queue;
                }
                foreach (var span in spans)
                {
                    var absoluteStart = span.StartSample + origin;
                    var absoluteEnd = span.EndSample + origin;
                    var startUtc = chunk.TimelineOriginUtc.AddSeconds(
                        absoluteStart / (double)AudioLoopbackCapture.TargetSampleRate);
                    var endUtc = chunk.TimelineOriginUtc.AddSeconds(
                        absoluteEnd / (double)AudioLoopbackCapture.TargetSampleRate);
                    queue?.Writer.TryWrite(new QueuedAudioSegment
                    {
                        Samples = span.Samples,
                        AudioStartUtc = startUtc,
                        AudioEndUtc = endUtc
                    });
                }
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex);
            }
        }

        private void OnCaptureFailed(Exception ex)
        {
            Logger.Warn("[RealtimeSubtitle] audio capture failed: " + ex.Message);
            Error?.Invoke(ex);
        }

        private async Task WorkerLoopAsync(Channel<QueuedAudioSegment> queue, CancellationToken ct, int runId)
        {
            try
            {
                while (await queue.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (queue.Reader.TryRead(out var segment))
                    {
                        if (ct.IsCancellationRequested) return;
                        try
                        {
                            var detail = await OfflineSpeechRecognizer.For(null)
                                .TranscribeDetailedAsync(new VoiceAudioClip { Samples = segment.Samples }, ct)
                                .ConfigureAwait(false);
                            if (ct.IsCancellationRequested || Volatile.Read(ref _runId) != runId) continue;
                            if (string.IsNullOrWhiteSpace(detail.Text)) continue;
                            Logger.Info(
                                $"[RealtimeSubtitle] asr lang={(string.IsNullOrWhiteSpace(detail.Language) ? "unknown" : detail.Language)} " +
                                $"chars={detail.Text.Length}");
                            SegmentRecognized?.Invoke(new SpeechSegmentResult
                            {
                                Text = detail.Text,
                                DetectedLanguage = detail.Language,
                                RawText = detail.RawText,
                                AudioStartUtc = segment.AudioStartUtc,
                                AudioEndUtc = segment.AudioEndUtc
                            });
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn("[RealtimeSubtitle] recognition failed: " + ex.Message);
                            Error?.Invoke(ex);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Warn("[RealtimeSubtitle] recognition worker stopped: " + ex.Message);
                Error?.Invoke(ex);
            }
        }

        public void Dispose()
        {
            Stop();
            try { _worker?.Wait(300); } catch { }
        }
    }
}
