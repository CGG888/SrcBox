using System.Globalization;
using LibmpvIptvClient;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings;

public sealed record SettingsPlaybackFormState(
    string Decoder,
    string CacheSecs,
    string MaxBytes,
    string MaxBackBytes,
    string FccPrefetch,
    string SourceTimeout,
    bool EnableProtocolAdaptive,
    bool HlsStartAtLiveEdge,
    string HlsReadahead,
    string Alang,
    string Slang,
    string MpvNetworkTimeout,
    bool RememberPlaylistSource,
    bool RememberChannel,
    bool RememberChannelSource,
    SeekBarStyle SeekBar,
    ChannelSwitchClickMode ChannelSwitchClick,
    OverlayDisplayMode OverlayDisplay,
    string OverlayHideSeconds,
    bool BrowseRotationAudio = true,
    int BrowseRotationVolume = 50,
    bool BrowseLiveWallHoverAudio = false,
    int BrowseLiveWallHoverVolume = 50,
    BrowsePlaybackMode BrowsePlayback = BrowsePlaybackMode.Thumbnails,
    string BrowseDwellSeconds = "3",
    string BrowseScopeGroup = "",
    PlaybackOptimizationSettings? Optimizations = null,
    string LiveReconnectWait = "30",
    string MultiScreenDecoder = MultiScreenDecodeOptions.Auto);

public sealed class SettingsPlaybackViewModel : ViewModelBase
{
    public SettingsPlaybackFormState BuildFormState(PlaybackSettings settings)
    {
        return new SettingsPlaybackFormState(
            settings.Decoder,
            settings.CacheSecs.ToString(CultureInfo.InvariantCulture),
            settings.DemuxerMaxBytesMiB.ToString(CultureInfo.InvariantCulture),
            settings.DemuxerMaxBackBytesMiB.ToString(CultureInfo.InvariantCulture),
            settings.FccPrefetchCount.ToString(CultureInfo.InvariantCulture),
            settings.SourceTimeoutSec.ToString(CultureInfo.InvariantCulture),
            settings.EnableProtocolAdaptive,
            settings.HlsStartAtLiveEdge,
            settings.HlsReadaheadSecs.ToString(CultureInfo.InvariantCulture),
            settings.Alang ?? string.Empty,
            settings.Slang ?? string.Empty,
            settings.MpvNetworkTimeoutSec.ToString(CultureInfo.InvariantCulture),
            settings.AutoLoadLastSource,
            settings.RememberChannelPerPlaylist,
            settings.RememberChannelSource,
            settings.SeekBar,
            settings.ChannelSwitchClick,
            NormalizeOverlayDisplay(settings.OverlayDisplay),
            Math.Clamp(settings.OverlayHideSeconds, 1, 60).ToString(CultureInfo.InvariantCulture),
            settings.BrowseRotationAudio,
            Math.Clamp(settings.BrowseRotationVolume, 0, 100),
            settings.BrowseLiveWallHoverAudio,
            Math.Clamp(settings.BrowseLiveWallHoverVolume, 0, 100),
            settings.BrowsePlayback == BrowsePlaybackMode.LiveWall ? BrowsePlaybackMode.LiveWall : BrowsePlaybackMode.Thumbnails,
            Math.Clamp(settings.BrowseDwellSeconds, 1, 30).ToString(CultureInfo.InvariantCulture),
            (settings.BrowseScopeGroup ?? "").Trim(),
            CloneOptimizations(settings.Optimizations),
            LibmpvIptvClient.Architecture.Application.Player.LiveReconnectController
                .ClampWaitSeconds(settings.LiveReconnectWaitSec).ToString(CultureInfo.InvariantCulture),
            MultiScreenDecodeOptions.Normalize(settings.MultiScreenDecoder)
        );
    }

    static PlaybackOptimizationSettings CloneOptimizations(PlaybackOptimizationSettings? source)
    {
        var clone = new PlaybackOptimizationSettings();
        clone.CopyFrom(source);
        return clone;
    }

    public void UpdateSettings(PlaybackSettings settings, SettingsPlaybackFormState form)
    {
        settings.Decoder = form.Decoder;
        settings.MultiScreenDecoder = MultiScreenDecodeOptions.Normalize(form.MultiScreenDecoder);
        
        if (double.TryParse(form.CacheSecs, NumberStyles.Any, CultureInfo.InvariantCulture, out var cache)) 
            settings.CacheSecs = Math.Max(0, cache);
        
        if (int.TryParse(form.MaxBytes, NumberStyles.Any, CultureInfo.InvariantCulture, out var maxb)) 
            settings.DemuxerMaxBytesMiB = Math.Max(1, maxb);
        
        if (int.TryParse(form.MaxBackBytes, NumberStyles.Any, CultureInfo.InvariantCulture, out var backb)) 
            settings.DemuxerMaxBackBytesMiB = Math.Max(0, backb);
        
        if (int.TryParse(form.FccPrefetch, NumberStyles.Any, CultureInfo.InvariantCulture, out var pf)) 
            settings.FccPrefetchCount = Math.Max(0, Math.Min(3, pf));
        
        if (int.TryParse(form.SourceTimeout, NumberStyles.Any, CultureInfo.InvariantCulture, out var st)) 
            settings.SourceTimeoutSec = Math.Max(1, st);
            
        settings.EnableProtocolAdaptive = form.EnableProtocolAdaptive;
        settings.HlsStartAtLiveEdge = form.HlsStartAtLiveEdge;
        
        if (double.TryParse(form.HlsReadahead, NumberStyles.Any, CultureInfo.InvariantCulture, out var ra)) 
            settings.HlsReadaheadSecs = Math.Max(0, ra);
            
        settings.Alang = (form.Alang ?? string.Empty).Trim();
        settings.Slang = (form.Slang ?? string.Empty).Trim();
        
        if (int.TryParse(form.MpvNetworkTimeout, NumberStyles.Any, CultureInfo.InvariantCulture, out var nt)) 
            settings.MpvNetworkTimeoutSec = Math.Max(0, nt);

        settings.LiveReconnectWaitSec = LibmpvIptvClient.Architecture.Application.Player.LiveReconnectController.ClampWaitSeconds(
            int.TryParse(form.LiveReconnectWait, NumberStyles.Integer, CultureInfo.InvariantCulture, out var reconnectWait)
                ? reconnectWait
                : settings.LiveReconnectWaitSec);

        settings.AutoLoadLastSource = form.RememberPlaylistSource;
        settings.RememberChannelPerPlaylist = form.RememberChannel;
        settings.RememberChannelSource = form.RememberChannelSource;

        // An unknown value can only arrive from a hand-edited settings file; fall back to the default timeline.
        settings.SeekBar = form.SeekBar == SeekBarStyle.Standard ? SeekBarStyle.Standard : SeekBarStyle.EpgTimeline;

        // Same protection for the click gesture: anything but a known single click keeps double click.
        settings.ChannelSwitchClick = form.ChannelSwitchClick == ChannelSwitchClickMode.SingleClick
            ? ChannelSwitchClickMode.SingleClick
            : ChannelSwitchClickMode.DoubleClick;

        settings.OverlayDisplay = NormalizeOverlayDisplay(form.OverlayDisplay);
        if (int.TryParse(form.OverlayHideSeconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var overlayHideSeconds))
            settings.OverlayHideSeconds = Math.Clamp(overlayHideSeconds, 1, 60);

        settings.BrowseRotationAudio = form.BrowseRotationAudio;
        settings.BrowseRotationVolume = Math.Clamp(form.BrowseRotationVolume, 0, 100);
        settings.BrowseLiveWallHoverAudio = form.BrowseLiveWallHoverAudio;
        settings.BrowseLiveWallHoverVolume = Math.Clamp(form.BrowseLiveWallHoverVolume, 0, 100);
        settings.BrowsePlayback = form.BrowsePlayback == BrowsePlaybackMode.LiveWall
            ? BrowsePlaybackMode.LiveWall
            : BrowsePlaybackMode.Thumbnails;
        if (int.TryParse(form.BrowseDwellSeconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var browseDwell))
            settings.BrowseDwellSeconds = Math.Clamp(browseDwell, 1, 30);
        settings.BrowseScopeGroup = (form.BrowseScopeGroup ?? "").Trim();
        settings.Optimizations ??= new PlaybackOptimizationSettings();
        if (form.Optimizations != null) settings.Optimizations.CopyFrom(form.Optimizations);
    }

    static OverlayDisplayMode NormalizeOverlayDisplay(OverlayDisplayMode mode)
    {
        return mode == OverlayDisplayMode.AlwaysShow || mode == OverlayDisplayMode.AlwaysHide
            ? mode
            : OverlayDisplayMode.Timed;
    }
}
