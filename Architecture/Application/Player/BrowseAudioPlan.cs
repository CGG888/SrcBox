namespace LibmpvIptvClient.Architecture.Application.Player
{
    /// <summary>
    /// Immutable audio policy for one browse session. Preferences from different modes are never
    /// mixed: thumbnails can only enable rotation sound and live wall can only enable hover sound.
    /// </summary>
    public readonly record struct BrowseAudioPlan(
        bool RotationAudible,
        int RotationVolume,
        bool HoverAudible,
        int HoverVolume)
    {
        public static BrowseAudioPlan For(PlaybackSettings settings, BrowsePlaybackMode mode)
        {
            if (mode == BrowsePlaybackMode.LiveWall)
            {
                var hoverVolume = System.Math.Clamp(settings.BrowseLiveWallHoverVolume, 0, 100);
                var liveWallPlan = new BrowseAudioPlan(
                    RotationAudible: false,
                    RotationVolume: 0,
                    HoverAudible: settings.BrowseLiveWallHoverAudio && hoverVolume > 0,
                    HoverVolume: hoverVolume);
                Diagnostics.Logger.Debug($"[Browse] 音频策略 mode=LiveWall rotationAudible={liveWallPlan.RotationAudible} hoverAudible={liveWallPlan.HoverAudible} hoverVolume={liveWallPlan.HoverVolume}");
                return liveWallPlan;
            }

            var rotationVolume = System.Math.Clamp(settings.BrowseRotationVolume, 0, 100);
            var rotationPlan = new BrowseAudioPlan(
                RotationAudible: settings.BrowseRotationAudio && rotationVolume > 0,
                RotationVolume: rotationVolume,
                HoverAudible: false,
                HoverVolume: 0);
            Diagnostics.Logger.Debug($"[Browse] 音频策略 mode=Thumbnails rotationAudible={rotationPlan.RotationAudible} rotationVolume={rotationPlan.RotationVolume} hoverAudible={rotationPlan.HoverAudible}");
            return rotationPlan;
        }
    }
}
