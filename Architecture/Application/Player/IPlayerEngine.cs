namespace LibmpvIptvClient.Architecture.Application.Player
{
    public interface IPlayerEngine
    {
        void Play(string url);
        void Stop();
        void Pause(bool paused);
        void SeekAbsolute(double seconds);
        void SeekRelative(double seconds);
        void SetVolume(double volume);
        void SetMute(bool muted);
        void SetSpeed(double speed);
        void SetAspectRatio(string ratio);

        /// <summary>
        /// 应用反交错设置（deinterlace + field-parity + vf）
        /// </summary>
        void SetDeinterlace(string mode, string? fieldParity = null, string? algorithm = null);
        double? GetTimePos();
        double? GetDuration();
        void EnsureReadyForLoad();
        bool IsEofReached();
        void LoadWithPrefetch(string url, System.Collections.Generic.IEnumerable<string> nextUrls);

        /// <summary>Fast-zap: switch to the playlist entry that is currently prefetched when it matches url. Returns false otherwise.</summary>
        bool SwitchToPrefetchedNext(string url);

        /// <summary>(Re)anchor the prefetch window to one upcoming URL without interrupting the playing entry; pass null to drop it.</summary>
        void AnchorPrefetch(string? nextUrl);
        void SetPropertyString(string name, string value);
        void SetRecordingMode(bool recording);

        /// <summary>
        /// Switches the player between the live profile (cache-pause off, small buffers) and the VOD
        /// profile (cache-pause on so a slow source shows a buffering state instead of black video).
        /// </summary>
        void SetVodMode(bool vod);
        string? GetPropertyString(string name);
        double? GetPropertyDouble(string name);
        long? GetPropertyLong(string name);
        bool? GetPropertyBool(string name);
    }
}