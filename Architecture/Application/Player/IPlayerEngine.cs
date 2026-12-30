namespace LibmpvIptvClient.Architecture.Application.Player
{
    public interface IPlayerEngine
    {
        void Play(string url);
        /// <summary>
        /// Loads a VOD episode. Only this entry point may enable the per-load HTTP playback proxy;
        /// every other load must remain direct.
        /// </summary>
        void PlayVod(string url, string? proxyUrl);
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

        /// <summary>
        /// True when mpv is currently playing one of the prefetched neighbour entries instead of the
        /// active live URL, e.g. after an upstream EOF/error made the playlist advance on its own.
        /// The shell uses this to detect an unintended channel jump and reload the original channel.
        /// </summary>
        bool IsPlayingPrefetchedNeighbor();
        void SetPropertyString(string name, string value);
        void SetRecordingMode(bool recording);

        /// <summary>
        /// Selects the buffering family (Live/Replay/Timeshift/Vod) applied on the next load.
        /// </summary>
        void SetPlaybackBufferMode(PlaybackBufferMode mode);

        /// <summary>
        /// Coarse playback phase for the opt-in cache phase overlay. Calling it with the same phase
        /// is a no-op; when disabled it must not change the legacy five cache profiles.
        /// </summary>
        void SetPlaybackPhase(PlaybackPhase phase);

        /// <summary>
        /// Forces the next load to use the supplied lavf probe budget once. Used by the opt-in
        /// no-audio recovery; null values leave the normal protocol probe untouched.
        /// </summary>
        void SetProbeOverride(string? probeSize, string? analyzeDuration);

        /// <summary>Compatibility shim: true selects VOD buffering, false selects live.</summary>
        void SetVodMode(bool vod);
        string? GetPropertyString(string name);
        double? GetPropertyDouble(string name);
        long? GetPropertyLong(string name);
        bool? GetPropertyBool(string name);
    }
}
