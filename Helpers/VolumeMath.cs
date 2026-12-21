using System;

namespace LibmpvIptvClient.Helpers
{
    /// <summary>
    /// Maps the UI volume onto the gain mpv should apply.
    ///
    /// mpv's own "volume" property already means unity at 100 (below that it follows a cubic curve).
    /// The user's gain is expressed in dB, while the "最大音量" (volume-max) slider is a linear amplitude
    /// ceiling above unity. Their sum is applied through "volume-gain". libmpv's default gain range is
    /// narrower than these settings, so MpvInterop must raise volume-gain-min/max before applying it.
    /// </summary>
    public static class VolumeMath
    {
        /// <summary>Lowest user gain supported by the settings slider (also mpv's configurable minimum).</summary>
        public const double MinUserGainDb = -150.0;

        /// <summary>Highest user gain supported by the settings slider.</summary>
        public const double MaxUserGainDb = 60.0;

        /// <summary>Boost at the 1000% volume ceiling (20 * log10(1000 / 100) = +20 dB).</summary>
        public const double MaxHeadroomDb = 20.0;

        /// <summary>Full runtime range that MpvInterop allows for "volume-gain".</summary>
        public const double MpvGainMinDb = MinUserGainDb;
        public const double MpvGainMaxDb = MaxUserGainDb + MaxHeadroomDb;

        /// <summary>Clamp a saved or UI gain to the supported user range.</summary>
        public static double ClampUserGainDb(double userGainDb)
            => Math.Clamp(userGainDb, MinUserGainDb, MaxUserGainDb);

        /// <summary>Extra gain, in dB, that the configured volume ceiling (percent) unlocks.</summary>
        public static double CeilingGainDb(double volumeMaxPercent)
        {
            var percent = Math.Clamp(volumeMaxPercent, 100.0, 1000.0);
            return 20.0 * Math.Log10(percent / 100.0);
        }

        /// <summary>Total "volume-gain" for the current settings, within the range configured in mpv.</summary>
        public static double GainDb(double userGainDb, double volumeMaxPercent)
        {
            var gain = ClampUserGainDb(userGainDb) + CeilingGainDb(volumeMaxPercent);
            return Math.Clamp(gain, MpvGainMinDb, MpvGainMaxDb);
        }
    }
}
