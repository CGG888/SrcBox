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
    public enum BrowseSlotState
    {
        Empty,
        Pending,
        Loading,
        Live,
        Frozen,
        Unavailable
    }

    /// <summary>Immutable update published by the background rotation loop.</summary>
    public sealed class BrowseSlotUpdate
    {
        public int SlotIndex { get; init; }
        public BrowseSlotState State { get; init; }
        /// <summary>Channel currently bound to this tile. Can differ from earlier updates for the same slot.</summary>
        public Channel? Channel { get; init; }
        /// <summary>Zero-based position of the channel in the full playlist.</summary>
        public int PlaylistIndex { get; init; } = -1;
        public int PlaylistCount { get; init; }
        public byte[]? Pixels { get; init; }
        public int FrameWidth { get; init; }
        public int FrameHeight { get; init; }
        public string? Message { get; init; }
        public long Revision { get; init; }
    }

    /// <summary>
    /// Sequential single-decoder browse rotation. It knows nothing about WPF or the main player:
    /// one slot is tuned at a time, first good frame marks it live, then it refreshes until the
    /// dwell ends. The previous good pixels are never cleared by a later failure.
    /// </summary>
    public interface IBrowseRunSession : IDisposable
    {
        int SlotCount { get; }
        int ChannelCount { get; }
        Channel? GetChannel(int slotIndex);
        event Action<BrowseSlotUpdate>? Updated;
        event Action<int>? ActiveSlotChanged;
        Task RunAsync(CancellationToken cancellationToken);
    }

    public sealed class BrowseSession : IBrowseRunSession
    {
        public const int DefaultStartTimeoutSeconds = 6;
        public const int DefaultDwellSeconds = 3;
        /// <summary>
        /// Preview capture cadence. 250 ms capped the grid at about 3 fps and made every tile look
        /// stuttery; preview decoders now capture scaled frames cheaply, so ~10 fps is affordable.
        /// </summary>
        public const int DefaultFrameIntervalMilliseconds = 80;
        public const int DefaultFailureCooldownSeconds = 30;

        private readonly Channel?[] _channels;
        private readonly Channel?[] _slotChannels;
        private readonly int[] _slotPlaylistIndices;
        private readonly IBrowsePreviewEngine _engine;
        private readonly Func<Channel, string?> _resolveUrl;
        private readonly int _startTimeoutMs;
        private readonly int _dwellMs;
        private readonly int _frameIntervalMs;
        private readonly int _failureCooldownMs;
        private readonly BrowseSlotState[] _states;
        private readonly DateTime[] _retryAfterUtc;
        private readonly object _sync = new();
        private long _revision;
        private int _activeIndex = -1;
        private bool _disposed;

        public int SlotCount => _slotChannels.Length;
        public int ChannelCount { get; }
        public int ActiveIndex => Volatile.Read(ref _activeIndex);
        public bool HasActiveSlot => ActiveIndex >= 0;

        public Channel? GetChannel(int slotIndex) => Volatile.Read(ref _slotChannels[slotIndex]);

        /// <summary>Raised on the rotation thread whenever a slot changes state or gets a new frame.</summary>
        public event Action<BrowseSlotUpdate>? Updated;
        /// <summary>Raised on the rotation thread with -1 when no slot is being tuned.</summary>
        public event Action<int>? ActiveSlotChanged;

        public BrowseSession(
            IReadOnlyList<Channel> channels,
            int gridSize,
            IBrowsePreviewEngine engine,
            Func<Channel, string?> resolveUrl,
            int startTimeoutMs = DefaultStartTimeoutSeconds * 1000,
            int dwellMs = DefaultDwellSeconds * 1000,
            int frameIntervalMs = DefaultFrameIntervalMilliseconds,
            int failureCooldownMs = DefaultFailureCooldownSeconds * 1000)
        {
            if (gridSize <= 0) throw new ArgumentOutOfRangeException(nameof(gridSize));
            if (startTimeoutMs <= 0) throw new ArgumentOutOfRangeException(nameof(startTimeoutMs));
            if (dwellMs < 0) throw new ArgumentOutOfRangeException(nameof(dwellMs));
            if (frameIntervalMs <= 0) throw new ArgumentOutOfRangeException(nameof(frameIntervalMs));
            if (failureCooldownMs < 0) throw new ArgumentOutOfRangeException(nameof(failureCooldownMs));

            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _resolveUrl = resolveUrl ?? throw new ArgumentNullException(nameof(resolveUrl));
            ChannelCount = channels?.Count ?? 0;
            _channels = new Channel?[ChannelCount];
            for (int i = 0; i < ChannelCount; i++) _channels[i] = channels![i];
            _slotChannels = new Channel?[gridSize];
            _slotPlaylistIndices = new int[gridSize];
            int visibleSlots = Math.Min(gridSize, ChannelCount);
            for (int i = 0; i < gridSize; i++)
            {
                _slotPlaylistIndices[i] = i < visibleSlots ? i : -1;
                if (i < visibleSlots) _slotChannels[i] = _channels[i];
            }
            _startTimeoutMs = startTimeoutMs;
            _dwellMs = dwellMs;
            _frameIntervalMs = frameIntervalMs;
            _failureCooldownMs = failureCooldownMs;
            _states = new BrowseSlotState[gridSize];
            _retryAfterUtc = new DateTime[ChannelCount];
            for (int i = 0; i < gridSize; i++)
                _states[i] = _slotChannels[i] == null ? BrowseSlotState.Empty : BrowseSlotState.Pending;
        }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            if (ChannelCount == 0)
            {
                Logger.Debug("[Browse] 轮转会话跳过 action=run reason=no-channels");
                return;
            }
            int cursor = 0;
            int slotCursor = 0;
            Logger.Debug($"[Browse] 轮转会话启动 grid={SlotCount} channels={ChannelCount} dwell={_dwellMs}ms startTimeout={_startTimeoutMs}ms frameInterval={_frameIntervalMs}ms cooldown={_failureCooldownMs}ms");
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var now = DateTime.UtcNow;
                    var next = FindNextReadyChannel(ref cursor, now, out var earliestRetryUtc);
                    if (next < 0)
                    {
                        SetActive(-1);
                        var wait = earliestRetryUtc - now;
                        if (wait < TimeSpan.FromMilliseconds(10)) wait = TimeSpan.FromMilliseconds(10);
                        Logger.Debug($"[Browse] 暂无就绪频道，等待重试 waitMs={(int)wait.TotalMilliseconds}");
                        await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    int playlistIndex = next;
                    cursor = (playlistIndex + 1) % ChannelCount;
                    var channel = _channels[playlistIndex]!;
                    // With fewer channels than cells each channel keeps a stable home. Once the
                    // playlist is larger than the grid, recycle cells in order so the rotation
                    // walks the entire playlist instead of restarting after the first screen.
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
                    BindSlot(index, playlistIndex, channel);
                    SetActive(index);
                    Publish(index, BrowseSlotState.Loading, null, null);

                    string? url = null;
                    try { url = _resolveUrl(channel); } catch (Exception ex) { Logger.Debug($"[Browse] 解析轮转地址异常 channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}"); }
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        Logger.Warn($"[Browse] 轮转频道没有可用地址 slot={index + 1} channel='{channel.Name}' action=skip");
                        MarkUnavailable(index, playlistIndex, null);
                        continue;
                    }
                    Logger.Debug($"[Browse] 轮转加载 slot={index + 1} channel='{channel.Name}' position={playlistIndex + 1}/{ChannelCount} url={url}");

                    bool started = false;
                    try
                    {
                        _engine.Stop();
                        if (cancellationToken.IsCancellationRequested) break;
                        _engine.Load(url!);
                    }
                    catch (Exception ex)
                    {
                        Logger.Debug($"[Browse] 加载轮转预览异常 channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}");
                    }

                    var clock = Stopwatch.StartNew();
                    while (!cancellationToken.IsCancellationRequested && clock.ElapsedMilliseconds < _startTimeoutMs)
                    {
                        if (TryPublishFrame(index, playlistIndex))
                        {
                            started = true;
                            break;
                        }
                        var remaining = _startTimeoutMs - (int)clock.ElapsedMilliseconds;
                        if (remaining <= 0) break;
                        await Task.Delay(Math.Min(_frameIntervalMs, remaining), cancellationToken).ConfigureAwait(false);
                    }

                    if (!started)
                    {
                        Logger.Warn($"[Browse] 轮转频道启动超时 slot={index + 1} channel='{channel.Name}' timeout={_startTimeoutMs}ms action=unavailable");
                        MarkUnavailable(index, playlistIndex, null);
                        continue;
                    }
                    Logger.Debug($"[Browse] 轮转预览就绪 slot={index + 1} channel='{channel.Name}' elapsed={clock.ElapsedMilliseconds}ms");

                    var dwellClock = Stopwatch.StartNew();
                    while (!cancellationToken.IsCancellationRequested && dwellClock.ElapsedMilliseconds < _dwellMs)
                    {
                        var remaining = _dwellMs - (int)dwellClock.ElapsedMilliseconds;
                        if (remaining <= 0) break;
                        await Task.Delay(Math.Min(_frameIntervalMs, remaining), cancellationToken).ConfigureAwait(false);
                        if (cancellationToken.IsCancellationRequested) break;
                        // A later failed grab must not clear the last good thumbnail.
                        TryPublishFrame(index, playlistIndex);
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
                try { _engine.Stop(); } catch { }
                Logger.Debug("[Browse] 轮转会话结束");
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

        private void BindSlot(int slotIndex, int playlistIndex, Channel channel)
        {
            Volatile.Write(ref _slotChannels[slotIndex], channel);
            Volatile.Write(ref _slotPlaylistIndices[slotIndex], playlistIndex);
        }

        private bool TryPublishFrame(int index, int playlistIndex)
        {
            MpvRawFrame? frame;
            try { frame = null; if (!_engine.TryCaptureFrame(out frame) || frame == null || frame.Pixels.Length == 0) return false; }
            catch (Exception ex)
            {
                Logger.Debug($"[Browse] 抓取轮转帧异常 channel='{_channels[playlistIndex]?.Name}' error={ex.GetType().Name} message={ex.Message}");
                return false;
            }
            if (frame.Width <= 0 || frame.Height <= 0 || frame.Pixels.Length < frame.Width * frame.Height * 4) return false;
            _retryAfterUtc[playlistIndex] = DateTime.MinValue;
            Publish(index, BrowseSlotState.Live, frame.Pixels, null, frame.Width, frame.Height);
            return true;
        }

        private void MarkUnavailable(int index, int playlistIndex, string? message)
        {
            _retryAfterUtc[playlistIndex] = DateTime.UtcNow.AddMilliseconds(_failureCooldownMs);
            Publish(index, BrowseSlotState.Unavailable, null, message);
        }

        private void SetActive(int index)
        {
            if (_activeIndex == index) return;
            int previous = _activeIndex;
            Volatile.Write(ref _activeIndex, index);
            if (previous >= 0 && previous < SlotCount &&
                (_states[previous] == BrowseSlotState.Live || _states[previous] == BrowseSlotState.Loading))
            {
                // Keep the last decoded frame on screen; it is a snapshot until the next rotation.
                Publish(previous, BrowseSlotState.Frozen, null, null);
                Logger.Debug($"[Browse] 上一个预览格冻结 slot={previous + 1} channel='{_slotChannels[previous]?.Name}'");
            }
            try { ActiveSlotChanged?.Invoke(index); } catch { }
        }

        private void Publish(int index, BrowseSlotState state, byte[]? pixels, string? message, int width = 0, int height = 0)
        {
            _states[index] = state;
            var update = new BrowseSlotUpdate
            {
                SlotIndex = index,
                State = state,
                Channel = _slotChannels[index],
                PlaylistIndex = _slotPlaylistIndices[index],
                PlaylistCount = ChannelCount,
                Pixels = pixels,
                FrameWidth = width,
                FrameHeight = height,
                Message = message,
                Revision = Interlocked.Increment(ref _revision)
            };
            try { Updated?.Invoke(update); } catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _engine.Dispose();
            Logger.Debug("[Browse] 轮转会话已释放");
        }
    }
}
