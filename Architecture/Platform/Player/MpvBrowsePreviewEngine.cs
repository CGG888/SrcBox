using LibmpvIptvClient.Architecture.Application.Player;

namespace LibmpvIptvClient.Architecture.Platform.Player
{
    /// <summary>Headless libmpv decoder used only for Browse thumbnails.</summary>
    public sealed class MpvBrowsePreviewEngine : IBrowsePreviewEngine
    {
        private MpvInterop? _mpv;
        private bool _disposed;

        private MpvInterop EnsureCreated()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MpvBrowsePreviewEngine));
            if (_mpv != null) return _mpv;
            var mpv = new MpvInterop("browse");
            mpv.Create();
            mpv.SetSettings(AppSettings.Current);
            mpv.ConfigureBrowsePreview();
            mpv.Initialize();
            _mpv = mpv;
            Diagnostics.Logger.Info("[Browse] preview decoder created");
            return mpv;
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

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _mpv?.Command("stop"); } catch { }
            try { _mpv?.Dispose(); } catch { }
            _mpv = null;
        }
    }
}
