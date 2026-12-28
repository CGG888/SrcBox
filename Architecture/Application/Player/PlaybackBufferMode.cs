using System;
using System.Collections.Generic;
using System.Globalization;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>Playback families that need different demuxer cache budgets.</summary>
    public enum PlaybackBufferMode
    {
        Live = 0,
        Replay = 1,
        Timeshift = 2,
        Vod = 3
    }

    /// <summary>
    /// Coarse playback phase used only by the opt-in cache phase overlay. Playing is the stable
    /// phase and must reproduce the legacy five cache profiles exactly.
    /// </summary>
    public enum PlaybackPhase
    {
        Playing = 0,
        Opening = 1,
        Probing = 2,
        Recovering = 3
    }

    /// <summary>
    /// Resolved mpv cache profile for one load. Nullable tuning values are left to the
    /// protocol-specific setup (HLS readahead, RTP timeout, ...) when they are null.
    /// </summary>
    public sealed class PlaybackCacheProfile
    {
        public PlaybackBufferMode Mode { get; init; }
        public bool Enabled { get; init; }
        public int CacheSecs { get; init; }
        public string DemuxerMaxBytes { get; init; } = "";
        public string DemuxerMaxBackBytes { get; init; } = "";
        public double? DemuxerReadaheadSecs { get; init; }
        public int? NetworkTimeoutSec { get; init; }
        public bool CachePause { get; init; }
        /// <summary>Hold the first frame until the cache reaches CachePauseWaitSecs (VOD only).</summary>
        public bool CachePauseInitial { get; init; }
        public double CachePauseWaitSecs { get; init; } = 1.0;

        public string ModeName => Mode switch
        {
            PlaybackBufferMode.Live => "Live",
            PlaybackBufferMode.Replay => "Replay",
            PlaybackBufferMode.Timeshift => "Timeshift",
            PlaybackBufferMode.Vod => "Vod",
            _ => "Live"
        };

        /// <summary>Builds the ordered list of mpv properties that describe this profile.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> ToMpvProperties()
        {
            var inv = CultureInfo.InvariantCulture;
            var props = new List<KeyValuePair<string, string>>
            {
                new("cache", Enabled ? "yes" : "no"),
                new("demuxer-max-bytes", DemuxerMaxBytes),
                new("demuxer-max-back-bytes", DemuxerMaxBackBytes),
                new("cache-pause", CachePause ? "yes" : "no"),
                // VOD holds the first frame for a short warm-up so a weak start does not immediately
                // underrun; live/replay keep the historical "never wait" behaviour.
                new("cache-pause-initial", CachePauseInitial ? "yes" : "no"),
                new("cache-pause-wait", CachePauseWaitSecs.ToString("0.###", inv))
            };
            if (Enabled && CacheSecs > 0)
            {
                props.Add(new KeyValuePair<string, string>("cache-secs", CacheSecs.ToString(inv)));
            }
            if (DemuxerReadaheadSecs.HasValue)
            {
                props.Add(new KeyValuePair<string, string>("demuxer-readahead-secs",
                    DemuxerReadaheadSecs.Value.ToString("0.###", inv)));
            }
            if (NetworkTimeoutSec.HasValue)
            {
                props.Add(new KeyValuePair<string, string>("network-timeout",
                    NetworkTimeoutSec.Value.ToString(inv)));
            }
            return props;
        }

        /// <summary>One-line summary used by the [Cache] log entry.</summary>
        public string Describe()
        {
            var inv = CultureInfo.InvariantCulture;
            return string.Format(inv,
                "mode={0} cache={1} cache-secs={2} max-bytes={3} max-back-bytes={4} readahead={5} network-timeout={6} cache-pause={7} cache-pause-initial={8} cache-pause-wait={9}",
                ModeName,
                Enabled ? "yes" : "no",
                Enabled ? CacheSecs.ToString(inv) : "n/a",
                DemuxerMaxBytes,
                DemuxerMaxBackBytes,
                DemuxerReadaheadSecs.HasValue ? DemuxerReadaheadSecs.Value.ToString("0.###", inv) : "proto",
                NetworkTimeoutSec.HasValue ? NetworkTimeoutSec.Value.ToString(inv) : "proto",
                CachePause ? "yes" : "no",
                CachePauseInitial ? "yes" : "no",
                CachePauseWaitSecs.ToString("0.###", inv));
        }
    }

    /// <summary>
    /// Central factory for per-mode cache budgets. Live stays close to the user's low-latency
    /// settings, while archive and VOD modes buffer enough to ride out a slow upstream.
    /// </summary>
    /// <summary>VOD buffer size tier chosen from the stream once mpv reports its video height/bitrate.</summary>
    public enum VodBufferTier
    {
        /// <summary>Default tier: 1080P and below, keeps memory low while still buffering ~20s.</summary>
        Standard = 0,
        /// <summary>4K / high-bitrate tier: deeper forward buffer and read-ahead.</summary>
        High = 1
    }

    public static class PlaybackCacheProfiles
    {
        public const int ReplayMinCacheSecs = 30;
        public const int TimeshiftMinCacheSecs = 60;
        public const int VodMinCacheSecs = 120;
        public const int RecordingMinCacheSecs = 60;

        public const string VodStandardMaxBytes = "160MiB";
        public const string VodStandardBackBytes = "32MiB";
        public const double VodStandardReadaheadSecs = 20;
        public const string VodHighMaxBytes = "256MiB";
        public const string VodHighBackBytes = "64MiB";
        public const double VodHighReadaheadSecs = 30;
        public const double VodCachePauseWaitSecs = 1.5;

        public static PlaybackCacheProfile For(
            PlaybackBufferMode mode,
            PlaybackSettings settings,
            bool isRecordingPlayer = false,
            PlaybackPhase phase = PlaybackPhase.Playing,
            VodBufferTier vodTier = VodBufferTier.Standard)
        {
            settings ??= new PlaybackSettings();
            var userSecs = SafeCeil(settings.CacheSecs);
            var userTimeout = settings.MpvNetworkTimeoutSec;

            if (isRecordingPlayer)
            {
                return new PlaybackCacheProfile
                {
                    Mode = PlaybackBufferMode.Live,
                    Enabled = true,
                    CacheSecs = Math.Max(RecordingMinCacheSecs, userSecs),
                    DemuxerMaxBytes = "512MiB",
                    DemuxerMaxBackBytes = "256MiB",
                    DemuxerReadaheadSecs = 60,
                    NetworkTimeoutSec = userTimeout > 0 ? userTimeout : null,
                    CachePause = false
                };
            }

            PlaybackCacheProfile profile;
            switch (mode)
            {
                case PlaybackBufferMode.Replay:
                    profile = ArchiveProfile(PlaybackBufferMode.Replay, ReplayMinCacheSecs, "128MiB", "64MiB", 12, 15, userSecs, userTimeout);
                    break;
                case PlaybackBufferMode.Timeshift:
                    profile = ArchiveProfile(PlaybackBufferMode.Timeshift, TimeshiftMinCacheSecs, "256MiB", "128MiB", 30, 30, userSecs, userTimeout);
                    break;
                case PlaybackBufferMode.Vod:
                    profile = vodTier == VodBufferTier.High
                        ? ArchiveProfile(PlaybackBufferMode.Vod, VodMinCacheSecs, VodHighMaxBytes, VodHighBackBytes, VodHighReadaheadSecs, 30, userSecs, userTimeout)
                        : ArchiveProfile(PlaybackBufferMode.Vod, VodMinCacheSecs, VodStandardMaxBytes, VodStandardBackBytes, VodStandardReadaheadSecs, 30, userSecs, userTimeout);
                    // VOD is the only family that waits briefly for a small initial cache: it trades a
                    // fraction of a second of first-frame latency for far fewer startup stalls on weak links.
                    profile = new PlaybackCacheProfile
                    {
                        Mode = profile.Mode,
                        Enabled = profile.Enabled,
                        CacheSecs = profile.CacheSecs,
                        DemuxerMaxBytes = profile.DemuxerMaxBytes,
                        DemuxerMaxBackBytes = profile.DemuxerMaxBackBytes,
                        DemuxerReadaheadSecs = profile.DemuxerReadaheadSecs,
                        NetworkTimeoutSec = profile.NetworkTimeoutSec,
                        CachePause = true,
                        CachePauseInitial = true,
                        CachePauseWaitSecs = VodCachePauseWaitSecs
                    };
                    break;
                default:
                    profile = BuildLiveProfile(settings, userSecs, userTimeout);
                    break;
            }

            if (ShouldApplyPhaseOverlay(settings, phase))
                profile = WithPhaseOverlay(profile);
            return profile;
        }

        /// <summary>
        /// S2-05: only Opening/Probing/Recovering are overlaid; Playing never changes the five
        /// documented profiles. Recording and callers that do not opt in keep the legacy path.
        /// </summary>
        internal static bool ShouldApplyPhaseOverlay(PlaybackSettings? settings, PlaybackPhase phase)
        {
            return settings?.Optimizations?.EnableCachePhaseOverlay == true
                && phase != PlaybackPhase.Playing;
        }

        static PlaybackCacheProfile WithPhaseOverlay(PlaybackCacheProfile profile)
        {
            var cacheSecs = profile.Enabled && profile.CacheSecs > 0
                ? Math.Min(profile.CacheSecs, 2)
                : 2;
            return new PlaybackCacheProfile
            {
                Mode = profile.Mode,
                Enabled = true,
                CacheSecs = cacheSecs,
                DemuxerMaxBytes = profile.DemuxerMaxBytes,
                DemuxerMaxBackBytes = profile.DemuxerMaxBackBytes,
                DemuxerReadaheadSecs = 1,
                NetworkTimeoutSec = profile.NetworkTimeoutSec,
                CachePause = false,
                CachePauseInitial = false,
                CachePauseWaitSecs = profile.CachePauseWaitSecs
            };
        }

        private static PlaybackCacheProfile BuildLiveProfile(PlaybackSettings settings, int userSecs, int userTimeout)
        {
            // UDP optimization deliberately asks for a larger live window; keep that intent.
            var udpOptimized = settings.EnableUdpOptimization;
            var enabled = settings.CacheSecs > 0 || udpOptimized;
            var cacheSecs = udpOptimized ? Math.Max(12, userSecs) : userSecs;
            var maxBytesMiB = Math.Max(1, settings.DemuxerMaxBytesMiB);
            var backBytesMiB = Math.Max(1, udpOptimized ? Math.Max(256, settings.DemuxerMaxBackBytesMiB) : settings.DemuxerMaxBackBytesMiB);

            return new PlaybackCacheProfile
            {
                Mode = PlaybackBufferMode.Live,
                Enabled = enabled,
                CacheSecs = cacheSecs,
                DemuxerMaxBytes = maxBytesMiB.ToString(CultureInfo.InvariantCulture) + "MiB",
                DemuxerMaxBackBytes = backBytesMiB.ToString(CultureInfo.InvariantCulture) + "MiB",
                // Live readahead stays with the protocol/HLS adaptive setup.
                DemuxerReadaheadSecs = null,
                NetworkTimeoutSec = userTimeout > 0 ? userTimeout : null,
                CachePause = false
            };
        }

        private static PlaybackCacheProfile ArchiveProfile(
            PlaybackBufferMode mode, int minCacheSecs, string maxBytes, string backBytes,
            double readaheadSecs, int minTimeoutSec, int userSecs, int userTimeout)
        {
            return new PlaybackCacheProfile
            {
                Mode = mode,
                Enabled = true,
                CacheSecs = Math.Max(minCacheSecs, userSecs),
                DemuxerMaxBytes = maxBytes,
                DemuxerMaxBackBytes = backBytes,
                DemuxerReadaheadSecs = readaheadSecs,
                NetworkTimeoutSec = Math.Max(minTimeoutSec, userTimeout),
                CachePause = true
            };
        }

        private static int SafeCeil(double secs)
        {
            if (double.IsNaN(secs) || double.IsInfinity(secs) || secs <= 0) return 0;
            // Clamp to a day so corrupted settings cannot ask mpv for an absurd cache window.
            return (int)Math.Min(86400, Math.Ceiling(secs));
        }

        /// <summary>Maps a shell playback mode name (Live/Replay/Timeshift/Vod/RecordingPlayback/LocalFile) to its buffer family.</summary>
        public static PlaybackBufferMode ForPlaybackModeName(string? playbackModeName)
        {
            switch (playbackModeName)
            {
                case "Replay": return PlaybackBufferMode.Replay;
                case "Timeshift": return PlaybackBufferMode.Timeshift;
                case "Vod":
                case "RecordingPlayback":
                case "LocalFile":
                    return PlaybackBufferMode.Vod;
                default:
                    return PlaybackBufferMode.Live;
            }
        }
    }
}
