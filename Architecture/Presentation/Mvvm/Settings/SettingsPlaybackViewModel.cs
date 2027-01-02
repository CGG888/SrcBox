using System.Globalization;
using LibmpvIptvClient;
using LibmpvIptvClient.Diagnostics;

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
        var state = new SettingsPlaybackFormState(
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
        Logger.Debug($"[Settings] 播放设置表单已加载: section=playback decoder={settings.Decoder} multi_screen_decoder={state.MultiScreenDecoder} cache_secs={state.CacheSecs} max_mib={state.MaxBytes} back_mib={state.MaxBackBytes} fcc={state.FccPrefetch} source_timeout={state.SourceTimeout} hls_live_edge={state.HlsStartAtLiveEdge} seekbar={state.SeekBar} click={state.ChannelSwitchClick} overlay={state.OverlayDisplay} browse_mode={state.BrowsePlayback}");
        return state;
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
        else
            Logger.Warn($"[Settings] 忽略无效缓存时长: section=playback field=cache_secs value={form.CacheSecs} outcome=keep_previous");
        
        if (int.TryParse(form.MaxBytes, NumberStyles.Any, CultureInfo.InvariantCulture, out var maxb)) 
            settings.DemuxerMaxBytesMiB = Math.Max(1, maxb);
        else
            Logger.Warn($"[Settings] 忽略无效最大缓冲: section=playback field=demuxer_max_mib value={form.MaxBytes} outcome=keep_previous");
        
        if (int.TryParse(form.MaxBackBytes, NumberStyles.Any, CultureInfo.InvariantCulture, out var backb)) 
            settings.DemuxerMaxBackBytesMiB = Math.Max(0, backb);
        else
            Logger.Warn($"[Settings] 忽略无效回看缓冲: section=playback field=demuxer_max_back_mib value={form.MaxBackBytes} outcome=keep_previous");
        
        if (int.TryParse(form.FccPrefetch, NumberStyles.Any, CultureInfo.InvariantCulture, out var pf)) 
            settings.FccPrefetchCount = Math.Max(0, Math.Min(3, pf));
        else
            Logger.Warn($"[Settings] 忽略无效 FCC 预取数: section=playback field=fcc_prefetch value={form.FccPrefetch} outcome=keep_previous");
        
        if (int.TryParse(form.SourceTimeout, NumberStyles.Any, CultureInfo.InvariantCulture, out var st)) 
            settings.SourceTimeoutSec = Math.Max(1, st);
        else
            Logger.Warn($"[Settings] 忽略无效源超时: section=playback field=source_timeout value={form.SourceTimeout} outcome=keep_previous");
            
        settings.EnableProtocolAdaptive = form.EnableProtocolAdaptive;
        settings.HlsStartAtLiveEdge = form.HlsStartAtLiveEdge;
        
        if (double.TryParse(form.HlsReadahead, NumberStyles.Any, CultureInfo.InvariantCulture, out var ra)) 
            settings.HlsReadaheadSecs = Math.Max(0, ra);
        else
            Logger.Warn($"[Settings] 忽略无效 HLS 预读: section=playback field=hls_readahead value={form.HlsReadahead} outcome=keep_previous");
            
        settings.Alang = (form.Alang ?? string.Empty).Trim();
        settings.Slang = (form.Slang ?? string.Empty).Trim();
        
        if (int.TryParse(form.MpvNetworkTimeout, NumberStyles.Any, CultureInfo.InvariantCulture, out var nt)) 
            settings.MpvNetworkTimeoutSec = Math.Max(0, nt);
        else
            Logger.Warn($"[Settings] 忽略无效 mpv 网络超时: section=playback field=mpv_network_timeout value={form.MpvNetworkTimeout} outcome=keep_previous");

        if (!int.TryParse(form.LiveReconnectWait, NumberStyles.Integer, CultureInfo.InvariantCulture, out var reconnectWait))
        {
            Logger.Warn($"[Settings] 忽略无效直播重连等待: section=playback field=live_reconnect_wait value={form.LiveReconnectWait} outcome=keep_previous");
            reconnectWait = settings.LiveReconnectWaitSec;
        }
        settings.LiveReconnectWaitSec = LibmpvIptvClient.Architecture.Application.Player.LiveReconnectController.ClampWaitSeconds(reconnectWait);

        settings.AutoLoadLastSource = form.RememberPlaylistSource;
        settings.RememberChannelPerPlaylist = form.RememberChannel;
        settings.RememberChannelSource = form.RememberChannelSource;

        // An unknown value can only arrive from a hand-edited settings file; fall back to the default timeline.
        if (form.SeekBar != SeekBarStyle.Standard && form.SeekBar != SeekBarStyle.EpgTimeline)
            Logger.Warn($"[Settings] 未知进度条样式，回退为节目单时间轴: section=playback value={form.SeekBar} fallback=EpgTimeline");
        settings.SeekBar = form.SeekBar == SeekBarStyle.Standard ? SeekBarStyle.Standard : SeekBarStyle.EpgTimeline;

        // Same protection for the click gesture: anything but a known single click keeps double click.
        if (form.ChannelSwitchClick != ChannelSwitchClickMode.SingleClick && form.ChannelSwitchClick != ChannelSwitchClickMode.DoubleClick)
            Logger.Warn($"[Settings] 未知切台点击方式，回退为双击: section=playback value={form.ChannelSwitchClick} fallback=DoubleClick");
        settings.ChannelSwitchClick = form.ChannelSwitchClick == ChannelSwitchClickMode.SingleClick
            ? ChannelSwitchClickMode.SingleClick
            : ChannelSwitchClickMode.DoubleClick;

        settings.OverlayDisplay = NormalizeOverlayDisplay(form.OverlayDisplay);
        if (int.TryParse(form.OverlayHideSeconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var overlayHideSeconds))
            settings.OverlayHideSeconds = Math.Clamp(overlayHideSeconds, 1, 60);
        else
            Logger.Warn($"[Settings] 忽略无效悬浮层隐藏秒数: section=playback field=overlay_hide_seconds value={form.OverlayHideSeconds} outcome=keep_previous");

        settings.BrowseRotationAudio = form.BrowseRotationAudio;
        settings.BrowseRotationVolume = Math.Clamp(form.BrowseRotationVolume, 0, 100);
        settings.BrowseLiveWallHoverAudio = form.BrowseLiveWallHoverAudio;
        settings.BrowseLiveWallHoverVolume = Math.Clamp(form.BrowseLiveWallHoverVolume, 0, 100);
        if (form.BrowsePlayback != BrowsePlaybackMode.LiveWall && form.BrowsePlayback != BrowsePlaybackMode.Thumbnails)
            Logger.Warn($"[Settings] 未知浏览播放模式，回退为缩略图: section=playback value={form.BrowsePlayback} fallback=Thumbnails");
        settings.BrowsePlayback = form.BrowsePlayback == BrowsePlaybackMode.LiveWall
            ? BrowsePlaybackMode.LiveWall
            : BrowsePlaybackMode.Thumbnails;
        if (int.TryParse(form.BrowseDwellSeconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var browseDwell))
            settings.BrowseDwellSeconds = Math.Clamp(browseDwell, 1, 30);
        else
            Logger.Warn($"[Settings] 忽略无效浏览停留秒数: section=playback field=browse_dwell_seconds value={form.BrowseDwellSeconds} outcome=keep_previous");
        settings.BrowseScopeGroup = (form.BrowseScopeGroup ?? "").Trim();
        settings.Optimizations ??= new PlaybackOptimizationSettings();
        if (form.Optimizations != null) settings.Optimizations.CopyFrom(form.Optimizations);
        Logger.Info($"[Settings] 播放设置已写入: section=playback decoder={settings.Decoder} cache_secs={settings.CacheSecs} max_mib={settings.DemuxerMaxBytesMiB} back_mib={settings.DemuxerMaxBackBytesMiB} fcc={settings.FccPrefetchCount} source_timeout={settings.SourceTimeoutSec} adaptive={settings.EnableProtocolAdaptive} hls_live_edge={settings.HlsStartAtLiveEdge} hls_readahead={settings.HlsReadaheadSecs} alang={settings.Alang} slang={settings.Slang} mpv_timeout={settings.MpvNetworkTimeoutSec} live_reconnect_wait={settings.LiveReconnectWaitSec} seekbar={settings.SeekBar} click={settings.ChannelSwitchClick} overlay={settings.OverlayDisplay} overlay_hide={settings.OverlayHideSeconds} browse_mode={settings.BrowsePlayback} remember_source={settings.AutoLoadLastSource} remember_channel={settings.RememberChannelPerPlaylist} remember_channel_source={settings.RememberChannelSource} outcome=ok");
    }

    static OverlayDisplayMode NormalizeOverlayDisplay(OverlayDisplayMode mode)
    {
        if (mode == OverlayDisplayMode.AlwaysShow || mode == OverlayDisplayMode.AlwaysHide || mode == OverlayDisplayMode.Timed)
            return mode;
        Logger.Warn($"[Settings] 未知悬浮层显示模式，回退为定时隐藏: section=playback value={mode} fallback=Timed");
        return OverlayDisplayMode.Timed;
    }
}
