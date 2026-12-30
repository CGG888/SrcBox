using System.Collections.Generic;
using LibmpvIptvClient.Architecture.Application.Player;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Records what the app hands to the player instead of decoding anything, so view-model level
    /// behaviour (which url gets requested, when a seek happens) can be asserted in-process.
    /// </summary>
    public sealed class FakePlayerEngine : IPlayerEngine
    {
        public List<string> Played { get; } = new List<string>();
        /// <summary>Every load request together with the buffering family active at that moment.</summary>
        public List<(string Url, PlaybackBufferMode Mode)> Loads { get; } = new List<(string Url, PlaybackBufferMode Mode)>();
        /// <summary>Loads that asked the player to queue next-channel prefetch entries.</summary>
        public List<string> PrefetchLoads { get; } = new List<string>();
        /// <summary>Neighbour lists passed with each LoadWithPrefetch call.</summary>
        public List<List<string>> PrefetchNeighbors { get; } = new List<List<string>>();
        /// <summary>VOD loads together with the proxy address the view model resolved for them.</summary>
        public List<(string Url, string? ProxyUrl)> VodLoads { get; } = new List<(string Url, string? ProxyUrl)>();
        public List<double> RelativeSeeks { get; } = new List<double>();
        public List<double> AbsoluteSeeks { get; } = new List<double>();
        public double TimePos { get; set; }
        public double? Duration { get; set; }
        public bool EofReached { get; set; }
        /// <summary>Simulates mpv having auto-advanced to a prefetched neighbour channel entry.</summary>
        public bool PlayingPrefetchedNeighbor { get; set; }
        public int StopCount { get; private set; }

        /// <summary>Property values the fake player reports (name -> string/long/double/bool).</summary>
        public Dictionary<string, object?> Properties { get; } = new Dictionary<string, object?>(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>Property writes the code under test performed.</summary>
        public Dictionary<string, string> SetProperties { get; } = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);

        public void Play(string url)
        {
            Played.Add(url);
            Loads.Add((url, BufferMode));
        }
        public void PlayVod(string url, string? proxyUrl)
        {
            Played.Add(url);
            Loads.Add((url, BufferMode));
            VodLoads.Add((url, proxyUrl));
        }
        public void Stop() { StopCount++; }
        public void Pause(bool paused) { }
        public void SeekAbsolute(double seconds) => AbsoluteSeeks.Add(seconds);
        public void SeekRelative(double seconds) => RelativeSeeks.Add(seconds);
        public void SetVolume(double volume) { }
        public void SetMute(bool muted) { }
        public void SetSpeed(double speed) { }
        public void SetAspectRatio(string ratio) { }
        public void SetDeinterlace(string mode, string? fieldParity = null, string? algorithm = null) { }
        public double? GetTimePos() => TimePos;
        public double? GetDuration() => Duration;
        public void EnsureReadyForLoad() { }
        public bool IsEofReached() => EofReached;
        public void LoadWithPrefetch(string url, IEnumerable<string> nextUrls)
        {
            PrefetchLoads.Add(url);
            PrefetchNeighbors.Add(new List<string>(nextUrls));
            Played.Add(url);
            Loads.Add((url, BufferMode));
        }
        public bool SwitchToPrefetchedNext(string url) => false;
        public void AnchorPrefetch(string? nextUrl) { }
        public bool IsPlayingPrefetchedNeighbor() => PlayingPrefetchedNeighbor;
        public void SetPropertyString(string name, string value) => SetProperties[name] = value;
        public void SetRecordingMode(bool recording) { }
        public bool VodMode { get; private set; }
        public PlaybackBufferMode BufferMode { get; private set; } = PlaybackBufferMode.Live;
        public void SetPlaybackBufferMode(PlaybackBufferMode mode) => BufferMode = mode;
        public PlaybackPhase Phase { get; private set; } = PlaybackPhase.Playing;
        public List<PlaybackPhase> PhaseHistory { get; } = new List<PlaybackPhase>();
        public (string? ProbeSize, string? AnalyzeDuration)? LastProbeOverride { get; private set; }
        public int ProbeOverrideSetCount { get; private set; }
        public void SetPlaybackPhase(PlaybackPhase phase)
        {
            Phase = phase;
            PhaseHistory.Add(phase);
        }
        public void SetProbeOverride(string? probeSize, string? analyzeDuration)
        {
            LastProbeOverride = (probeSize, analyzeDuration);
            ProbeOverrideSetCount++;
        }
        public void SetVodMode(bool vod)
        {
            VodMode = vod;
            BufferMode = vod ? PlaybackBufferMode.Vod : PlaybackBufferMode.Live;
        }
        public string? GetPropertyString(string name)
            => Properties.TryGetValue(name, out var v) ? v as string : null;
        public double? GetPropertyDouble(string name)
            => Properties.TryGetValue(name, out var v) && v is double d ? d : null;
        public long? GetPropertyLong(string name)
            => Properties.TryGetValue(name, out var v) ? v switch { long l => l, int i => i, _ => null } : null;
        public bool? GetPropertyBool(string name)
            => Properties.TryGetValue(name, out var v) && v is bool b ? b : null;
    }
}
