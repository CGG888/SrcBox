using System;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>
    /// Drives the dedicated audio-only decoder used by live-wall hover sound. It is never created
    /// for thumbnail rotation, and it has no control over any other preview decoder. All engine
    /// calls are serialized on one worker; rapid pointer movement is coalesced and the previous
    /// channel is silenced immediately.
    /// </summary>
    public sealed class BrowseHoverAudioController : IDisposable
    {
        public const int DefaultDebounceMilliseconds = 120;

        private readonly IBrowsePreviewEngine _engine;
        private readonly Func<Channel, string?> _resolveUrl;
        private readonly int _debounceMs;
        private readonly Channel?[] _channels;
        private readonly object _sync = new();
        private readonly SemaphoreSlim _wake = new(0, 1);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _worker;
        private int _hoveredSlot = -1;
        private long _version;
        private bool _disposed;

        public BrowseHoverAudioController(
            IBrowsePreviewEngine engine,
            Func<Channel, string?> resolveUrl,
            int slotCount,
            int debounceMs = DefaultDebounceMilliseconds)
        {
            if (slotCount <= 0) throw new ArgumentOutOfRangeException(nameof(slotCount));
            if (debounceMs < 0) throw new ArgumentOutOfRangeException(nameof(debounceMs));
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _resolveUrl = resolveUrl ?? throw new ArgumentNullException(nameof(resolveUrl));
            _debounceMs = debounceMs;
            _channels = new Channel?[slotCount];
            _worker = Task.Run(() => RunAsync(_cts.Token));
            Logger.Debug($"[Browse] 悬停音频控制器启动 slots={slotCount} debounce={debounceMs}ms");
        }

        /// <summary>Updates the channel currently bound to a tile; only the hovered tile matters.</summary>
        public void UpdateChannel(int slotIndex, Channel? channel)
        {
            bool changed;
            lock (_sync)
            {
                if (_disposed || slotIndex < 0 || slotIndex >= _channels.Length) return;
                if (ReferenceEquals(_channels[slotIndex], channel)) return;
                _channels[slotIndex] = channel;
                changed = slotIndex == _hoveredSlot;
                if (changed) _version++;
            }
            if (changed)
            {
                Logger.Debug($"[Browse] 悬停音频绑定更新 slot={slotIndex + 1} channel='{channel?.Name}'");
                Wake();
            }
        }

        /// <summary>Starts (after a short debounce) the audio of the hovered tile, replacing any old sound.</summary>
        public void SetHoveredSlot(int slotIndex)
        {
            string? channelName;
            lock (_sync)
            {
                if (_disposed || slotIndex < 0 || slotIndex >= _channels.Length) return;
                if (_hoveredSlot == slotIndex) return;
                _hoveredSlot = slotIndex;
                _version++;
                channelName = _channels[slotIndex]?.Name;
            }
            Logger.Debug($"[Browse] 悬停音频请求 slot={slotIndex + 1} channel='{channelName}'");
            Wake();
        }

        /// <summary>Clears hover only when the pointer is leaving the tile that is still marked hovered.</summary>
        public void ClearHoveredSlot(int slotIndex)
        {
            string? channelName = null;
            lock (_sync)
            {
                if (_disposed || _hoveredSlot != slotIndex) return;
                channelName = _channels[slotIndex]?.Name;
                _hoveredSlot = -1;
                _version++;
            }
            Logger.Debug($"[Browse] 悬停音频移出 slot={slotIndex + 1} channel='{channelName}'");
            Wake();
        }

        /// <summary>Silences the hovered tile immediately, e.g. when leaving Browse.</summary>
        public void ClearHover()
        {
            lock (_sync)
            {
                if (_disposed || _hoveredSlot < 0) return;
                _hoveredSlot = -1;
                _version++;
            }
            Logger.Debug("[Browse] 清除悬停音频");
            Wake();
        }

        private void Wake()
        {
            try { _wake.Release(); }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            long appliedVersion = -1;
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    long version;
                    int slot;
                    Channel? channel;
                    lock (_sync)
                    {
                        version = _version;
                        slot = _hoveredSlot;
                        channel = slot >= 0 && slot < _channels.Length ? _channels[slot] : null;
                    }

                    if (slot < 0 || channel == null)
                    {
                        if (appliedVersion != -1)
                        {
                            appliedVersion = -1;
                            StopEngine();
                            Logger.Debug("[Browse] 悬停音频已停止");
                        }
                        await _wake.WaitAsync(cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (version == appliedVersion)
                    {
                        await _wake.WaitAsync(cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    // Moving to another tile must silence the old one at once; only the new load waits
                    // for the pointer to settle so crossing several cells does not tune every channel.
                    if (appliedVersion != -1)
                    {
                        appliedVersion = -1;
                        StopEngine();
                    }
                    if (_debounceMs > 0)
                        await Task.Delay(_debounceMs, cancellationToken).ConfigureAwait(false);

                    lock (_sync)
                    {
                        if (_version != version || _hoveredSlot != slot) continue;
                        channel = _channels[slot];
                        if (channel == null)
                        {
                            appliedVersion = version;
                            continue;
                        }
                    }

                    string? url = null;
                    try { url = _resolveUrl(channel); }
                    catch (Exception ex) { Logger.Debug($"[Browse] 解析悬停音频地址异常 channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}"); }
                    lock (_sync)
                    {
                        // Pointer movement or a rotation update while resolving means this load is stale.
                        if (_version != version || _hoveredSlot != slot || !ReferenceEquals(_channels[slot], channel))
                            continue;
                        appliedVersion = version;
                    }
                    // A channel that cannot be resolved is not retried until the tile changes; the
                    // regular rotation will publish a fresh binding if the source recovers.
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        Logger.Debug($"[Browse] 悬停音频频道没有可用地址 slot={slot + 1} channel='{channel.Name}' action=skip");
                        continue;
                    }
                    try
                    {
                        _engine.Load(url!);
                        Logger.Debug($"[Browse] 悬停音频开始播放 slot={slot + 1} channel='{channel.Name}' url={url}");
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn($"[Browse] 悬停音频加载失败 slot={slot + 1} channel='{channel.Name}' error={ex.GetType().Name} message={ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal disposal path.
            }
            catch (Exception ex)
            {
                Logger.Error($"[Browse] 悬停音频工作线程异常 error={ex.GetType().Name} message={ex.Message}");
            }
            finally
            {
                try { _engine.Stop(); } catch { }
                try { _engine.Dispose(); } catch { }
                _wake.Dispose();
                Logger.Debug("[Browse] 悬停音频工作线程结束");
            }
        }

        private void StopEngine()
        {
            try { _engine.Stop(); }
            catch (Exception ex) { Logger.Debug($"[Browse] 悬停音频停止异常 error={ex.GetType().Name} message={ex.Message}"); }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _hoveredSlot = -1;
                _version++;
            }
            try { _cts.Cancel(); } catch { }
            try { _worker.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            _cts.Dispose();
            Logger.Debug("[Browse] 悬停音频控制器已释放");
        }
    }
}
