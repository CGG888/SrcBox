using System;
using System.IO;
using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests;

[TestClass]
public class BrowseSettingsTests
{
    [TestMethod]
    public void Defaults_EnableRotationSound_AndKeepModeSpecificAudioIndependent()
    {
        var settings = new PlaybackSettings();
        Assert.IsTrue(settings.BrowseRotationAudio);
        Assert.AreEqual(50, settings.BrowseRotationVolume);
        Assert.IsFalse(settings.BrowseLiveWallHoverAudio);
        Assert.AreEqual(50, settings.BrowseLiveWallHoverVolume);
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
            BrowseRotationAudio = false,
            BrowseRotationVolume = 23,
            BrowseLiveWallHoverAudio = true,
            BrowseLiveWallHoverVolume = 67,
            BrowsePlayback = BrowsePlaybackMode.LiveWall,
            BrowseDwellSeconds = 12,
            BrowseScopeGroup = "  News  "
        });

        Assert.IsFalse(form.BrowseRotationAudio);
        Assert.AreEqual(23, form.BrowseRotationVolume);
        Assert.IsTrue(form.BrowseLiveWallHoverAudio);
        Assert.AreEqual(67, form.BrowseLiveWallHoverVolume);
        Assert.AreEqual(BrowsePlaybackMode.LiveWall, form.BrowsePlayback);
        Assert.AreEqual("12", form.BrowseDwellSeconds);
        Assert.AreEqual("News", form.BrowseScopeGroup);

        var copy = new PlaybackSettings();
        viewModel.UpdateSettings(copy, form);
        Assert.IsFalse(copy.BrowseRotationAudio);
        Assert.AreEqual(23, copy.BrowseRotationVolume);
        Assert.IsTrue(copy.BrowseLiveWallHoverAudio);
        Assert.AreEqual(67, copy.BrowseLiveWallHoverVolume);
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

        var clamped = viewModel.BuildFormState(new PlaybackSettings
        {
            BrowseRotationVolume = -20,
            BrowseLiveWallHoverVolume = 250
        });
        Assert.AreEqual(0, clamped.BrowseRotationVolume);
        Assert.AreEqual(100, clamped.BrowseLiveWallHoverVolume);

        viewModel.UpdateSettings(settings, clamped with { BrowseRotationVolume = 400, BrowseLiveWallHoverVolume = -5 });
        Assert.AreEqual(100, settings.BrowseRotationVolume);
        Assert.AreEqual(0, settings.BrowseLiveWallHoverVolume);
        Assert.IsTrue(settings.BrowseRotationAudio, "volume clamping must not change either audio switch");
        Assert.IsFalse(settings.BrowseLiveWallHoverAudio);
    }

    [TestMethod]
    public void LegacySharedAudioKeys_MigrateOnlyIntoMissingModeFields()
    {
        string dir = Path.Combine(Path.GetTempPath(), "srcbox-browse-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, PlaybackSettings.FileName);
            File.WriteAllText(path, """
            {
              "BrowsePreviewAudio": true,
              "BrowseAudioVolume": 37
            }
            """);

            var migrated = PlaybackSettings.LoadFrom(path);
            Assert.IsTrue(migrated.BrowseLiveWallHoverAudio);
            Assert.AreEqual(37, migrated.BrowseLiveWallHoverVolume);
            Assert.AreEqual(37, migrated.BrowseRotationVolume);
            Assert.IsTrue(migrated.BrowseRotationAudio, "existing users get the new enabled-by-default rotation sound");

            File.WriteAllText(path, """
            {
              "BrowsePreviewAudio": false,
              "BrowseAudioVolume": 80,
              "BrowseRotationAudio": false,
              "BrowseRotationVolume": 12,
              "BrowseLiveWallHoverAudio": true,
              "BrowseLiveWallHoverVolume": 34
            }
            """);

            var explicitValues = PlaybackSettings.LoadFrom(path);
            Assert.IsFalse(explicitValues.BrowseRotationAudio);
            Assert.AreEqual(12, explicitValues.BrowseRotationVolume);
            Assert.IsTrue(explicitValues.BrowseLiveWallHoverAudio);
            Assert.AreEqual(34, explicitValues.BrowseLiveWallHoverVolume);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
