using LibmpvIptvClient;
using LibmpvIptvClient.Architecture.Application.Player;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests;

[TestClass]
public class BrowseAudioPlanTests
{
    [TestMethod]
    public void Thumbnails_UseOnlyRotationSettings_AndNeverHoverSound()
    {
        var settings = new PlaybackSettings
        {
            BrowseRotationAudio = true,
            BrowseRotationVolume = 41,
            BrowseLiveWallHoverAudio = true,
            BrowseLiveWallHoverVolume = 93
        };

        var plan = BrowseAudioPlan.For(settings, BrowsePlaybackMode.Thumbnails);

        Assert.IsTrue(plan.RotationAudible);
        Assert.AreEqual(41, plan.RotationVolume);
        Assert.IsFalse(plan.HoverAudible, "live-wall hover preferences must not enable hover in rotation mode");
        Assert.AreEqual(0, plan.HoverVolume);
    }

    [TestMethod]
    public void LiveWall_UsesOnlyHoverSettings_AndNeverRotationSound()
    {
        var settings = new PlaybackSettings
        {
            BrowseRotationAudio = true,
            BrowseRotationVolume = 41,
            BrowseLiveWallHoverAudio = true,
            BrowseLiveWallHoverVolume = 93
        };

        var plan = BrowseAudioPlan.For(settings, BrowsePlaybackMode.LiveWall);

        Assert.IsFalse(plan.RotationAudible, "rotation preferences must not make live-wall pictures audible");
        Assert.AreEqual(0, plan.RotationVolume);
        Assert.IsTrue(plan.HoverAudible);
        Assert.AreEqual(93, plan.HoverVolume);
    }

    [TestMethod]
    public void DisabledSwitchOrZeroVolume_ProducesSilentMode()
    {
        var rotationOff = BrowseAudioPlan.For(new PlaybackSettings { BrowseRotationAudio = false, BrowseRotationVolume = 80 }, BrowsePlaybackMode.Thumbnails);
        Assert.IsFalse(rotationOff.RotationAudible);
        Assert.AreEqual(80, rotationOff.RotationVolume);

        var rotationZero = BrowseAudioPlan.For(new PlaybackSettings { BrowseRotationAudio = true, BrowseRotationVolume = 0 }, BrowsePlaybackMode.Thumbnails);
        Assert.IsFalse(rotationZero.RotationAudible, "zero volume must not create an inaudible decoder");

        var hoverOff = BrowseAudioPlan.For(new PlaybackSettings { BrowseLiveWallHoverAudio = false, BrowseLiveWallHoverVolume = 80 }, BrowsePlaybackMode.LiveWall);
        Assert.IsFalse(hoverOff.HoverAudible);
        Assert.IsFalse(hoverOff.RotationAudible);

        var hoverZero = BrowseAudioPlan.For(new PlaybackSettings { BrowseLiveWallHoverAudio = true, BrowseLiveWallHoverVolume = 0 }, BrowsePlaybackMode.LiveWall);
        Assert.IsFalse(hoverZero.HoverAudible, "zero hover volume must not create an audio-only decoder");
    }

    [TestMethod]
    public void Volumes_AreClampedPerMode()
    {
        var quiet = BrowseAudioPlan.For(new PlaybackSettings
        {
            BrowseRotationVolume = -10,
            BrowseLiveWallHoverVolume = 250
        }, BrowsePlaybackMode.Thumbnails);
        Assert.AreEqual(0, quiet.RotationVolume);
        Assert.AreEqual(0, quiet.HoverVolume);

        var loud = BrowseAudioPlan.For(new PlaybackSettings
        {
            BrowseRotationVolume = 250,
            BrowseLiveWallHoverVolume = -10
        }, BrowsePlaybackMode.Thumbnails);
        Assert.AreEqual(100, loud.RotationVolume);
        Assert.IsTrue(loud.RotationAudible);

        var hoverLoud = BrowseAudioPlan.For(new PlaybackSettings { BrowseLiveWallHoverVolume = 250 }, BrowsePlaybackMode.LiveWall);
        Assert.AreEqual(100, hoverLoud.HoverVolume);
    }
}
