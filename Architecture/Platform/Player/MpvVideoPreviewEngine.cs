using System;
using LibmpvIptvClient.Architecture.Application.Player;

namespace LibmpvIptvClient.Architecture.Platform.Player
{
    /// <summary>
    /// Real video-output libmpv instance bound to one browse tile handle. Unlike the screenshot
    /// preview decoder this keeps the normal GPU presentation pipeline, so the tile plays as
    /// smoothly as the main player. Pausing leaves the last rendered frame visible on the tile.
    /// </summary>
    public sealed class MpvVideoPreviewEngine : IBrowseVideoPreviewEngine
    {
        private readonly IntPtr _hwnd;
        private readonly bool _audioEnabled;
        private readonly string _logTag;
        private readonly int _volume;
        private readonly object _stateSync = new();
        private MpvInterop? _mpv;
        private bool _disposed;

        public MpvVideoPreviewEngine(IntPtr hwnd, bool audioEnabled = false, string? logTag = null, int volume = 100)
        {
            _hwnd = hwnd;
            _audioEnabled = audioEnabled;
            _logTag = string.IsNullOrWhiteSpace(logTag) ? "browse-tile" : logTag;
            _volume = Math.Max(0, Math.Min(100, volume));
        }

        private MpvInterop EnsureCreated()
        {
            lock (_stateSync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(MpvVideoPreviewEngine));
                if (_mpv != null) return _mpv;
                if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("A valid tile window handle is required for video preview.");
                var mpv = new MpvInterop(_logTag);
                mpv.Create();
                mpv.SetSettings(AppSettings.Current);
                mpv.SetWid(_hwnd);
                mpv.ConfigureBrowseVideoOutput(_audioEnabled);
                mpv.Initialize();
                if (_audioEnabled) mpv.SetVolume(_volume);
                _mpv = mpv;
                Diagnostics.Logger.Info($"[Browse] video tile decoder created ({_logTag}, audio={_audioEnabled}, volume={(_audioEnabled ? _volume : 0)})");
                return mpv;
            }
        }

        public void Load(string url)
        {
            EnsureCreated().LoadFile(url);
        }

        /// <summary>Video tiles render themselves; screenshot capture is never used on this path.</summary>
        public bool TryCaptureFrame(out MpvRawFrame? frame)
        {
            frame = null;
            return false;
        }

        public void Pause()
        {
            if (_disposed) return;
            var mpv = _mpv;
            if (mpv == null) return;
            try { mpv.Pause(true); } catch { }
        }

        public void Resume()
        {
            if (_disposed) return;
            var mpv = _mpv;
            if (mpv == null) return;
            try { mpv.Pause(false); } catch { }
        }

        public BrowseVideoPlaybackStatus GetPlaybackStatus()
        {
            if (_disposed) return default;
            var mpv = _mpv;
            if (mpv == null) return default;
            return mpv.GetBrowseVideoPlaybackStatus();
        }

        public void Stop()
        {
            if (_disposed) return;
            var mpv = _mpv;
            if (mpv == null) return;
            try { mpv.Command("stop"); } catch { }
        }

        public void Dispose()
        {
            MpvInterop? mpv;
            lock (_stateSync)
            {
                if (_disposed) return;
                _disposed = true;
                mpv = _mpv;
                _mpv = null;
            }
            try { mpv?.Command("stop"); } catch { }
            try { mpv?.Dispose(); } catch { }
        }
    }
}
