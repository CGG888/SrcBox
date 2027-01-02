using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Architecture.Presentation.Mvvm;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Presentation.Mvvm.MainWindow
{
    /// <summary>One label/value row of the Tab media info panel.</summary>
    public sealed record MediaInfoRow(string Label, string Value);

    public class MainWindowMediaInfoViewModel : ViewModelBase
    {
        private readonly MainShellViewModel _shell;
        public ObservableCollection<string> Tags { get; } = new();
        public ObservableCollection<MediaInfoRow> VideoRows { get; } = new();
        public ObservableCollection<MediaInfoRow> AudioRows { get; } = new();
        public ObservableCollection<MediaInfoRow> OtherRows { get; } = new();

        private string _panelTitle = "";
        public string PanelTitle
        {
            get => _panelTitle;
            private set => SetProperty(ref _panelTitle, value);
        }

        private string _panelSubtitle = "";
        public string PanelSubtitle
        {
            get => _panelSubtitle;
            private set => SetProperty(ref _panelSubtitle, value);
        }

        private string _lastHwdecInfo = "";
        private string _infoText = "";
        public string InfoText
        {
            get => _infoText;
            set => SetProperty(ref _infoText, value);
        }

        public MainWindowMediaInfoViewModel(MainShellViewModel shell)
        {
            _shell = shell;
        }

        /// <summary>
        /// Formats mpv bitrate properties: video-params/bitrate is kbit/s, while raw
        /// demuxer/video bitrate properties are bits/s. Invalid values fall back to "-".
        /// </summary>
        internal static string FormatBitrate(double? videoParamsKbit, double? rawBitsPerSecond)
        {
            if (videoParamsKbit.HasValue && videoParamsKbit.Value > 0)
            {
                var kbitMb = videoParamsKbit.Value / 8000.0;
                if (double.IsFinite(kbitMb) && kbitMb > 0)
                    return $"{kbitMb:0.0}MB/s";
            }
            if (rawBitsPerSecond.HasValue && rawBitsPerSecond.Value > 0)
            {
                var bitsMb = rawBitsPerSecond.Value / 8_000_000.0;
                if (double.IsFinite(bitsMb) && bitsMb > 0)
                    return $"{bitsMb:0.0}MB/s";
            }
            return "-";
        }

        public void Update(IPlayerEngine? engine)
        {
            if (engine == null) return;

            try
            {
                var w = (int)(engine.GetPropertyDouble("width") ?? 0);
                var h = (int)(engine.GetPropertyDouble("height") ?? 0);
                var fps = engine.GetPropertyDouble("estimated-vf-fps") ?? engine.GetPropertyDouble("fps");
                var hw = engine.GetPropertyString("hwdec-current");
                var hwdecSetting = engine.GetPropertyString("hwdec");
                var vcodec = engine.GetPropertyString("video-codec");
                var acodec = engine.GetPropertyString("audio-codec");
                
                // Debug logging - only when hwdec info changes
                var currentHwdecInfo = $"hwdec-current={hw}, hwdec setting={hwdecSetting}, w={w}, h={h}";
                if (currentHwdecInfo != _lastHwdecInfo)
                {
                    _lastHwdecInfo = currentHwdecInfo;
                    Logger.Debug($"[Playback] 媒体信息硬件解码信息变更 hwdecCurrent={hw} hwdecSetting={hwdecSetting} width={w} height={h}");
                }
                
                // Bitrate calculation
                var brKbit = engine.GetPropertyDouble("video-params/bitrate");
                double? brRaw = engine.GetPropertyDouble("demuxer-bitrate") ?? engine.GetPropertyDouble("video-bitrate");
                string brStr = FormatBitrate(brKbit, brRaw);

                var newTags = new List<string>();
                var isHw = !string.IsNullOrEmpty(hw) && !string.Equals(hw, "no", StringComparison.OrdinalIgnoreCase);
                if (isHw)
                {
                    newTags.Add("HW:" + hw.ToUpperInvariant());
                }
                else
                {
                    if (!string.IsNullOrEmpty(hwdecSetting) && !string.Equals(hwdecSetting, "no", StringComparison.OrdinalIgnoreCase))
                    {
                        newTags.Add("HW:" + hwdecSetting.ToUpperInvariant());
                    }
                    else
                    {
                        newTags.Add("SW");
                    }
                }

                if (!string.IsNullOrWhiteSpace(vcodec))
                {
                    var up = vcodec.ToUpperInvariant();
                    if (up.Contains("HEVC") || up.Contains("H265")) newTags.Add("HEVC");
                    else if (up.Contains("H264") || up.Contains("AVC")) newTags.Add("H.264");
                    else if (up.Contains("MPEG-1") || up.Contains("MPEG1")) newTags.Add("MPEG-1");
                    else if (up.Contains("MPEG-2") || up.Contains("MPEG2")) newTags.Add("MPEG-2");
                    else if (up.Contains("VP8")) newTags.Add("VP8");
                    else if (up.Contains("VP9")) newTags.Add("VP9");
                    else if (up.Contains("AV1")) newTags.Add("AV1");
                    else if (up.Contains("WMV")) newTags.Add("WMV");
                    else newTags.Add(up);
                }

                if (!string.IsNullOrWhiteSpace(acodec))
                {
                    var up = acodec.ToUpperInvariant();
                    if (up.Contains("E-AC-3") || up.Contains("EAC3")) newTags.Add("EAC3");
                    else if (up.Contains("AC-3") || up.Contains("AC3")) newTags.Add("AC3");
                    else if (up.Contains("MP3") || up.Contains("MPEG AUDIO LAYER 3")) newTags.Add("MP3");
                    else if (up.Contains("MP2") || up.Contains("MPEG AUDIO LAYER 2") || up.Contains("MPEG LAYER II")) newTags.Add("MP2");
                    else if (up.Contains("AAC")) newTags.Add("AAC");
                    else if (up.Contains("WMA")) newTags.Add("WMA");
                    else if (up.Contains("FLAC")) newTags.Add("FLAC");
                    else if (up.Contains("OPUS")) newTags.Add("OPUS");
                    else if (up.Contains("VORBIS")) newTags.Add("VORBIS");
                    else if (up.Contains("PCM")) newTags.Add("PCM");
                    else if (up.Contains("DTS")) newTags.Add("DTS");
                    else if (up.Contains("TRUEHD")) newTags.Add("TRUEHD");
                    else newTags.Add(up);
                }

                if (h >= 2160) newTags.Add("4K");
                else if (h >= 1080) newTags.Add("FHD");
                else if (h >= 720) newTags.Add("HD");
                else if (h > 0) newTags.Add("SD");

                if (fps.HasValue && fps.Value > 0) newTags.Add($"{fps.Value:0.##}fps");
                newTags.Add(brStr);

                // Update ObservableCollection if changed
                if (!Tags.SequenceEqual(newTags))
                {
                    Tags.Clear();
                    foreach (var t in newTags) Tags.Add(t);
                }

                InfoText = string.Join("  ", newTags);

                if (_shell.MediaInfoPanelVisible) RefreshDetails(engine);
            }
            catch { }
        }

        static string L(string key, string fallback)
            => LibmpvIptvClient.Helpers.ResxLocalizer.Get(key, fallback);

        static string OrDash(string? value)
            => string.IsNullOrWhiteSpace(value) ? "-" : value!.Trim();

        internal static string FormatVideoBitrate(double? videoParamsKbit, double? bitsPerSecond)
        {
            double bps = 0;
            if (bitsPerSecond.HasValue && bitsPerSecond.Value > 0) bps = bitsPerSecond.Value;
            else if (videoParamsKbit.HasValue && videoParamsKbit.Value > 0) bps = videoParamsKbit.Value * 1000.0;
            if (!(bps > 0) || double.IsNaN(bps) || double.IsInfinity(bps)) return "-";
            if (bps >= 1_000_000) return $"{bps / 1_000_000.0:0.##} Mbps";
            return $"{bps / 1000.0:0.#} kbps";
        }

        internal static string FormatAudioBitrate(double? bitsPerSecond)
        {
            if (!bitsPerSecond.HasValue || !(bitsPerSecond.Value > 0) || double.IsNaN(bitsPerSecond.Value) || double.IsInfinity(bitsPerSecond.Value))
                return "-";
            var bps = bitsPerSecond.Value;
            if (bps >= 1_000_000) return $"{bps / 1_000_000.0:0.##} Mbps";
            return $"{bps / 1000.0:0.#} kbps";
        }

        internal static string FormatSampleRate(double? hz)
        {
            if (!hz.HasValue || !(hz.Value > 0) || double.IsNaN(hz.Value) || double.IsInfinity(hz.Value)) return "-";
            return hz.Value >= 1000 ? $"{hz.Value / 1000.0:0.#} kHz" : $"{hz.Value:0} Hz";
        }

        internal static string FormatChannels(double? count)
        {
            if (!count.HasValue || !(count.Value > 0) || double.IsNaN(count.Value)) return "-";
            var c = (int)Math.Round(count.Value);
            var unit = L("MediaInfo_UnitChannels", "声道");
            var name = c switch
            {
                1 => L("MediaInfo_ValueMono", "单声道"),
                2 => L("MediaInfo_ValueStereo", "立体声"),
                _ => ""
            };
            return name.Length > 0 ? $"{c} {unit} ({name})" : $"{c} {unit}";
        }

        internal static string FormatHwDecode(string? current, string? setting)
        {
            if (!string.IsNullOrWhiteSpace(current) && !string.Equals(current, "no", StringComparison.OrdinalIgnoreCase))
                return current!.Trim().ToUpperInvariant();
            return L("MediaInfo_ValueSoftware", "软件");
        }

        internal static string FormatDuration(double? seconds)
        {
            if (!seconds.HasValue || !(seconds.Value > 0) || double.IsNaN(seconds.Value) || double.IsInfinity(seconds.Value)) return "-";
            var ts = TimeSpan.FromSeconds(seconds.Value);
            return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
        }

        static void SyncRows(ObservableCollection<MediaInfoRow> target, List<MediaInfoRow> next)
        {
            if (target.Count == next.Count)
            {
                var same = true;
                for (int i = 0; i < next.Count; i++)
                {
                    if (!Equals(target[i], next[i])) { same = false; break; }
                }
                if (same) return;
            }
            target.Clear();
            foreach (var row in next) target.Add(row);
        }

        /// <summary>
        /// Rebuilds the PotPlayer-style detailed video/audio rows for the Tab info panel from the
        /// current mpv properties. Missing values render as "-" instead of guessing.
        /// </summary>
        public void RefreshDetails(IPlayerEngine? engine)
        {
            try
            {
                // Use the mode-aware now-playing title: for VOD this is the media title/episode
                // (PlaybackInfoTitle / VodDock), never the last live channel that may still be
                // referenced by CurrentChannel after switching to VOD.
                if (_shell.PlaybackMode == PlaybackMode.Vod)
                {
                    var vodTitle = _shell.VodDock.NowTitle;
                    var vodMeta = _shell.VodDock.NowMeta;
                    PanelTitle = !string.IsNullOrWhiteSpace(vodTitle) ? vodTitle : (_shell.PlaybackInfoTitle ?? "");
                    PanelSubtitle = !string.IsNullOrWhiteSpace(vodMeta) ? vodMeta : (_shell.PlaybackInfoSubtitle ?? "");
                }
                else
                {
                    PanelTitle = !string.IsNullOrWhiteSpace(_shell.PlaybackInfoTitle)
                        ? _shell.PlaybackInfoTitle
                        : (_shell.CurrentChannel?.Name ?? "");
                    PanelSubtitle = !string.IsNullOrWhiteSpace(_shell.PlaybackInfoSubtitle)
                        ? _shell.PlaybackInfoSubtitle
                        : "";
                }

                var width = (int)(engine?.GetPropertyDouble("width") ?? 0);
                var height = (int)(engine?.GetPropertyDouble("height") ?? 0);
                var vcodec = engine?.GetPropertyString("video-codec") ?? engine?.GetPropertyString("video-codec-name");
                var fps = engine?.GetPropertyDouble("estimated-vf-fps")
                    ?? engine?.GetPropertyDouble("fps")
                    ?? engine?.GetPropertyDouble("container-fps");
                var pixelFormat = engine?.GetPropertyString("video-params/pixelformat") ?? engine?.GetPropertyString("video-format");
                var hwCurrent = engine?.GetPropertyString("hwdec-current");
                var hwSetting = engine?.GetPropertyString("hwdec");
                var videoBitrate = FormatVideoBitrate(
                    engine?.GetPropertyDouble("video-params/bitrate"),
                    engine?.GetPropertyDouble("video-bitrate") ?? engine?.GetPropertyDouble("demuxer-bitrate"));

                var videoRows = new List<MediaInfoRow>
                {
                    new(L("MediaInfo_LabelCodec", "编码"), OrDash(vcodec)),
                    new(L("MediaInfo_LabelResolution", "分辨率"), width > 0 && height > 0 ? $"{width} × {height}" : "-"),
                    new(L("MediaInfo_LabelFrameRate", "帧率"), fps.HasValue && fps.Value > 0 && double.IsFinite(fps.Value) ? $"{fps.Value:0.###} fps" : "-"),
                    new(L("MediaInfo_LabelBitrate", "码率"), videoBitrate),
                    new(L("MediaInfo_LabelPixelFormat", "像素格式"), OrDash(pixelFormat)),
                    new(L("MediaInfo_LabelHwDecode", "硬件解码"), FormatHwDecode(hwCurrent, hwSetting)),
                };

                var acodec = engine?.GetPropertyString("audio-codec") ?? engine?.GetPropertyString("audio-codec-name");
                var channels = engine?.GetPropertyDouble("audio-params/channel-count");
                var sampleRate = engine?.GetPropertyDouble("audio-params/samplerate");
                var audioBitrate = FormatAudioBitrate(engine?.GetPropertyDouble("audio-bitrate"));
                var lang = engine?.GetPropertyString("current-tracks/audio/lang");
                var trackTitle = engine?.GetPropertyString("current-tracks/audio/title");
                string track;
                if (!string.IsNullOrWhiteSpace(lang) && !string.IsNullOrWhiteSpace(trackTitle))
                    track = $"{lang!.Trim()} · {trackTitle!.Trim()}";
                else if (!string.IsNullOrWhiteSpace(lang)) track = lang!.Trim();
                else if (!string.IsNullOrWhiteSpace(trackTitle)) track = trackTitle!.Trim();
                else track = L("MediaInfo_ValueDefaultTrack", "默认音轨");

                var audioRows = new List<MediaInfoRow>
                {
                    new(L("MediaInfo_LabelCodec", "编码"), OrDash(acodec)),
                    new(L("MediaInfo_LabelChannels", "声道"), FormatChannels(channels)),
                    new(L("MediaInfo_LabelSampleRate", "采样率"), FormatSampleRate(sampleRate)),
                    new(L("MediaInfo_LabelBitrate", "码率"), audioBitrate),
                    new(L("MediaInfo_LabelAudioTrack", "音轨"), track),
                };

                var mode = _shell.PlaybackMode;
                var modeKey = mode switch
                {
                    PlaybackMode.Timeshift => "EPG_Status_Timeshift",
                    PlaybackMode.Replay => "EPG_Status_Playback",
                    PlaybackMode.RecordingPlayback => "EPG_Status_Record",
                    PlaybackMode.LocalFile => "EPG_Status_LocalFile",
                    PlaybackMode.Vod => "EPG_Status_Vod",
                    PlaybackMode.Stopped => "MediaInfo_ValueStopped",
                    _ => "EPG_Status_Live"
                };
                var modeFallback = mode switch
                {
                    PlaybackMode.Timeshift => "时移",
                    PlaybackMode.Replay => "回放",
                    PlaybackMode.RecordingPlayback => "录播",
                    PlaybackMode.LocalFile => "本地",
                    PlaybackMode.Vod => "点播",
                    PlaybackMode.Stopped => "未播放",
                    _ => "直播"
                };
                var otherRows = new List<MediaInfoRow>
                {
                    new(L("MediaInfo_LabelPlayMode", "播放模式"), L(modeKey, modeFallback)),
                    new(L("MediaInfo_LabelContainer", "封装格式"), OrDash(engine?.GetPropertyString("file-format"))),
                    new(L("MediaInfo_LabelDuration", "时长"), FormatDuration(engine?.GetPropertyDouble("duration"))),
                };

                SyncRows(VideoRows, videoRows);
                SyncRows(AudioRows, audioRows);
                SyncRows(OtherRows, otherRows);
            }
            catch { }
        }
    }
}
