using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests;

[TestClass]
public class BrowseSettingsTests
{
    [TestMethod]
    public void Defaults_AreSilentThumbnailRotation_FromFirstChannel()
    {
        var settings = new PlaybackSettings();
        Assert.IsFalse(settings.BrowsePreviewAudio);
        Assert.AreEqual(BrowsePlaybackMode.Thumbnails, settings.BrowsePlayback);
        Assert.AreEqual(3, settings.BrowseDwellSeconds);
        Assert.AreEqual("", settings.BrowseScopeGroup);
    }

    [TestMethod]
    public void Form_RoundTripsLiveWallAudioDwellAndScope()
    {
        var viewModel = new SettingsPlaybackViewModel();
        var form = viewModel.BuildFormState(new PlaybackSettings
        {
            BrowsePreviewAudio = true,
            BrowsePlayback = BrowsePlaybackMode.LiveWall,
            BrowseDwellSeconds = 12,
            BrowseScopeGroup = "  News  "
        });

        Assert.IsTrue(form.BrowsePreviewAudio);
        Assert.AreEqual(BrowsePlaybackMode.LiveWall, form.BrowsePlayback);
        Assert.AreEqual("12", form.BrowseDwellSeconds);
        Assert.AreEqual("News", form.BrowseScopeGroup);

        var copy = new PlaybackSettings();
        viewModel.UpdateSettings(copy, form);
        Assert.IsTrue(copy.BrowsePreviewAudio);
        Assert.AreEqual(BrowsePlaybackMode.LiveWall, copy.BrowsePlayback);
        Assert.AreEqual(12, copy.BrowseDwellSeconds);
        Assert.AreEqual("News", copy.BrowseScopeGroup);
    }

    [TestMethod]
    public void Dwell_IsClamped_AndUnknownModeFallsBackToThumbnails()
    {
        var viewModel = new SettingsPlaybackViewModel();
        var low = viewModel.BuildFormState(new PlaybackSettings { BrowseDwellSeconds = 0, BrowsePlayback = (BrowsePlaybackMode)99 });
        Assert.AreEqual("1", low.BrowseDwellSeconds);
        Assert.AreEqual(BrowsePlaybackMode.Thumbnails, low.BrowsePlayback);

        var high = viewModel.BuildFormState(new PlaybackSettings { BrowseDwellSeconds = 600 });
        Assert.AreEqual("30", high.BrowseDwellSeconds);
        var settings = new PlaybackSettings();
        viewModel.UpdateSettings(settings, high with { BrowseDwellSeconds = "999", BrowsePlayback = (BrowsePlaybackMode)99 });
        Assert.AreEqual(30, settings.BrowseDwellSeconds);
        Assert.AreEqual(BrowsePlaybackMode.Thumbnails, settings.BrowsePlayback);
    }
}
