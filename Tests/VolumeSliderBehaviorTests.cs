using LibmpvIptvClient.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class VolumeSliderBehaviorTests
    {
        [TestMethod]
        public void Mute_SlidesToZero_AndUnmuteRestoresPreMuteVolume()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                var slider = new VolumeSlider { Volume = 65 };

                Assert.AreEqual(65, slider.DisplayedValue);

                slider.IsMuted = true;
                Assert.AreEqual(0, slider.DisplayedValue, "muting moves the slider thumb to 0");
                Assert.AreEqual(65, slider.Volume, "muting keeps the logical volume for restore");

                slider.IsMuted = false;
                Assert.AreEqual(65, slider.DisplayedValue, "unmuting restores the pre-mute position");
            });
        }

        [TestMethod]
        public void SetVolumeSilently_MovesSliderWithoutEchoingVolumeChanged()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                var slider = new VolumeSlider();
                var events = 0;
                slider.VolumeChanged += (_, __) => events++;

                slider.SetVolumeSilently(80);

                Assert.AreEqual(80, slider.Volume);
                Assert.AreEqual(80, slider.DisplayedValue, "external volume changes move the slider for feedback");
                Assert.AreEqual(0, events, "external sync must not echo VolumeChanged back to the host");
            });
        }

        [TestMethod]
        public void VolumeChangeWhileMuted_KeepsSliderAtZero_ThenUnmuteShowsLatestVolume()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                var slider = new VolumeSlider { Volume = 50 };
                slider.IsMuted = true;

                slider.SetVolumeSilently(35);
                Assert.AreEqual(0, slider.DisplayedValue, "still muted: slider stays at 0");
                Assert.AreEqual(35, slider.Volume);

                slider.IsMuted = false;
                Assert.AreEqual(35, slider.DisplayedValue, "unmute restores the current volume position");
            });
        }
    }
}
