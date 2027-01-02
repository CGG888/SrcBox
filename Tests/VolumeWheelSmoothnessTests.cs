using System;
using System.Windows;
using System.Windows.Input;
using LibmpvIptvClient.Controls;
using LibmpvIptvClient.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Wheel volume must feel immediate and smooth: a standard notch moves 5 points, high-resolution
    /// deltas move proportionally, the slider follows the wheel without waiting for an easing animation,
    /// and scrolling while muted unmutes and applies the same step.
    /// </summary>
    [TestClass]
    public class VolumeWheelSmoothnessTests
    {
        [TestMethod]
        public void WheelMath_ScalesWithDelta_AndClampsToRange()
        {
            Assert.AreEqual(5.0, VolumeWheelMath.StepForDelta(120), 1e-9);
            Assert.AreEqual(-5.0, VolumeWheelMath.StepForDelta(-120), 1e-9);
            Assert.AreEqual(10.0, VolumeWheelMath.StepForDelta(240), 1e-9);
            Assert.AreEqual(2.5, VolumeWheelMath.StepForDelta(60), 1e-9);
            Assert.AreEqual(1.25, VolumeWheelMath.StepForDelta(30), 1e-9);
            Assert.AreEqual(0.0, VolumeWheelMath.StepForDelta(0), 1e-9);

            Assert.AreEqual(55.0, VolumeWheelMath.Next(50, 120), 1e-9);
            Assert.AreEqual(45.0, VolumeWheelMath.Next(50, -120), 1e-9);
            Assert.AreEqual(52.5, VolumeWheelMath.Next(50, 60), 1e-9);
            Assert.AreEqual(100.0, VolumeWheelMath.Next(99, 120), 1e-9);
            Assert.AreEqual(0.0, VolumeWheelMath.Next(1, -120), 1e-9);
            Assert.AreEqual(50.0, VolumeWheelMath.Next(50, 0), 1e-9);
        }

        private static void Wheel(UIElement target, int delta)
        {
            target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
            });
        }

        [TestMethod]
        public void VolumeSlider_Wheel_MovesImmediately_AndScalesWithDelta()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                var slider = new VolumeSlider { Volume = 50 };
                double? reported = null;
                var events = 0;
                slider.VolumeChanged += (_, e) => { events++; reported = e.NewValue; };
                var surface = slider.Content as UIElement;
                Assert.IsNotNull(surface, "the slider exposes its wheel surface");

                Wheel(surface!, 120);

                Assert.AreEqual(55.0, slider.Volume, 1e-6, "one standard notch moves 5 points");
                Assert.AreEqual(55.0, slider.DisplayedValue, 1e-6, "the thumb follows the wheel immediately (no easing lag)");
                Assert.AreEqual(55.0, reported!.Value, 1e-6);
                Assert.AreEqual(1, events);

                Wheel(surface!, 60);
                Assert.AreEqual(57.5, slider.Volume, 1e-6, "a half notch (precision wheel/touchpad) moves 2.5 points");
                Assert.AreEqual(57.5, slider.DisplayedValue, 1e-6);

                Wheel(surface!, -120);
                Assert.AreEqual(52.5, slider.Volume, 1e-6);
                Assert.AreEqual(52.5, slider.DisplayedValue, 1e-6);

                Wheel(surface!, 0);
                Assert.AreEqual(52.5, slider.Volume, 1e-6, "a zero delta changes nothing");

                Wheel(surface!, 12000);
                Assert.AreEqual(100.0, slider.Volume, 1e-6, "volume clamps at 100");
                Assert.AreEqual(100.0, slider.DisplayedValue, 1e-6);

                Wheel(surface!, -12000);
                Assert.AreEqual(0.0, slider.Volume, 1e-6, "volume clamps at 0");
                Assert.AreEqual(0.0, slider.DisplayedValue, 1e-6);
            });
        }

        [TestMethod]
        public void VolumeSlider_WheelWhileMuted_UnmutesAndAppliesStepImmediately()
        {
            WpfTestHost.Invoke(() =>
            {
                WpfTestHost.EnsureAppResources();
                var slider = new VolumeSlider { Volume = 60, IsMuted = true };
                Assert.AreEqual(0, slider.DisplayedValue, "muted slider rests at 0");

                var muteChanges = 0;
                slider.MuteChanged += (_, __) => muteChanges++;
                Wheel((UIElement)slider.Content, 120);

                Assert.IsFalse(slider.IsMuted, "scrolling while muted unmutes");
                Assert.AreEqual(1, muteChanges);
                Assert.AreEqual(65.0, slider.Volume, 1e-6);
                Assert.AreEqual(65.0, slider.DisplayedValue, 1e-6, "the thumb reaches the new volume immediately, not after a 150 ms slide");
            });
        }
    }
}
