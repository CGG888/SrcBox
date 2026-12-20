using LibmpvIptvClient.Architecture.Application.Player;

namespace LibmpvIptvClient.Architecture.Platform.Player
{
    /// <summary>Headless libmpv decoder used only for Browse thumbnails.</summary>
    public sealed class MpvBrowsePreviewEngine : IBrowsePreviewEngine
    {
        private MpvInterop? _mpv;
        private bool _disposed;
        private readonly bool _audioEnabled;
        private readonly bool _audioOnly;
        private readonly string _logTag;
        private readonly object _stateSync = new();
        private int _volume;
        private bool _muted;

        public MpvBrowsePreviewEngine(bool audioEnabled = false, string? logTag = null, bool audioOnly = false, int volume = 100)
        {
            _audioEnabled = audioEnabled;
            _audioOnly = audioEnabled && audioOnly;
            _logTag = string.IsNullOrWhiteSpace(logTag) ? "browse" : logTag;
            _volume = ClampVolume(volume);
        }

        private MpvInterop EnsureCreated()
        {
            lock (_stateSync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(MpvBrowsePreviewEngine));
                if (_mpv != null) return _mpv;
                var mpv = new MpvInterop(_logTag);
                mpv.Create();
                mpv.SetSettings(AppSettings.Current);
                mpv.ConfigureBrowsePreview(_audioEnabled, _audioOnly);
                mpv.Initialize();
                if (_audioEnabled)
                {
                    mpv.SetVolume(_volume);
                    if (_muted) mpv.Mute(true);
                }
                _mpv = mpv;
                Diagnostics.Logger.Info($"[Browse] preview decoder created ({_logTag}, audio={_audioEnabled}, audioOnly={_audioOnly}, volume={_volume}, muted={_muted})");
                return mpv;
            }
        }

        public void Load(string url)
        {
            EnsureCreated().LoadFile(url);
        }

        public bool TryCaptureFrame(out MpvRawFrame? frame)
        {
            if (_disposed || _mpv == null)
            {
                frame = null;
                return false;
            }
            return _mpv.TryCaptureRawFrame(out frame);
        }

        public void Stop()
        {
            if (_disposed || _mpv == null) return;
            try { _mpv.Command("stop"); } catch { }
        }

        public void SetVolume(int volume)
        {
            lock (_stateSync)
            {
                _volume = ClampVolume(volume);
                if (_disposed || !_audioEnabled || _mpv == null) return;
                try { _mpv.SetVolume(_volume); } catch { }
            }
        }

        public void SetMuted(bool muted)
        {
            // Remember the intent even before lazy decoder creation: hover audio may become
            // active while the rotation decoder is still starting, and it must start ducked.
            lock (_stateSync)
            {
                if (_disposed || !_audioEnabled) return;
                _muted = muted;
                if (_mpv == null) return;
                try { _mpv.Mute(muted); } catch { }
            }
        }

        private static int ClampVolume(int volume) => System.Math.Max(0, System.Math.Min(100, volume));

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
