namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>
    /// Minimal decoding surface needed by Browse mode. Kept separate from IPlayerEngine so
    /// previews never inherit recording, VOD, source-fallback or audio behaviour.
    /// </summary>
    public interface IBrowsePreviewEngine : System.IDisposable
    {
        void Load(string url);
        bool TryCaptureFrame(out MpvRawFrame? frame);
        void Stop();
    }

    /// <summary>Playback state reported by a real video-output preview tile.</summary>
    public readonly record struct BrowseVideoPlaybackStatus(bool HasFrame, bool Buffering, bool Ended, bool Idle);

    /// <summary>
    /// A preview engine that renders straight into its own tile surface like normal playback,
    /// instead of polling screenshots. Pausing keeps the last rendered frame on screen.
    /// </summary>
    public interface IBrowseVideoPreviewEngine : IBrowsePreviewEngine
    {
        void Pause();
        void Resume();
        BrowseVideoPlaybackStatus GetPlaybackStatus();
    }
}
