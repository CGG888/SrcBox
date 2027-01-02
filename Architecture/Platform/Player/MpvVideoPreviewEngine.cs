using System;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Platform.Player
{
    /// <summary>
    /// Real video-output libmpv instance bound to one browse tile handle. Single-tile rotation
    /// creates one engine for the active tile and keeps the full playback pipeline, so it plays as
    /// smoothly as the main player; the frame is captured for the tile snapshot before the engine
    /// is disposed, which also closes the backend connection. The live wall reuses one engine per
    /// tile concurrently with trimmed decode costs.
    /// </summary>
    public sealed class MpvVideoPreviewEngine : IBrowseVideoPreviewEngine
    {
        private readonly IntPtr _hwnd;
        private readonly bool _audioEnabled;
        private readonly bool _playbackQuality;
        private readonly string _logTag;
        private readonly int _volume;
        private readonly object _stateSync = new();
        private MpvInterop? _mpv;
        private bool _disposed;

        public MpvVideoPreviewEngine(IntPtr hwnd, bool audioEnabled = false, string? logTag = null, int volume = 100, bool playbackQuality = false)
        {
            _hwnd = hwnd;
            _audioEnabled = audioEnabled;
            _playbackQuality = playbackQuality;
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
                mpv.ConfigureBrowseVideoOutput(_audioEnabled, _playbackQuality);
                mpv.Initialize();
                if (_audioEnabled) mpv.SetVolume(_volume);
                _mpv = mpv;
                Logger.Debug($"[Browse] 视频格解码器已创建 tag={_logTag} playbackQuality={_playbackQuality} audio={_audioEnabled} volume={(_audioEnabled ? _volume : 0)}");
                return mpv;
            }
        }

        public void Load(string url)
        {
            Logger.Debug($"[Browse] 视频格解码器加载 tag={_logTag} url={url}");
            EnsureCreated().LoadFile(url);
        }

        /// <summary>
        /// Grabs the last rendered frame as a BGRA buffer so a rotation tile can keep its picture
        /// after the decoder (and its backend connection) is released.
        /// </summary>
        public bool TryCaptureFrame(out MpvRawFrame? frame)
        {
            frame = null;
            if (_disposed) return false;
            var mpv = _mpv;
            if (mpv == null) return false;
            try { return mpv.TryCaptureRawFrame(out frame); }
            catch (Exception ex)
            {
                Logger.Debug($"[Browse] 视频格抓取快照异常 tag={_logTag} error={ex.GetType().Name} message={ex.Message}");
                frame = null;
                return false;
            }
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
            Logger.Debug($"[Browse] 视频格解码器已停止 tag={_logTag}");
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
            Logger.Debug($"[Browse] 视频格解码器已释放 tag={_logTag} playbackQuality={_playbackQuality} audio={_audioEnabled}");
        }
    }
}
