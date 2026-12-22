using LibmpvIptvClient.Services.Vod;

namespace LibmpvIptvClient.Services.WebRemote.VodWeb
{
    /// <summary>Read-only snapshot of the VOD session owned by the desktop window.</summary>
    public sealed record VodDesktopSnapshot(
        bool Active,
        bool Paused,
        double Position,
        double Duration,
        string Title,
        int EpisodeIndex,
        string EpisodeName,
        string SourceName,
        bool Fullscreen)
    {
        public double Volume { get; init; }
        public bool Muted { get; init; }
        public int LineIndex { get; init; }
        public int LineCount { get; init; }
        public int EpisodeCount { get; init; }
        public string Year { get; init; } = "";
        public string TypeName { get; init; } = "";
        public string Area { get; init; } = "";
        public string Remarks { get; init; } = "";
        public string Description { get; init; } = "";
        public string Actors { get; init; } = "";
        public string Directors { get; init; } = "";
        public bool Favorite { get; init; }
    }

    /// <summary>Full metadata of the VOD currently owned by the desktop player.</summary>
    public sealed record VodDesktopContext(
        VodItem Detail,
        VodSourceRef Source,
        int LineIndex,
        int EpisodeIndex);

    /// <summary>
    /// Boundary between the web VOD controller and the WPF window. Implementations must marshal UI
    /// work to the window thread and must reject controls when VOD is no longer the active mode.
    /// </summary>
    public interface IVodDesktopHost
    {
        VodDesktopSnapshot GetSnapshot();
        bool Start(VodPlaybackResult result);
        bool Pause();
        bool Resume();
        bool Seek(double seconds);
        bool Stop();
        bool ToggleFullscreen();
        bool SetVolume(double volume);
        bool ToggleMute();
        VodDesktopContext? GetContext();
        Task<bool> StepEpisodeAsync(int delta, CancellationToken cancellationToken);
    }
}
