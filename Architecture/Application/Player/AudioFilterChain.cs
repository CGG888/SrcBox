using System;
using System.Globalization;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>
    /// Opt-in CAP-AUDIO-CHAIN core: moves the user gain from mpv's volume-gain property into an
    /// explicit af chain so the alimiter sits after the gain (R-12). The chain keeps the documented
    /// order gain -> limiter and leaves volume-max in place as the final soft limiter.
    /// </summary>
    public static class AudioFilterChain
    {
        public const double LimiterLimit = 0.95;
        public const bool LimiterLevel = false;

        public static bool IsEnabled(PlaybackSettings? settings)
            => settings?.Optimizations?.EnableAudioLimiterChain == true;

        /// <summary>Builds the lavfi graph: volume gain (dB) followed by alimiter (limit=0.95, level=false).</summary>
        public static string Build(double gainDb)
        {
            var gain = Math.Clamp(gainDb, VolumeMath.MpvGainMinDb, VolumeMath.MpvGainMaxDb);
            var text = gain.ToString("0.###", CultureInfo.InvariantCulture);
            return string.Format(
                CultureInfo.InvariantCulture,
                "lavfi=[volume={0}dB,alimiter=limit={1}:level=false]",
                text,
                LimiterLimit.ToString("0.##", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// mpv normalises the af property (for example "lavfi=graph=%42%volume=3dB,alimiter=...").
        /// A readback missing either stage means the chain was not accepted and callers must fall back.
        /// </summary>
        public static bool VerifyApplied(string? afReadback)
        {
            if (string.IsNullOrWhiteSpace(afReadback)) return false;
            return afReadback!.Contains("volume=", StringComparison.OrdinalIgnoreCase)
                && afReadback.Contains("alimiter", StringComparison.OrdinalIgnoreCase);
        }
    }
}
