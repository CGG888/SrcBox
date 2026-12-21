using LibmpvIptvClient;
using LibmpvIptvClient.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Regression tests against the bundled libmpv. Its default volume-gain range (-96..+12 dB) rejected
    /// the gain computed from valid SrcBox settings, so the player must widen the runtime range first.
    /// </summary>
    [TestClass]
    public class VolumeGainIntegrationTests
    {
        const double Tolerance = 0.001;

        static MpvInterop CreateEngine(PlaybackSettings settings)
        {
            var mpv = new MpvInterop("test-volume");
            mpv.SetSettings(settings);
            mpv.Create();
            mpv.Initialize();
            return mpv;
        }

        static void AssertProperty(MpvInterop mpv, string name, double expected)
        {
            var actual = mpv.GetDouble(name);
            Assert.IsNotNull(actual, $"mpv did not return numeric property {name}");
            Assert.AreEqual(expected, actual.Value, Tolerance, $"unexpected mpv property {name}");
        }

        [TestMethod]
        public void Initialize_AcceptsGainAboveTheMpvDefaultMaximum()
        {
            var settings = new PlaybackSettings
            {
                Volume = 100,
                VolumeGain = 30,
                VolumeMax = 200,
                AudioDelay = 0,
            };
            using var mpv = CreateEngine(settings);

            AssertProperty(mpv, "volume-gain-min", -150);
            AssertProperty(mpv, "volume-gain-max", 80);
            AssertProperty(mpv, "volume-gain", 36.020599913);
            AssertProperty(mpv, "volume", 100);
            AssertProperty(mpv, "volume-max", 200);
        }

        [TestMethod]
        public void ApplyAudioSettings_AppliesBoundaryValuesAtRuntime()
        {
            var settings = new PlaybackSettings { VolumeGain = 30, VolumeMax = 200 };
            using var mpv = CreateEngine(settings);

            settings.VolumeGain = 60;
            settings.VolumeMax = 1000;
            mpv.ApplyAudioSettings();
            AssertProperty(mpv, "volume-gain", 80);

            settings.VolumeGain = -150;
            settings.VolumeMax = 100;
            mpv.ApplyAudioSettings();
            AssertProperty(mpv, "volume-gain", -150);

            settings.VolumeGain = -120;
            settings.VolumeMax = 400;
            mpv.ApplyAudioSettings();
            AssertProperty(mpv, "volume-gain", -107.958800174);
        }
    }
}
