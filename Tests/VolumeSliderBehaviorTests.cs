using System.Windows;
using System.Windows.Controls.Primitives;
using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Controls.Components;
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

        [TestMethod]
        public void MuteButtonClick_TogglesMuteAndRaisesMuteChanged()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                var bar = new StandardSeekBar();
                bool? reported = null;
                bar.MuteChanged += m => reported = m;

                bar.MuteButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.IsTrue(bar.IsMuted, "clicking the speaker icon mutes");
                Assert.IsTrue(reported == true, "MuteChanged reports the new muted state");

                bar.MuteButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.IsFalse(bar.IsMuted, "clicking again unmutes");
                Assert.IsTrue(reported == false);
            });
        }

        [TestMethod]
        public void TimeshiftTimeline_MuteButtonClick_TogglesOncePerClick()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                var timeline = new TimeshiftTimeline();
                var changes = 0;
                bool? reported = null;
                timeline.MuteChanged += m => { changes++; reported = m; };

                timeline.MuteButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.IsTrue(timeline.IsMuted, "one click mutes; the click handler must not be subscribed twice");
                Assert.AreEqual(1, changes, "one click raises MuteChanged exactly once");
                Assert.AreEqual(true, reported);

                timeline.MuteButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.IsFalse(timeline.IsMuted, "second click unmutes");
                Assert.AreEqual(2, changes);
                Assert.AreEqual(false, reported);
            });
        }
    }
}
