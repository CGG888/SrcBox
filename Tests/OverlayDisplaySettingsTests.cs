using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Covers the video-top info overlay visibility setting: timed auto-hide by default, three
    /// persisted modes, and clamping of the hide delay to the supported 1-60 seconds range.
    /// </summary>
    [TestClass]
    public class OverlayDisplaySettingsTests
    {
        [TestMethod]
        public void OverlayDefaultsToTimedTwoSeconds()
        {
            var settings = new PlaybackSettings();

            Assert.AreEqual(OverlayDisplayMode.Timed, settings.OverlayDisplay);
            Assert.AreEqual(2, settings.OverlayHideSeconds);
        }

        [TestMethod]
        public void OverlayDisplayAndDelaySurviveTheSettingsRoundTrip()
        {
            var viewModel = new SettingsPlaybackViewModel();
            var source = new PlaybackSettings
            {
                OverlayDisplay = OverlayDisplayMode.AlwaysHide,
                OverlayHideSeconds = 12
            };

            var form = viewModel.BuildFormState(source);
            Assert.AreEqual(OverlayDisplayMode.AlwaysHide, form.OverlayDisplay);
            Assert.AreEqual("12", form.OverlayHideSeconds);

            var copy = new PlaybackSettings();
            viewModel.UpdateSettings(copy, form);
            Assert.AreEqual(OverlayDisplayMode.AlwaysHide, copy.OverlayDisplay);
            Assert.AreEqual(12, copy.OverlayHideSeconds);
        }

        [TestMethod]
        public void OverlayDisplayFallsBackToTimedOnUnknownMode()
        {
            var viewModel = new SettingsPlaybackViewModel();
            var form = viewModel.BuildFormState(new PlaybackSettings()) with
            {
                OverlayDisplay = (OverlayDisplayMode) 9
            };

            var settings = new PlaybackSettings();
            viewModel.UpdateSettings(settings, form);

            Assert.AreEqual(OverlayDisplayMode.Timed, settings.OverlayDisplay);
        }

        [TestMethod]
        public void OverlayHideSecondsIsClampedToValidRange()
        {
            var viewModel = new SettingsPlaybackViewModel();

            var low = viewModel.BuildFormState(new PlaybackSettings { OverlayHideSeconds = 0 });
            Assert.AreEqual("1", low.OverlayHideSeconds);

            var high = viewModel.BuildFormState(new PlaybackSettings { OverlayHideSeconds = 999 });
            Assert.AreEqual("60", high.OverlayHideSeconds);

            var settings = new PlaybackSettings();
            viewModel.UpdateSettings(settings, low with { OverlayHideSeconds = "120" });
            Assert.AreEqual(60, settings.OverlayHideSeconds);
        }

        [TestMethod]
        public void OverlayDisplayNamesMatchTheSettingsComboTags()
        {
            Assert.AreEqual("Timed", OverlayDisplayMode.Timed.ToString());
            Assert.AreEqual("AlwaysShow", OverlayDisplayMode.AlwaysShow.ToString());
            Assert.AreEqual("AlwaysHide", OverlayDisplayMode.AlwaysHide.ToString());
        }
    }
}
