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
        void SetVolume(int volume);
        void SetMuted(bool muted);
    }
}
