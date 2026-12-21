using LibmpvIptvClient.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// mpv keeps "volume" at 100 = unity, so the configured user gain and loudness ceiling both become
    /// extra "volume-gain". These tests pin that mapping and its full supported range down.
    /// </summary>
    [TestClass]
    public class VolumeMathTests
    {
        const double Tolerance = 0.01;

        [TestMethod]
        public void CeilingGain_AtUnityCeiling_HasNoBoost()
        {
            Assert.AreEqual(0.0, VolumeMath.CeilingGainDb(100), Tolerance, "100% is the source level");
        }

        [TestMethod]
        public void CeilingGain_TracksTheConfiguredCeiling()
        {
            Assert.AreEqual(2.28, VolumeMath.CeilingGainDb(130), Tolerance);
            Assert.AreEqual(6.02, VolumeMath.CeilingGainDb(200), Tolerance);
        }

        [TestMethod]
        public void CeilingGain_UsesFullRangeUpToMaxVolume()
        {
            Assert.AreEqual(12.0412, VolumeMath.CeilingGainDb(400), Tolerance);
            Assert.AreEqual(20.0, VolumeMath.CeilingGainDb(1000), Tolerance);
            Assert.AreEqual(20.0, VolumeMath.CeilingGainDb(1500), Tolerance, "values above the UI range clamp to 1000%");
        }

        [TestMethod]
        public void CeilingGain_IgnoresCeilingsBelowUnity()
        {
            Assert.AreEqual(0.0, VolumeMath.CeilingGainDb(0), Tolerance);
            Assert.AreEqual(0.0, VolumeMath.CeilingGainDb(50), Tolerance);
        }

        [TestMethod]
        public void Gain_AddsTheUserGainToTheCeiling()
        {
            Assert.AreEqual(6.0, VolumeMath.GainDb(6, 100), Tolerance);
            Assert.AreEqual(6.02, VolumeMath.GainDb(0, 200), Tolerance);
            Assert.AreEqual(-3.72, VolumeMath.GainDb(-6, 130), Tolerance);
            Assert.AreEqual(36.0206, VolumeMath.GainDb(30, 200), Tolerance);
        }

        [TestMethod]
        public void Gain_UsesTheFullRangeConfiguredInMpv()
        {
            Assert.AreEqual(60.0, VolumeMath.GainDb(60, 100), Tolerance);
            Assert.AreEqual(72.0412, VolumeMath.GainDb(60, 400), Tolerance);
            Assert.AreEqual(80.0, VolumeMath.GainDb(60, 1000), Tolerance);
            Assert.AreEqual(-150.0, VolumeMath.GainDb(-150, 100), Tolerance);
            Assert.AreEqual(-143.9794, VolumeMath.GainDb(-180, 200), Tolerance, "the user gain is floored first, then the ceiling boost is added");
            Assert.AreEqual(-150.0, VolumeMath.MpvGainMinDb, Tolerance);
            Assert.AreEqual(80.0, VolumeMath.MpvGainMaxDb, Tolerance);
        }
    }
}
