using System;
using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using LibmpvIptvClient.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    /// <summary>
    /// Covers the "channel switch click" playback setting: it keeps double click by default (so an upgrade
    /// changes nothing), survives the settings dialog round trip, falls back safely on a hand edited file,
    /// and tells the click handler which click count switches a row.
    /// </summary>
    [TestClass]
    public class ChannelSwitchClickTests
    {
        static Channel BuildChannel() => new Channel { Name = "CCTV-1", TvgId = "cctv1" };

        [TestMethod]
        public void ChannelSwitchClickDefaultsToDoubleClick()
        {
            Assert.AreEqual(ChannelSwitchClickMode.DoubleClick, new PlaybackSettings().ChannelSwitchClick);
        }

        [TestMethod]
        public void ChannelSwitchClickSurvivesTheSettingsRoundTrip()
        {
            var viewModel = new SettingsPlaybackViewModel();

            var form = viewModel.BuildFormState(new PlaybackSettings { ChannelSwitchClick = ChannelSwitchClickMode.SingleClick });
            Assert.AreEqual(ChannelSwitchClickMode.SingleClick, form.ChannelSwitchClick);

            var copy = new PlaybackSettings();
            viewModel.UpdateSettings(copy, form);
            Assert.AreEqual(ChannelSwitchClickMode.SingleClick, copy.ChannelSwitchClick);

            var broken = form with { ChannelSwitchClick = (ChannelSwitchClickMode) 7 };
            var fallback = new PlaybackSettings();
            viewModel.UpdateSettings(fallback, broken);
            Assert.AreEqual(ChannelSwitchClickMode.DoubleClick, fallback.ChannelSwitchClick,
                "a hand edited settings file must not be able to poison the click gesture");
        }

        [TestMethod]
        public void DoubleClickModeOnlySwitchesOnTheSecondClick()
        {
            var actions = new MainWindowChannelInteractionActionsViewModel();
            var channel = BuildChannel();

            Assert.IsNull(actions.ResolveClickChannel(1, channel, ChannelSwitchClickMode.DoubleClick));
            Assert.AreSame(channel, actions.ResolveClickChannel(2, channel, ChannelSwitchClickMode.DoubleClick));
        }

        [TestMethod]
        public void SingleClickModeSwitchesOnTheFirstClick()
        {
            var actions = new MainWindowChannelInteractionActionsViewModel();
            var channel = BuildChannel();

            Assert.AreSame(channel, actions.ResolveClickChannel(1, channel, ChannelSwitchClickMode.SingleClick));
            Assert.IsNull(actions.ResolveClickChannel(2, channel, ChannelSwitchClickMode.SingleClick),
                "the channel already switched on the first click, the second one must not reload it");
        }

        [TestMethod]
        public void ClicksWithoutAChannelRowAreIgnored()
        {
            var actions = new MainWindowChannelInteractionActionsViewModel();

            Assert.IsNull(actions.ResolveClickChannel(1, null, ChannelSwitchClickMode.SingleClick));
            Assert.IsNull(actions.ResolveClickChannel(2, null, ChannelSwitchClickMode.DoubleClick));
        }

        [TestMethod]
        public void ChannelSwitchClickNamesMatchTheSettingsComboTags()
        {
            Assert.AreEqual("DoubleClick", ChannelSwitchClickMode.DoubleClick.ToString());
            Assert.AreEqual("SingleClick", ChannelSwitchClickMode.SingleClick.ToString());
        }
    }
}
