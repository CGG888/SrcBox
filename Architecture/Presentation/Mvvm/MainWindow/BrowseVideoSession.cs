using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow
{
    /// <summary>
    /// Browse scheduling backed by real video-output preview engines. Rotation keeps a single live
    /// decoder on the active tile and freezes finished tiles as snapshots so no channel stays
    /// connected after its turn; the live wall runs one decoder per tile for true simultaneous
    /// playback.
    /// </summary>
    public interface IBrowseVideoRunSession : IBrowseRunSession
    {
        bool IsVideoOutput { get; }
        event Action? FallbackSuggested;
    }

    public sealed class BrowseVideoSession : IBrowseVideoRunSession
    {
        public const int DefaultStartTimeoutSeconds = 6;
        public const int DefaultDwellSeconds = 3;
        public const int DefaultPollIntervalMilliseconds = 50;
        public const int DefaultFailureCooldownSeconds = 30;

        private readonly Channel?[] _channels;
        private readonly Func<int, IBrowseVideoPreviewEngine> _createEngine;
        private readonly List<IBrowseVideoPreviewEngine> _createdEngines = new();
        private readonly object _enginesSync = new();
        private readonly Channel?[] _slotChannels;
        private readonly int[] _slotPlaylistIndices;
        private readonly Func<Channel, string?> _resolveUrl;
        private readonly BrowsePlaybackMode _mode;
        private readonly int _startTimeoutMs;
        private readonly int _dwellMs;
        private readonly int _pollIntervalMs;
        private readonly int _failureCooldownMs;
        private readonly BrowseSlotState[] _states;
        private readonly DateTime[] _retryAfterUtc;
        private readonly bool[] _failedSlots;
        private readonly int _stride;
        private readonly object _sync = new();
        private long _revision;
        private int _activeIndex = -1;
        private int _everLive;
        private int _fallbackRaised;
        private bool _disposed;

        public bool IsVideoOutput => true;
        public int SlotCount => _slotChannels.Length;
        public int ChannelCount { get; }
        public int ActiveIndex => Volatile.Read(ref _activeIndex);

        public Channel? GetChannel(int slotIndex) => Volatile.Read(ref _slotChannels[slotIndex]);

        /// <summary>Raised on worker threads whenever a tile changes state or channel.</summary>
        public event Action<BrowseSlotUpdate>? Updated;
        /// <summary>Raised on worker threads with the active tile index, or -1 in live-wall mode.</summary>
        public event Action<int>? ActiveSlotChanged;
        /// <summary>Raised once when every visible video tile failed before any tile went live.</summary>
        public event Action? FallbackSuggested;

        public BrowseVideoSession(
            IReadOnlyList<Channel> channels,
            int gridSize,
            Func<int, IBrowseVideoPreviewEngine> createEngine,
            Func<Channel, string?> resolveUrl,
            BrowsePlaybackMode mode = BrowsePlaybackMode.Thumbnails,
            int startTimeoutMs = DefaultStartTimeoutSeconds * 1000,
            int dwellMs = DefaultDwellSeconds * 1000,
            int pollIntervalMs = DefaultPollIntervalMilliseconds,
            int failureCooldownMs = DefaultFailureCooldownSeconds * 1000)
        {
            if (gridSize <= 0) throw new ArgumentOutOfRangeException(nameof(gridSize));
            if (startTimeoutMs <= 0) throw new ArgumentOutOfRangeException(nameof(startTimeoutMs));
            if (dwellMs < 0) throw new ArgumentOutOfRangeException(nameof(dwellMs));
            if (pollIntervalMs <= 0) throw new ArgumentOutOfRangeException(nameof(pollIntervalMs));
            if (failureCooldownMs < 0) throw new ArgumentOutOfRangeException(nameof(failureCooldownMs));
            _createEngine = createEngine ?? throw new ArgumentNullException(nameof(createEngine));
            _resolveUrl = resolveUrl ?? throw new ArgumentNullException(nameof(resolveUrl));
            _mode = mode == BrowsePlaybackMode.LiveWall ? BrowsePlaybackMode.LiveWall : BrowsePlaybackMode.Thumbnails;
            ChannelCount = channels?.Count ?? 0;
            int expectedEngines = Math.Min(gridSize, ChannelCount);

            _channels = new Channel?[ChannelCount];
            for (int i = 0; i < ChannelCount; i++) _channels[i] = channels![i];
            _slotChannels = new Channel?[gridSize];
            _slotPlaylistIndices = new int[gridSize];
            for (int i = 0; i < gridSize; i++)
            {
                _slotPlaylistIndices[i] = i < expectedEngines ? i : -1;
                if (i < expectedEngines) _slotChannels[i] = _channels[i];
            }
            _startTimeoutMs = startTimeoutMs;
            _dwellMs = dwellMs;
            _pollIntervalMs = pollIntervalMs;
            _failureCooldownMs = failureCooldownMs;
            _states = new BrowseSlotState[gridSize];
            _retryAfterUtc = new DateTime[ChannelCount];
            _failedSlots = new bool[gridSize];
            for (int i = 0; i < gridSize; i++)
                _states[i] = _slotChannels[i] == null ? BrowseSlotState.Empty : BrowseSlotState.Pending;

            // Live-wall lanes visit the whole playlist with a coprime stride so lanes diverge.
            _stride = expectedEngines > 0 ? expectedEngines : 1;
            if (_mode == BrowsePlaybackMode.LiveWall && ChannelCount > expectedEngines)
            {
                for (int candidate = expectedEngines; candidate >= 1; candidate--)
                {
                    if (Gcd(ChannelCount, candidate) == 1)
                    {
                        _stride = candidate;
                        break;
                    }
                }
            }
        }

        public Task RunAsync(CancellationToken cancellationToken)
        {
            if (ChannelCount == 0)
            {
                Logger.Debug($"[Browse] 视频会话跳过 action=run reason=no-channels mode={_mode}");
                return Task.CompletedTask;
            }
            Logger.Debug($"[Browse] 视频会话启动 mode={_mode} grid={SlotCount} channels={ChannelCount} dwell={_dwellMs}ms stride={_stride} startTimeout={_startTimeoutMs}ms poll={_pollIntervalMs}ms cooldown={_failureCooldownMs}ms");
            return _mode == BrowsePlaybackMode.LiveWall
                ? RunLiveWallAsync(cancellationToken)
                : RunRotationAsync(cancellationToken);
        }

        private async Task RunLiveWallAsync(CancellationToken cancellationToken)
        {
            int workersCount = Math.Min(SlotCount, ChannelCount);
            var workers = new Task[workersCount];
            for (int i = 0; i < workersCount; i++)
            {
                int slot = i;
                workers[i] = Task.Run(() => RunLiveWallSlotAsync(slot, cancellationToken), cancellationToken);
            }
            Logger.Debug($"[Browse] 视频实时墙工作线程已启动 workers={workersCount} channels={ChannelCount}");
            try
            {
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal exit path.
            }
        }

        private async Task RunLiveWallSlotAsync(int slot, CancellationToken cancellationToken)
        {
            IBrowseVideoPreviewEngine? engine = null;
            int playlistIndex = slot;
            try
            {
                engine = CreateEngineForSlot(slot);
                while (!cancellationToken.IsCancellationRequested)
                {
                    playlistIndex = await FindReadyChannelAsync(playlistIndex, cancellationToken).ConfigureAwait(false);
                    var channel = _channels[playlistIndex]!;
                    BindSlot(slot, playlistIndex, channel);
                    Publish(slot, BrowseSlotState.Loading, null);

                    string? url = null;
                    try { url = _resolveUrl(channel); }
                    catch (Exception ex) { Logger.Debug($"[Browse] 解析视频格地址异常 slot={slot + 1} channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}"); }
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        Logger.Warn($"[Browse] 视频格没有可用地址 slot={slot + 1} channel='{channel.Name}' action=skip");
                        MarkUnavailable(slot, playlistIndex, null);
                        playlistIndex = (playlistIndex + _stride) % ChannelCount;
                        continue;
                    }

                    if (!await LoadAndWaitForFirstFrameAsync(slot, engine, playlistIndex, channel, url!, cancellationToken).ConfigureAwait(false))
                    {
                        if (cancellationToken.IsCancellationRequested) break;
                        MarkUnavailable(slot, playlistIndex, null);
                        playlistIndex = (playlistIndex + _stride) % ChannelCount;
                        continue;
                    }

                    await WaitDwellAsync(engine, cancellationToken).ConfigureAwait(false);
                    playlistIndex = (playlistIndex + _stride) % ChannelCount;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal exit path.
            }
            finally
            {
                if (engine != null) ReleaseEngine(engine, slot);
            }
        }

        private async Task RunRotationAsync(CancellationToken cancellationToken)
        {
            int cursor = 0;
            int slotCursor = 0;
            Logger.Debug($"[Browse] 视频轮转会话启动 grid={SlotCount} channels={ChannelCount} dwell={_dwellMs}ms");
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var now = DateTime.UtcNow;
                    var next = FindNextReadyChannel(ref cursor, now, out var earliestRetryUtc);
                    if (next < 0)
                    {
                        SetActive(-1);
                        if (Volatile.Read(ref _everLive) == 0) TryRaiseFallback();
                        var wait = earliestRetryUtc - now;
                        if (wait < TimeSpan.FromMilliseconds(10)) wait = TimeSpan.FromMilliseconds(10);
                        await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    int playlistIndex = next;
                    cursor = (playlistIndex + 1) % ChannelCount;
                    var channel = _channels[playlistIndex]!;
                    // With fewer channels than cells each channel keeps a stable home. Once the
                    // playlist is larger than the grid, recycle cells in order so rotation walks the
                    // entire playlist instead of restarting after the first screen.
                    int index;
                    if (ChannelCount <= SlotCount)
                    {
                        index = playlistIndex;
                    }
                    else
                    {
                        index = slotCursor;
                        slotCursor = (slotCursor + 1) % SlotCount;
                    }
                    if (index < 0 || index >= SlotCount) continue;
                    BindSlot(index, playlistIndex, channel);
                    SetActive(index);
                    Publish(index, BrowseSlotState.Loading, null);

                    string? url = null;
                    try { url = _resolveUrl(channel); }
                    catch (Exception ex) { Logger.Debug($"[Browse] 解析视频格地址异常 slot={index + 1} channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}"); }
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        Logger.Warn($"[Browse] 视频格没有可用地址 slot={index + 1} channel='{channel.Name}' action=skip");
                        MarkUnavailable(index, playlistIndex, null);
                        continue;
                    }

                    // Single-window rotation: only the active tile owns a decoder. It is created for
                    // this channel, plays for the dwell, then is snapshotted and released before the
                    // next channel loads, so the backend never sees more than one preview connection
                    // from this window and finished channels are never kept connected.
                    IBrowseVideoPreviewEngine? engine = null;
                    try
                    {
                        engine = CreateEngineForSlot(index);
                        if (!await LoadAndWaitForFirstFrameAsync(index, engine, playlistIndex, channel, url!, cancellationToken).ConfigureAwait(false))
                        {
                            if (cancellationToken.IsCancellationRequested) break;
                            MarkUnavailable(index, playlistIndex, null);
                            continue;
                        }

                        await WaitDwellAsync(engine, cancellationToken).ConfigureAwait(false);
                        FreezeTileWithSnapshot(index, engine);
                    }
                    finally
                    {
                        if (engine != null) ReleaseEngine(engine, index);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal exit path.
            }
            finally
            {
                SetActive(-1);
                Logger.Debug("[Browse] 视频轮转会话结束");
            }
        }

        private IBrowseVideoPreviewEngine CreateEngineForSlot(int slot)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(BrowseVideoSession));
            var engine = _createEngine(slot)
                ?? throw new InvalidOperationException("The video preview engine factory returned null.");
            lock (_enginesSync) _createdEngines.Add(engine);
            Logger.Debug($"[Browse] 创建视频预览解码器 slot={slot + 1} mode={_mode}");
            return engine;
        }

        private void ReleaseEngine(IBrowseVideoPreviewEngine engine, int slot)
        {
            lock (_enginesSync) _createdEngines.Remove(engine);
            try { engine.Stop(); } catch { }
            try { engine.Dispose(); } catch { }
            Logger.Debug($"[Browse] 释放视频预览解码器 slot={slot + 1} mode={_mode}");
        }

        /// <summary>
        /// Captures the leaving tile's last rendered frame and publishes it as the tile's frozen
        /// picture. The decoder is released by the caller right afterwards, so the snapshot is the
        /// only thing left on the tile once its backend connection is closed.
        /// </summary>
        private void FreezeTileWithSnapshot(int slot, IBrowseVideoPreviewEngine engine)
        {
            MpvRawFrame? frame = null;
            try
            {
                if (!engine.TryCaptureFrame(out frame) || frame == null || frame.Pixels == null || frame.Pixels.Length == 0)
                    frame = null;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Browse] 抓取视频格快照异常 slot={slot + 1} error={ex.GetType().Name} message={ex.Message}");
                frame = null;
            }
            if (frame != null)
            {
                Logger.Debug($"[Browse] 视频格已冻结并保留快照 slot={slot + 1} width={frame.Width} height={frame.Height}");
                Publish(slot, BrowseSlotState.Frozen, null, frame);
            }
            else
            {
                Logger.Warn($"[Browse] 视频格未提供快照，释放后将无画面 slot={slot + 1} channel='{_slotChannels[slot]?.Name}' action=frozen-empty");
                Publish(slot, BrowseSlotState.Frozen, null);
            }
        }

        private async Task<bool> LoadAndWaitForFirstFrameAsync(
            int slot,
            IBrowseVideoPreviewEngine engine,
            int playlistIndex,
            Channel channel,
            string url,
            CancellationToken cancellationToken)
        {
            bool started = false;
            var clock = Stopwatch.StartNew();
            try
            {
                engine.Stop();
                engine.Resume();
                if (cancellationToken.IsCancellationRequested) return false;
                Logger.Debug($"[Browse] 视频格加载 slot={slot + 1} channel='{channel.Name}' position={playlistIndex + 1}/{ChannelCount} url={url}");
                engine.Load(url);
                while (!cancellationToken.IsCancellationRequested && clock.ElapsedMilliseconds < _startTimeoutMs)
                {
                    var status = engine.GetPlaybackStatus();
                    if (status.HasFrame && !status.Buffering)
                    {
                        started = true;
                        break;
                    }
                    if (status.Ended && !status.Buffering) break;
                    var remaining = _startTimeoutMs - (int)clock.ElapsedMilliseconds;
                    if (remaining <= 0) break;
                    await Task.Delay(Math.Min(_pollIntervalMs, remaining), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Browse] 加载视频格异常 slot={slot + 1} channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}");
            }

            if (!started)
            {
                if (!cancellationToken.IsCancellationRequested)
                    Logger.Warn($"[Browse] 视频格启动超时 slot={slot + 1} channel='{channel.Name}' elapsed={clock.ElapsedMilliseconds}ms action=unavailable");
                return false;
            }

            _retryAfterUtc[playlistIndex] = DateTime.MinValue;
            Interlocked.Increment(ref _everLive);
            lock (_sync) _failedSlots[slot] = false;
            Publish(slot, BrowseSlotState.Live, null);
            Logger.Debug($"[Browse] 视频格预览就绪 slot={slot + 1} channel='{channel.Name}' elapsed={clock.ElapsedMilliseconds}ms");
            return true;
        }

        private async Task WaitDwellAsync(IBrowseVideoPreviewEngine engine, CancellationToken cancellationToken)
        {
            var dwellClock = Stopwatch.StartNew();
            while (!cancellationToken.IsCancellationRequested)
            {
                var elapsed = dwellClock.ElapsedMilliseconds;
                if (elapsed >= _dwellMs) break;
                var status = engine.GetPlaybackStatus();
                // The stream ended or the tile is stalled for good; move on instead of keeping a dead tile.
                if ((status.Ended && !status.Buffering && !status.HasFrame)) break;
                var remaining = _dwellMs - (int)elapsed;
                if (remaining <= 0) break;
                await Task.Delay(Math.Min(_pollIntervalMs, remaining), cancellationToken).ConfigureAwait(false);
            }
        }

        private int FindNextReadyChannel(ref int cursor, DateTime now, out DateTime earliestRetryUtc)
        {
            earliestRetryUtc = DateTime.MaxValue;
            for (int step = 0; step < ChannelCount; step++)
            {
                int index = (cursor + step) % ChannelCount;
                if (_channels[index] == null) continue;
                if (_retryAfterUtc[index] > now)
                {
                    if (_retryAfterUtc[index] < earliestRetryUtc) earliestRetryUtc = _retryAfterUtc[index];
                    continue;
                }
                return index;
            }
            return -1;
        }

        private async Task<int> FindReadyChannelAsync(int start, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var now = DateTime.UtcNow;
                var earliest = DateTime.MaxValue;
                int candidate = start;
                for (int i = 0; i < ChannelCount; i++)
                {
                    if (_channels[candidate] != null)
                    {
                        var retry = _retryAfterUtc[candidate];
                        if (retry <= now) return candidate;
                        if (retry < earliest) earliest = retry;
                    }
                    candidate = (candidate + _stride) % ChannelCount;
                }
                var waitMs = earliest == DateTime.MaxValue ? 250 : Math.Ceiling((earliest - now).TotalMilliseconds);
                await Task.Delay((int)Math.Clamp(waitMs, 10, 250), cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return start;
        }

        private void BindSlot(int slotIndex, int playlistIndex, Channel channel)
        {
            Volatile.Write(ref _slotChannels[slotIndex], channel);
            Volatile.Write(ref _slotPlaylistIndices[slotIndex], playlistIndex);
            if (_mode == BrowsePlaybackMode.LiveWall)
            {
                try { ActiveSlotChanged?.Invoke(-1); } catch { }
            }
        }

        private void MarkUnavailable(int slot, int playlistIndex, string? message)
        {
            _retryAfterUtc[playlistIndex] = DateTime.UtcNow.AddMilliseconds(_failureCooldownMs);
            Publish(slot, BrowseSlotState.Unavailable, message);
            if (_mode != BrowsePlaybackMode.LiveWall) return;
            bool suggest = false;
            lock (_sync)
            {
                _failedSlots[slot] = true;
                if (Volatile.Read(ref _everLive) == 0)
                {
                    suggest = true;
                    int active = Math.Min(SlotCount, ChannelCount);
                    for (int i = 0; i < active; i++) suggest &= _failedSlots[i];
                }
            }
            if (suggest) TryRaiseFallback();
        }

        private void TryRaiseFallback()
        {
            if (Interlocked.Exchange(ref _fallbackRaised, 1) != 0) return;
            Logger.Warn($"[Browse] 所有视频预览格在首帧前均失败，建议回退缩略图 mode={_mode}");
            try { FallbackSuggested?.Invoke(); } catch { }
        }

        private void SetActive(int index)
        {
            if (_activeIndex == index) return;
            Volatile.Write(ref _activeIndex, index);
            try { ActiveSlotChanged?.Invoke(index); } catch { }
        }

        private void Publish(int index, BrowseSlotState state, string? message, MpvRawFrame? frame = null)
        {
            _states[index] = state;
            var update = new BrowseSlotUpdate
            {
                SlotIndex = index,
                State = state,
                Channel = _slotChannels[index],
                PlaylistIndex = _slotPlaylistIndices[index],
                PlaylistCount = ChannelCount,
                Pixels = frame?.Pixels,
                FrameWidth = frame?.Width ?? 0,
                FrameHeight = frame?.Height ?? 0,
                Message = message,
                Revision = Interlocked.Increment(ref _revision)
            };
            try { Updated?.Invoke(update); } catch { }
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }
            return a;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            List<IBrowseVideoPreviewEngine> engines;
            lock (_enginesSync)
            {
                engines = new List<IBrowseVideoPreviewEngine>(_createdEngines);
                _createdEngines.Clear();
            }
            foreach (var engine in engines)
            {
                try { engine.Stop(); } catch { }
                try { engine.Dispose(); } catch { }
            }
            Logger.Debug($"[Browse] 视频会话已释放 mode={_mode} engines={engines.Count}");
        }
    }
}
