using System;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>
    /// Drives one dedicated audio-only preview decoder from the pointer's hovered tile.
    /// The rotation/thumbnail sessions never touch this decoder, so hover sound is independent of
    /// which tile is loading a frame. All engine calls are serialized on a single worker; rapid
    /// pointer movement is coalesced and the previous channel is silenced immediately.
    /// </summary>
    public sealed class BrowseHoverAudioController : IDisposable
    {
        public const int DefaultDebounceMilliseconds = 120;

        private readonly IBrowsePreviewEngine _engine;
        private readonly Func<Channel, string?> _resolveUrl;
        private readonly int _debounceMs;
        private readonly Action<bool>? _onAudibleChanged;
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
            int debounceMs = DefaultDebounceMilliseconds,
            Action<bool>? onAudibleChanged = null)
        {
            if (slotCount <= 0) throw new ArgumentOutOfRangeException(nameof(slotCount));
            if (debounceMs < 0) throw new ArgumentOutOfRangeException(nameof(debounceMs));
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _resolveUrl = resolveUrl ?? throw new ArgumentNullException(nameof(resolveUrl));
            _debounceMs = debounceMs;
            _onAudibleChanged = onAudibleChanged;
            _channels = new Channel?[slotCount];
            _worker = Task.Run(() => RunAsync(_cts.Token));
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
            if (changed) Wake();
        }

        /// <summary>Starts (after a short debounce) the audio of the hovered tile, replacing any old sound.</summary>
        public void SetHoveredSlot(int slotIndex)
        {
            lock (_sync)
            {
                if (_disposed || slotIndex < 0 || slotIndex >= _channels.Length) return;
                if (_hoveredSlot == slotIndex) return;
                _hoveredSlot = slotIndex;
                _version++;
            }
            Wake();
        }

        /// <summary>Clears hover only when the pointer is leaving the tile that is still marked hovered.</summary>
        public void ClearHoveredSlot(int slotIndex)
        {
            lock (_sync)
            {
                if (_disposed || _hoveredSlot != slotIndex) return;
                _hoveredSlot = -1;
                _version++;
            }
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
            bool audible = false;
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
                            audible = SetAudible(audible, false);
                            Diagnostics.Logger.Debug("[BrowseHoverAudio] stopped");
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
                        audible = SetAudible(audible, false);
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
                    catch (Exception ex) { Diagnostics.Logger.Debug($"[BrowseHoverAudio] resolve {channel.Name}: {ex.Message}"); }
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
                        Diagnostics.Logger.Debug($"[BrowseHoverAudio] no playable url for {channel.Name}");
                        continue;
                    }
                    try
                    {
                        // Duck the rotation decoder before the hover decoder starts, so the
                        // two previews can never be heard at the same time.
                        audible = SetAudible(audible, true);
                        _engine.Load(url!);
                        Diagnostics.Logger.Info($"[BrowseHoverAudio] playing slot={slot + 1} channel={channel.Name}");
                    }
                    catch (Exception ex)
                    {
                        audible = SetAudible(audible, false);
                        Diagnostics.Logger.Warn($"[BrowseHoverAudio] load {channel.Name} failed: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal disposal path.
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[BrowseHoverAudio] worker failed: {ex.Message}");
            }
            finally
            {
                try { _engine.Stop(); } catch { }
                try { _engine.Dispose(); } catch { }
                SetAudible(audible, false);
                _wake.Dispose();
            }
        }

        private bool SetAudible(bool current, bool audible)
        {
            if (current == audible) return current;
            try { _onAudibleChanged?.Invoke(audible); }
            catch (Exception ex) { Diagnostics.Logger.Debug($"[BrowseHoverAudio] audible callback: {ex.Message}"); }
            return audible;
        }

        private void StopEngine()
        {
            try { _engine.Stop(); }
            catch (Exception ex) { Diagnostics.Logger.Debug($"[BrowseHoverAudio] stop failed: {ex.Message}"); }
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
        }
    }
}
