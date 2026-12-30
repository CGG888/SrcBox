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
        /// <summary>Live signal lost; keeping the channel and automatically reconnecting within the wait budget.</summary>
        Reconnecting,
        /// <summary>Live reconnect wait budget elapsed without recovery; the channel is kept for a manual retry.</summary>
        ReconnectExhausted,
    }

    /// <summary>
    /// Decides how the notice hosted above the video surface treats pointer input. The notice is a
    /// separate top-level WPF popup over the WinForms video surface; letting it hit-test or activate
    /// steals input from the player (and can leave mouse capture stuck on a dismissed popup).
    /// Every notice is therefore decoration only and never intercepts input. Retry remains
    /// available through the player surface click when <see cref="ShowsRetryAction"/> is true.
    /// </summary>
    public static class PlaybackNoticeInputPolicy
    {
        public static bool IsClickThrough(PlaybackNoticeKind kind)
            => true;

        public static bool ShowsRetryAction(PlaybackNoticeKind kind)
            => kind != PlaybackNoticeKind.None
               && kind != PlaybackNoticeKind.Buffering
               && kind != PlaybackNoticeKind.Reconnecting;

        /// <summary>
        /// Since the notice never receives pointer input, an actionable failure notice consumes a
        /// left click arriving on the video surface underneath as its retry action.
        /// </summary>
        public static bool ShouldRetryOnSurfaceClick(bool noticeVisible, PlaybackNoticeKind kind)
            => noticeVisible && ShowsRetryAction(kind);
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
