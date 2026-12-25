using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class AudioLimiterChainTests
    {
        const double Tolerance = 0.001;

        static PlaybackSettings Settings(bool chainEnabled, double gain = 10, int max = 150) => new PlaybackSettings
        {
            Volume = 100,
            VolumeGain = gain,
            VolumeMax = max,
            AudioDelay = 0,
            Optimizations = new PlaybackOptimizationSettings { EnableAudioLimiterChain = chainEnabled }
        };

        static MpvInterop CreateEngine(PlaybackSettings settings)
        {
            var mpv = new MpvInterop("test-audio-chain");
            mpv.SetSettings(settings);
            mpv.Create();
            mpv.Initialize();
            return mpv;
        }

        [TestMethod]
        public void Build_PlacesGainBeforeAlimiterWithDocumentedParameters()
        {
            Assert.AreEqual("lavfi=[volume=3dB,alimiter=limit=0.95:level=false]", AudioFilterChain.Build(3));
            Assert.AreEqual("lavfi=[volume=-3.5dB,alimiter=limit=0.95:level=false]", AudioFilterChain.Build(-3.5));
        }

        [TestMethod]
        public void Build_ClampsGainToTheMpvRuntimeRange()
        {
            Assert.AreEqual("lavfi=[volume=-150dB,alimiter=limit=0.95:level=false]", AudioFilterChain.Build(-999));
            Assert.AreEqual("lavfi=[volume=80dB,alimiter=limit=0.95:level=false]", AudioFilterChain.Build(999));
        }

        [TestMethod]
        public void VerifyApplied_RequiresBothGainAndLimiterInTheReadback()
        {
            Assert.IsTrue(AudioFilterChain.VerifyApplied(
                "lavfi=graph=%42%volume=3dB,alimiter=limit=0.95:level=false"));
            Assert.IsFalse(AudioFilterChain.VerifyApplied(""));
            Assert.IsFalse(AudioFilterChain.VerifyApplied(null));
            Assert.IsFalse(AudioFilterChain.VerifyApplied("lavfi=graph=volume=3dB"));
            Assert.IsFalse(AudioFilterChain.VerifyApplied("alimiter=limit=0.95:level=false"));
        }

        [TestMethod]
        public void Resolve_SwitchDefaultsOffAndParticipatesInRecommendation()
        {
            var opt = new PlaybackOptimizationSettings();
            Assert.IsFalse(opt.EnableAudioLimiterChain);

            opt.SetAll(true);
            Assert.IsTrue(opt.EnableAudioLimiterChain);
            Assert.IsTrue(opt.AllEnabled);

            var copy = new PlaybackOptimizationSettings();
            copy.CopyFrom(opt);
            Assert.IsTrue(copy.EnableAudioLimiterChain);

            opt.SetAll(false);
            Assert.IsFalse(opt.EnableAudioLimiterChain);
            Assert.IsFalse(opt.IsAnyEnabled);
        }

        [TestMethod]
        public void Engine_ChainOff_KeepsLegacyVolumeGainAndNoAf()
        {
            var settings = Settings(chainEnabled: false);
            using var mpv = CreateEngine(settings);

            var af = mpv.GetString("af");
            Assert.IsTrue(string.IsNullOrEmpty(af), "af must stay empty when the switch is off");
            var gain = mpv.GetDouble("volume-gain");
            Assert.IsNotNull(gain);
            Assert.AreEqual(VolumeMath.GainDb(10, 150), gain.Value, Tolerance);
            Assert.AreEqual(150, mpv.GetDouble("volume-max")!.Value, Tolerance);
        }

        [TestMethod]
        public void Engine_ChainOn_MovesGainIntoAfAndKeepsVolumeMax()
        {
            var settings = Settings(chainEnabled: true);
            using var mpv = CreateEngine(settings);

            var af = mpv.GetString("af");
            Assert.IsTrue(AudioFilterChain.VerifyApplied(af), "af readback was: " + af);
            StringAssert.Contains(af, "alimiter=limit=0.95:level=false");
            Assert.AreEqual(0, mpv.GetDouble("volume-gain")!.Value, Tolerance, "gain must not be applied twice");
            Assert.AreEqual(150, mpv.GetDouble("volume-max")!.Value, Tolerance);
        }

        [TestMethod]
        public void Engine_TogglingSwitchAtRuntime_MovesGainAndRestoresLegacyPath()
        {
            var settings = Settings(chainEnabled: false);
            using var mpv = CreateEngine(settings);
            var legacyGain = VolumeMath.GainDb(10, 150);

            settings.Optimizations.EnableAudioLimiterChain = true;
            mpv.ApplyAudioSettings();
            Assert.IsTrue(AudioFilterChain.VerifyApplied(mpv.GetString("af")));
            Assert.AreEqual(0, mpv.GetDouble("volume-gain")!.Value, Tolerance);

            settings.Optimizations.EnableAudioLimiterChain = false;
            mpv.ApplyAudioSettings();
            Assert.IsTrue(string.IsNullOrEmpty(mpv.GetString("af")), "turning the switch off clears the chain");
            Assert.AreEqual(legacyGain, mpv.GetDouble("volume-gain")!.Value, Tolerance);
            Assert.AreEqual(150, mpv.GetDouble("volume-max")!.Value, Tolerance);
        }

        [TestMethod]
        public void Engine_RepeatedApplyWithSameGain_KeepsChainValid()
        {
            var settings = Settings(chainEnabled: true);
            using var mpv = CreateEngine(settings);

            mpv.ApplyAudioSettings();
            mpv.ApplyAudioSettings();

            Assert.IsTrue(AudioFilterChain.VerifyApplied(mpv.GetString("af")));
            Assert.AreEqual(0, mpv.GetDouble("volume-gain")!.Value, Tolerance);
        }

        [TestMethod]
        public void Engine_BoundaryGains_AreAcceptedInsideTheChain()
        {
            var low = Settings(chainEnabled: true, gain: -150, max: 100);
            using (var mpv = CreateEngine(low))
            {
                var af = mpv.GetString("af");
                Assert.IsTrue(AudioFilterChain.VerifyApplied(af), "af readback was: " + af);
                StringAssert.Contains(af, "volume=-150dB");
                Assert.AreEqual(0, mpv.GetDouble("volume-gain")!.Value, Tolerance);
            }

            var high = Settings(chainEnabled: true, gain: 60, max: 1000);
            using (var mpv = CreateEngine(high))
            {
                var af = mpv.GetString("af");
                Assert.IsTrue(AudioFilterChain.VerifyApplied(af), "af readback was: " + af);
                StringAssert.Contains(af, "volume=80dB");
                Assert.AreEqual(0, mpv.GetDouble("volume-gain")!.Value, Tolerance);
            }
        }
    }
}
