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
    /// Decides how the notice hosted above the video surface treats pointer input. Buffering is
    /// purely informational, so it must never sit between the user and the player controls.
    /// Failure notices stay interactive because they offer an explicit retry action.
    /// </summary>
    public static class PlaybackNoticeInputPolicy
    {
        public static bool IsClickThrough(PlaybackNoticeKind kind)
            => kind == PlaybackNoticeKind.Buffering;

        public static bool ShowsRetryAction(PlaybackNoticeKind kind)
            => kind != PlaybackNoticeKind.None && kind != PlaybackNoticeKind.Buffering;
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
