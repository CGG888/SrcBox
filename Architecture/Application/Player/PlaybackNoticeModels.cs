namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>
    /// Describes why the video area is currently covering the playback surface.
    /// </summary>
    public enum PlaybackNoticeKind
    {
        None,
        Buffering,
        Unresponsive,
        UpstreamOffline,
        SourceSilent,
        ProbeInconclusive,
    }

    /// <summary>
    /// Raised when a stalled playback needs an asynchronous upstream reachability probe.
    /// </summary>
    public sealed record PlaybackStallProbeRequest(
        int Generation,
        string Url,
        string ChannelName,
        string PlaybackModeName);
}
