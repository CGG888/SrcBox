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
        /// <summary>Stable identity of one spoken utterance (its capture sample position).</summary>
        public long SegmentId { get; init; }
        /// <summary>True for in-progress snapshots of the current utterance, false for the final result.</summary>
        public bool IsPartial { get; init; }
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
            public long SegmentId { get; init; }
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
        private DateTime _timelineOriginUtc;

        public event Action<SpeechSegmentResult>? SegmentRecognized;
        /// <summary>Raised while an utterance is still in progress so the UI can grow the original text.</summary>
        public event Action<SpeechSegmentResult>? PartialRecognized;
        public event Action<Exception>? Error;

        public bool IsRunning { get; private set; }
        public bool IsPaused => _paused;

        public void Start(RealtimeTranslationConfig config)
        {
            config ??= new RealtimeTranslationConfig();
            config.Normalize();

            Stop();

            if (!VoiceModelStore.IsInstalled(null))
            {
                Logger.Error($"[RealtimeSubtitle] 实时语音服务启动失败 reason=model_missing directory={VoiceModelStore.Resolve(null)}");
                throw new InvalidOperationException("The offline speech recognition model is not installed.");
            }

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
            _ = Task.Run(() => PartialLoopAsync(queue, cts.Token, runId));

            var capture = new AudioLoopbackCapture();
            capture.ChunkAvailable += OnChunkAvailable;
            capture.Failed += OnCaptureFailed;
            _capture = capture;
            try
            {
                capture.Start();
            }
            catch (Exception ex)
            {
                Logger.Error($"[RealtimeSubtitle] 实时语音服务启动失败 reason=capture_start error={ex.GetType().Name}: {ex.Message}");
                Stop();
                throw;
            }
            IsRunning = true;
            Logger.Info($"[RealtimeSubtitle] 实时语音服务已启动 silenceMs={vad.SilenceMs} maxSeconds={vad.MaxSeconds} threshold={vad.Threshold:0.000} sensitivity={config.VadSensitivity}");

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
                Logger.Info("[RealtimeSubtitle] 实时语音服务已停止");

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
            Logger.Debug($"[RealtimeSubtitle] 实时语音服务暂停状态变更 paused={paused}");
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
                    _timelineOriginUtc = chunk.TimelineOriginUtc;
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
                        AudioEndUtc = endUtc,
                        SegmentId = absoluteStart
                    });
                }
            }
            catch (Exception ex)
            {
                Logger.Debug($"[RealtimeSubtitle] 音频分段处理失败 error={ex.GetType().Name}: {ex.Message}");
                Error?.Invoke(ex);
            }
        }

        private void OnCaptureFailed(Exception ex)
        {
            Logger.Warn($"[RealtimeSubtitle] 音频采集失败 error={ex.GetType().Name}: {ex.Message}");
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
                            if (string.IsNullOrWhiteSpace(detail.Text))
                            {
                                Logger.Debug($"[RealtimeSubtitle] 语音识别结果为空 segmentId={segment.SegmentId} samples={segment.Samples.Length}");
                                continue;
                            }
                            if (!detail.IsSpeechEvent)
                            {
                                Logger.Debug($"[RealtimeSubtitle] 跳过非语音事件 event={detail.Event} chars={detail.Text.Length} segmentId={segment.SegmentId}");
                                continue;
                            }
                            Logger.Info(
                                $"[RealtimeSubtitle] 语音识别完成 lang={(string.IsNullOrWhiteSpace(detail.Language) ? "unknown" : detail.Language)} chars={detail.Text.Length} event={detail.Event} segmentId={segment.SegmentId} samples={segment.Samples.Length}");
                            SegmentRecognized?.Invoke(new SpeechSegmentResult
                            {
                                Text = detail.Text,
                                DetectedLanguage = detail.Language,
                                RawText = detail.RawText,
                                AudioStartUtc = segment.AudioStartUtc,
                                AudioEndUtc = segment.AudioEndUtc,
                                SegmentId = segment.SegmentId
                            });
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn($"[RealtimeSubtitle] 语音识别失败 segmentId={segment.SegmentId} error={ex.GetType().Name}: {ex.Message}");
                            Error?.Invoke(ex);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Error($"[RealtimeSubtitle] 语音识别工作线程异常停止 error={ex.GetType().Name}: {ex.Message}");
                Error?.Invoke(ex);
            }
        }

        /// <summary>
        /// Every ~500 ms decodes a snapshot of the utterance in progress so the original text can
        /// grow while the speaker is still talking. Skips work while a final segment is queued so
        /// streaming snapshots never delay the authoritative result.
        /// </summary>
        private async Task PartialLoopAsync(Channel<QueuedAudioSegment> queue, CancellationToken ct, int runId)
        {
            long lastSegmentId = long.MinValue;
            var lastLength = 0;
            while (!ct.IsCancellationRequested)
            {
                // Short utterances refresh faster; long ones back off slightly to save CPU.
                var delayMs = lastLength > 0 && lastLength < AudioLoopbackCapture.TargetSampleRate * 3 ? 400 : 550;
                try { await Task.Delay(delayMs, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                if (ct.IsCancellationRequested || Volatile.Read(ref _runId) != runId) return;
                if (_paused) continue;

                short[]? snapshot = null;
                long startSample = 0;
                long origin = 0;
                DateTime timelineOrigin;
                lock (_gate)
                {
                    if (_queue == null) return;
                    if (!_vad.TryGetActiveSegment(out snapshot, out startSample))
                    {
                        lastSegmentId = long.MinValue;
                        lastLength = 0;
                        continue;
                    }
                    origin = _vadOriginSample;
                    timelineOrigin = _timelineOriginUtc;
                }
                if (snapshot == null || snapshot.Length < AudioLoopbackCapture.TargetSampleRate / 2) continue;
                var segmentId = startSample + origin;
                if (segmentId == lastSegmentId && snapshot.Length - lastLength < 1600) continue;
                if (queue.Reader.Count > 0) continue;
                lastSegmentId = segmentId;
                lastLength = snapshot.Length;
                try
                {
                    var detail = await OfflineSpeechRecognizer.For(null)
                        .TranscribeDetailedAsync(new VoiceAudioClip { Samples = snapshot }, ct)
                        .ConfigureAwait(false);
                    if (ct.IsCancellationRequested || Volatile.Read(ref _runId) != runId) return;
                    if (string.IsNullOrWhiteSpace(detail.Text)) continue;
                    if (!detail.IsSpeechEvent) continue;
                    var startUtc = timelineOrigin.AddSeconds(segmentId / (double)AudioLoopbackCapture.TargetSampleRate);
                    var endUtc = timelineOrigin.AddSeconds((segmentId + snapshot.Length) / (double)AudioLoopbackCapture.TargetSampleRate);
                    PartialRecognized?.Invoke(new SpeechSegmentResult
                    {
                        Text = detail.Text,
                        DetectedLanguage = detail.Language,
                        RawText = detail.RawText,
                        AudioStartUtc = startUtc,
                        AudioEndUtc = endUtc,
                        SegmentId = segmentId,
                        IsPartial = true
                    });
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    Logger.Debug($"[RealtimeSubtitle] 语音片段识别失败 error={ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            Logger.Debug("[RealtimeSubtitle] 实时语音服务已释放");
            Stop();
            try { _worker?.Wait(300); } catch { }
        }
    }
}
