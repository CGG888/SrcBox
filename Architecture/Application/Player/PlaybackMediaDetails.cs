using System;
using System.Globalization;
using System.Text;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>Video/audio/container details reported by the decoder for the active stream.</summary>
    public sealed record PlaybackMediaSnapshot
    {
        public string VideoCodec { get; init; } = "";
        public int Width { get; init; }
        public int Height { get; init; }
        public double? Fps { get; init; }
        public double? VideoBitrateKbps { get; init; }
        public string AudioCodec { get; init; } = "";
        public int? AudioChannels { get; init; }
        public int? AudioSampleRate { get; init; }
        public double? AudioBitrateKbps { get; init; }
        public string Container { get; init; } = "";
        public double? DurationSeconds { get; init; }
        public double? FileSizeBytes { get; init; }

        public bool HasVideo => Width > 0 || Height > 0 || !string.IsNullOrWhiteSpace(VideoCodec);
        public bool HasAudio => !string.IsNullOrWhiteSpace(AudioCodec) || AudioChannels.HasValue || AudioSampleRate.HasValue;
        public bool HasAnyDetails => HasVideo || HasAudio || !string.IsNullOrWhiteSpace(Container) || DurationSeconds.HasValue || FileSizeBytes.HasValue;
    }

    /// <summary>
    /// Captures the stream details reported by mpv so the first successful load of a channel can be
    /// written to the log once the decoder knows its codecs, resolution, frame rate and bitrates.
    /// </summary>
    public static class PlaybackMediaDetails
    {
        public static PlaybackMediaSnapshot Capture(IPlayerEngine? engine, double? durationSeconds)
        {
            var snapshot = new PlaybackMediaSnapshot { DurationSeconds = durationSeconds };
            if (engine == null) return snapshot;

            snapshot = snapshot with
            {
                VideoCodec = ReadString(engine, "video-codec"),
                Width = ToInt(ReadDouble(engine, "width")),
                Height = ToInt(ReadDouble(engine, "height")),
                Fps = ReadDouble(engine, "estimated-vf-fps") ?? ReadDouble(engine, "container-fps") ?? ReadDouble(engine, "fps"),
                VideoBitrateKbps = ReadKbps(engine, "video-bitrate"),
                AudioCodec = ReadString(engine, "audio-codec"),
                AudioChannels = ReadInt(engine, "audio-params/channel-count") ?? ReadInt(engine, "audio-params/channels"),
                AudioSampleRate = ReadInt(engine, "audio-samplerate"),
                AudioBitrateKbps = ReadKbps(engine, "audio-bitrate"),
                Container = ReadString(engine, "file-format"),
                FileSizeBytes = ReadDouble(engine, "file-size")
            };
            return snapshot;
        }

        /// <summary>Single-line, culture-invariant description of the snapshot for log output.</summary>
        public static string FormatSummary(PlaybackMediaSnapshot s)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();

            if (s.HasVideo)
            {
                sb.Append("video=");
                sb.Append(string.IsNullOrWhiteSpace(s.VideoCodec) ? "unknown" : s.VideoCodec);
                if (s.Width > 0 || s.Height > 0) sb.Append(' ').Append(s.Width.ToString(inv)).Append('x').Append(s.Height.ToString(inv));
                if (s.Fps.HasValue && s.Fps.Value > 0) sb.Append('@').Append(s.Fps.Value.ToString("0.###", inv)).Append("fps");
                if (s.VideoBitrateKbps.HasValue && s.VideoBitrateKbps.Value > 0) sb.Append(' ').Append(s.VideoBitrateKbps.Value.ToString("0", inv)).Append("kbps");
            }
            else
            {
                sb.Append("video=n/a");
            }

            sb.Append(" | ");
            if (s.HasAudio)
            {
                sb.Append("audio=");
                sb.Append(string.IsNullOrWhiteSpace(s.AudioCodec) ? "unknown" : s.AudioCodec);
                if (s.AudioChannels.HasValue && s.AudioChannels.Value > 0) sb.Append(' ').Append(s.AudioChannels.Value.ToString(inv)).Append("ch");
                if (s.AudioSampleRate.HasValue && s.AudioSampleRate.Value > 0) sb.Append(' ').Append(s.AudioSampleRate.Value.ToString(inv)).Append("Hz");
                if (s.AudioBitrateKbps.HasValue && s.AudioBitrateKbps.Value > 0) sb.Append(' ').Append(s.AudioBitrateKbps.Value.ToString("0", inv)).Append("kbps");
            }
            else
            {
                sb.Append("audio=n/a");
            }

            sb.Append(" | container=").Append(string.IsNullOrWhiteSpace(s.Container) ? "n/a" : s.Container);

            sb.Append(" | duration=");
            if (s.DurationSeconds.HasValue && s.DurationSeconds.Value > 0)
            {
                sb.Append(TimeSpan.FromSeconds(s.DurationSeconds.Value).ToString(@"hh\:mm\:ss", inv))
                  .Append('(').Append(s.DurationSeconds.Value.ToString("0.###", inv)).Append("s)");
            }
            else
            {
                sb.Append("n/a");
            }

            if (s.FileSizeBytes.HasValue && s.FileSizeBytes.Value > 0)
            {
                sb.Append(" | size=").Append((s.FileSizeBytes.Value / (1024d * 1024d)).ToString("0.##", inv)).Append("MiB");
            }

            return sb.ToString();
        }

        private static string ReadString(IPlayerEngine engine, string name)
        {
            try { return (engine.GetPropertyString(name) ?? "").Trim(); } catch { return ""; }
        }

        private static double? ReadDouble(IPlayerEngine engine, string name)
        {
            try
            {
                var v = engine.GetPropertyDouble(name);
                return v.HasValue && !double.IsNaN(v.Value) && !double.IsInfinity(v.Value) ? v : null;
            }
            catch { return null; }
        }

        private static int? ReadInt(IPlayerEngine engine, string name)
        {
            try
            {
                var v = engine.GetPropertyLong(name);
                if (v.HasValue) return (int)Math.Clamp(v.Value, 0, int.MaxValue);
            }
            catch { }
            var d = ReadDouble(engine, name);
            return d.HasValue ? ToInt(d) : null;
        }

        private static double? ReadKbps(IPlayerEngine engine, string name)
        {
            // mpv reports these two properties in bits per second.
            var bps = ReadDouble(engine, name);
            if (!bps.HasValue || bps.Value <= 0) return null;
            return bps.Value / 1000d;
        }

        private static int ToInt(double? value)
        {
            if (!value.HasValue || value.Value <= 0) return 0;
            return (int)Math.Round(value.Value);
        }
    }
}
