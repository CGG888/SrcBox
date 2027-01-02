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
    /// Live wall: every visible tile owns a decoder and plays continuously. Tiles walk the complete
    /// playlist independently, advancing from their own lane when their dwell time expires.
    /// </summary>
    public sealed class BrowseLiveWallSession : IBrowseRunSession
    {
        public const int DefaultStartTimeoutSeconds = BrowseSession.DefaultStartTimeoutSeconds;
        public const int DefaultDwellSeconds = BrowseSession.DefaultDwellSeconds;
        public const int DefaultFrameIntervalMilliseconds = BrowseSession.DefaultFrameIntervalMilliseconds;
        public const int DefaultFailureCooldownSeconds = BrowseSession.DefaultFailureCooldownSeconds;

        private readonly Channel?[] _channels;
        private readonly Channel?[] _slotChannels;
        private readonly int[] _slotPlaylistIndices;
        private readonly IReadOnlyList<IBrowsePreviewEngine> _engines;
        private readonly Func<Channel, string?> _resolveUrl;
        private readonly int _startTimeoutMs;
        private readonly int _dwellMs;
        private readonly int _frameIntervalMs;
        private readonly int _failureCooldownMs;
        private readonly DateTime[] _retryAfterUtc;
        private readonly bool[] _failedSlots;
        private readonly int _stride;
        private readonly object _sync = new();
        private long _revision;
        private int _everLive;
        private int _fallbackRaised;
        private bool _disposed;

        public int SlotCount { get; }
        public int ChannelCount { get; }
        public int ActiveEngineCount { get; }

        public Channel? GetChannel(int slotIndex) => Volatile.Read(ref _slotChannels[slotIndex]);

        public event Action<BrowseSlotUpdate>? Updated;
        public event Action<int>? ActiveSlotChanged;
        /// <summary>Raised once when every live tile fails before any tile produced a frame.</summary>
        public event Action? FallbackSuggested;

        public BrowseLiveWallSession(
            IReadOnlyList<Channel> channels,
            int gridSize,
            IReadOnlyList<IBrowsePreviewEngine> engines,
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
            _engines = engines ?? throw new ArgumentNullException(nameof(engines));
            _resolveUrl = resolveUrl ?? throw new ArgumentNullException(nameof(resolveUrl));
            ChannelCount = channels?.Count ?? 0;
            SlotCount = gridSize;
            ActiveEngineCount = Math.Min(gridSize, ChannelCount);
            if (_engines.Count < ActiveEngineCount)
                throw new ArgumentException("A live preview engine is required for every visible tile.", nameof(engines));

            _channels = new Channel?[ChannelCount];
            for (int i = 0; i < ChannelCount; i++) _channels[i] = channels![i];
            _slotChannels = new Channel?[gridSize];
            _slotPlaylistIndices = new int[gridSize];
            for (int i = 0; i < gridSize; i++)
            {
                _slotPlaylistIndices[i] = i < ActiveEngineCount ? i : -1;
                if (i < ActiveEngineCount) _slotChannels[i] = _channels[i];
            }
            _startTimeoutMs = startTimeoutMs;
            _dwellMs = dwellMs;
            _frameIntervalMs = frameIntervalMs;
            _failureCooldownMs = failureCooldownMs;
            _retryAfterUtc = new DateTime[ChannelCount];
            _failedSlots = new bool[gridSize];
            // Each lane must eventually visit the whole playlist. Prefer a plain grid-sized stride;
            // if it shares a factor with the playlist length, step down to a nearby coprime stride.
            _stride = ActiveEngineCount > 0 ? ActiveEngineCount : 1;
            if (ChannelCount > ActiveEngineCount)
            {
                for (int candidate = ActiveEngineCount; candidate >= 1; candidate--)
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
            if (ChannelCount == 0 || ActiveEngineCount == 0)
            {
                Logger.Debug($"[Browse] 实时墙会话跳过 action=run reason=no-channels channels={ChannelCount} engines={ActiveEngineCount}");
                return Task.CompletedTask;
            }
            Logger.Debug($"[Browse] 实时墙会话启动 grid={SlotCount} engines={ActiveEngineCount} channels={ChannelCount} dwell={_dwellMs}ms stride={_stride} startTimeout={_startTimeoutMs}ms cooldown={_failureCooldownMs}ms");
            var workers = new Task[ActiveEngineCount];
            for (int i = 0; i < ActiveEngineCount; i++)
            {
                int slot = i;
                workers[i] = Task.Run(() => RunSlotAsync(slot, cancellationToken), cancellationToken);
            }
            return Task.WhenAll(workers);
        }

        private async Task RunSlotAsync(int slot, CancellationToken cancellationToken)
        {
            var engine = _engines[slot];
            int playlistIndex = slot;
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    playlistIndex = await FindReadyChannelAsync(playlistIndex, cancellationToken).ConfigureAwait(false);
                    var channel = _channels[playlistIndex]!;
                    BindSlot(slot, playlistIndex, channel);
                    Publish(slot, BrowseSlotState.Loading, null, null);

                    string? url = null;
                    try { url = _resolveUrl(channel); } catch (Exception ex) { Logger.Debug($"[Browse] 解析实时墙地址异常 slot={slot + 1} channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}"); }
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        Logger.Warn($"[Browse] 实时墙频道没有可用地址 slot={slot + 1} channel='{channel.Name}' action=skip");
                        MarkUnavailable(slot, playlistIndex, null);
                        playlistIndex = (playlistIndex + _stride) % ChannelCount;
                        continue;
                    }
                    Logger.Debug($"[Browse] 实时墙加载 slot={slot + 1} channel='{channel.Name}' position={playlistIndex + 1}/{ChannelCount} url={url}");

                    bool started = false;
                    try
                    {
                        engine.Stop();
                        if (cancellationToken.IsCancellationRequested) break;
                        engine.Load(url!);
                    }
                    catch (Exception ex)
                    {
                        Logger.Debug($"[Browse] 加载实时墙预览异常 slot={slot + 1} channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}");
                    }

                    var clock = Stopwatch.StartNew();
                    while (!cancellationToken.IsCancellationRequested && clock.ElapsedMilliseconds < _startTimeoutMs)
                    {
                        if (TryPublishFrame(slot, engine, channel))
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
                        Logger.Warn($"[Browse] 实时墙频道启动超时 slot={slot + 1} channel='{channel.Name}' timeout={_startTimeoutMs}ms action=unavailable");
                        MarkUnavailable(slot, playlistIndex, null);
                        playlistIndex = (playlistIndex + _stride) % ChannelCount;
                        continue;
                    }
                    Logger.Debug($"[Browse] 实时墙格子就绪 slot={slot + 1} channel='{channel.Name}' elapsed={clock.ElapsedMilliseconds}ms");

                    var dwellClock = Stopwatch.StartNew();
                    while (!cancellationToken.IsCancellationRequested && dwellClock.ElapsedMilliseconds < _dwellMs)
                    {
                        var remaining = _dwellMs - (int)dwellClock.ElapsedMilliseconds;
                        if (remaining <= 0) break;
                        await Task.Delay(Math.Min(_frameIntervalMs, remaining), cancellationToken).ConfigureAwait(false);
                        if (cancellationToken.IsCancellationRequested) break;
                        TryPublishFrame(slot, engine, channel);
                    }
                    playlistIndex = (playlistIndex + _stride) % ChannelCount;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal exit path.
            }
            finally
            {
                try { engine.Stop(); } catch { }
                Logger.Debug($"[Browse] 实时墙槽位结束 slot={slot + 1}");
            }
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
            try { ActiveSlotChanged?.Invoke(-1); } catch { }
        }

        private bool TryPublishFrame(int slot, IBrowsePreviewEngine engine, Channel channel)
        {
            MpvRawFrame? frame;
            try { frame = null; if (!engine.TryCaptureFrame(out frame) || frame == null || frame.Pixels.Length == 0) return false; }
            catch (Exception ex)
            {
                Logger.Debug($"[Browse] 抓取实时墙帧异常 slot={slot + 1} channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}");
                return false;
            }
            if (frame.Width <= 0 || frame.Height <= 0 || frame.Pixels.Length < frame.Width * frame.Height * 4) return false;
            Volatile.Write(ref _everLive, 1);
            lock (_sync) _failedSlots[slot] = false;
            Publish(slot, BrowseSlotState.Live, frame.Pixels, null, frame.Width, frame.Height);
            return true;
        }

        private void MarkUnavailable(int slot, int playlistIndex, string? message)
        {
            _retryAfterUtc[playlistIndex] = DateTime.UtcNow.AddMilliseconds(_failureCooldownMs);
            Publish(slot, BrowseSlotState.Unavailable, null, message);
            bool suggest = false;
            lock (_sync)
            {
                _failedSlots[slot] = true;
                if (Volatile.Read(ref _everLive) == 0 && ActiveEngineCount > 0)
                {
                    suggest = true;
                    for (int i = 0; i < ActiveEngineCount; i++) suggest &= _failedSlots[i];
                }
            }
            if (suggest && Interlocked.Exchange(ref _fallbackRaised, 1) == 0)
            {
                try { FallbackSuggested?.Invoke(); } catch { }
            }
        }

        private void Publish(int index, BrowseSlotState state, byte[]? pixels, string? message, int width = 0, int height = 0)
        {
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
            foreach (var engine in _engines)
            {
                try { engine.Dispose(); } catch { }
            }
            Logger.Debug($"[Browse] 实时墙会话已释放 engines={_engines.Count}");
        }
    }
}
