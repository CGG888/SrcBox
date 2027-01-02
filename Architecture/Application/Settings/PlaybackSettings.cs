using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Services.Vod;
using LibmpvIptvClient.Services.WebRemote.Voice;
using LibmpvIptvClient.Services.Translation;

namespace LibmpvIptvClient
{
    public static class DecoderOptions
    {
        public static readonly string[] AllDecoders = new[] { "auto", "d3d11va", "dxva2", "nvdec", "no" };
        public static string GetDisplayName(string decoder)
        {
            return decoder switch
            {
                "auto" => Localizer.S("Decoder_Auto", "Auto"),
                "d3d11va" => Localizer.S("Decoder_D3D11VA", "D3D11VA (HW)"),
                "dxva2" => Localizer.S("Decoder_DXVA2", "DXVA2 (HW)"),
                "nvdec" => Localizer.S("Decoder_NVDEC", "NVDEC (HW)"),
                "no" => Localizer.S("Decoder_Software", "Software"),
                _ => decoder
            };
        }
    }

    /// <summary>
    /// Decode policy for multi-screen tiles. "auto" prefers hardware copy-back decoding and falls back
    /// to software per tile when hardware is unavailable or cannot keep up; "hardware" forces the
    /// hardware copy-back path (still falling back if it cannot start); "software" keeps the legacy
    /// software-only tile pipeline.
    /// </summary>
    public static class MultiScreenDecodeOptions
    {
        public const string Auto = "auto";
        public const string Hardware = "hardware";
        public const string Software = "software";

        public static string Normalize(string? value)
        {
            return (value ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                Hardware => Hardware,
                Software => Software,
                _ => Auto
            };
        }
    }

    public class M3uSource
    {
        /// <summary>Stable identity used only for gateway-import reconciliation, never for playback lookup.</summary>
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        /// <summary>EPG url used for this playlist only (issue #38). Empty means "use the global list".</summary>
        public string EpgUrl { get; set; } = "";
        public bool IsSelected { get; set; }
        /// <summary>Per-playlist memory: key of the channel the user last watched in this playlist
        /// (see UserDataStore.ComputeKey). Switching back to the playlist resumes that channel.</summary>
        public string LastChannelKey { get; set; } = "";
        /// <summary>Gateway provenance and optional current-user DPAPI credential. Never contains an accessor name.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public LibmpvIptvClient.Models.GatewayBinding? Gateway { get; set; }
    }

    public class EpgConfig
    {
        public bool Enabled { get; set; } = true;
        public string Url { get; set; } = "";
        /// <summary>Additional EPG sources (issue #38). Every configured url is merged into one
        /// guide, so several playlists can each bring their own EPG.</summary>
        public List<string> Urls { get; set; } = new List<string>();
        public double RefreshIntervalHours { get; set; } = 24;
        public bool EnableSmartMatch { get; set; } = true; // Added
        public bool StrictMatchByPlaybackTime { get; set; } = true; // 灰度开关：按回放/时移的播放时刻匹配节目单

        /// <summary>
        /// Copies the guide settings edited in a form back onto the live config. The settings page used to
        /// copy only <see cref="Url"/>, so every additional EPG source (issue #38) was silently dropped on
        /// save. Both directions go through this now, so they cannot drift apart again.
        /// </summary>
        public void CopyFrom(EpgConfig? other)
        {
            if (other == null) return;

            Enabled = other.Enabled;
            Url = other.Url ?? "";
            Urls = other.Urls != null ? new List<string>(other.Urls) : new List<string>();
            RefreshIntervalHours = other.RefreshIntervalHours;
            EnableSmartMatch = other.EnableSmartMatch;
            StrictMatchByPlaybackTime = other.StrictMatchByPlaybackTime;
        }

        /// <summary>All configured EPG urls in priority order, without blanks or duplicates.</summary>
        public List<string> GetEffectiveUrls()
        {
            var list = new List<string>();
            add(Url);
            if (Urls != null)
            {
                foreach (var u in Urls) add(u);
            }
            return list;

            void add(string? u)
            {
                u = (u ?? "").Trim();
                if (u.Length == 0) return;
                if (list.Contains(u, StringComparer.OrdinalIgnoreCase)) return;
                list.Add(u);
            }
        }

        /// <summary>
        /// EPG urls to use for one playlist: the guide bound to that playlist (if any) wins, then the
        /// global list. This is the "one EPG per playlist" model from issue #38.
        /// </summary>
        public List<string> GetEffectiveUrlsForSource(string? sourceUrl, IEnumerable<M3uSource>? savedSources)
        {
            var list = new List<string>();
            add(Url);
            if (Urls != null)
            {
                foreach (var u in Urls) add(u);
            }

            if (!string.IsNullOrWhiteSpace(sourceUrl) && savedSources != null)
            {
                foreach (var s in savedSources)
                {
                    if (s == null || string.IsNullOrWhiteSpace(s.Url) || string.IsNullOrWhiteSpace(s.EpgUrl)) continue;
                    if (!string.Equals(s.Url.Trim(), sourceUrl!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    add(s.EpgUrl);
                }
            }

            // The playlist-bound guide must be consulted first, so move it to the front.
            if (!string.IsNullOrWhiteSpace(sourceUrl) && savedSources != null)
            {
                foreach (var s in savedSources)
                {
                    if (s == null || string.IsNullOrWhiteSpace(s.EpgUrl)) continue;
                    if (!string.Equals(s.Url?.Trim(), sourceUrl!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    var bound = s.EpgUrl.Trim();
                    list.RemoveAll(u => string.Equals(u, bound, StringComparison.OrdinalIgnoreCase));
                    list.Insert(0, bound);
                    break;
                }
            }

            return list;

            void add(string? u)
            {
                u = (u ?? "").Trim();
                if (u.Length == 0) return;
                if (list.Contains(u, StringComparer.OrdinalIgnoreCase)) return;
                list.Add(u);
            }
        }
    }

    public class LogoConfig
    {
        public bool Enabled { get; set; } = true;
        public string Url { get; set; } = "";
        public bool EnableCache { get; set; } = true;
        public string CacheDir { get; set; } = "";
        public double CacheTtlHours { get; set; } = 168;
        public int CacheMaxMiB { get; set; } = 500;
    }

    public class ReplayConfig
    {
        public bool Enabled { get; set; } = true;
        public string UrlFormat { get; set; } = "";
        public int DurationHours { get; set; } = 72;
        // 回放时追加 epg_time 参数（默认关闭，避免影响部分不支持的播放源）
        public bool AppendEpgTime { get; set; } = false;
    }

    public class TimeshiftConfig
    {
        public bool Enabled { get; set; } = true;
        public string UrlFormat { get; set; } = "";
        public int DurationHours { get; set; } = 6;
        // 时移时追加 epg_time 参数（默认关闭，避免影响部分不支持的播放源）
        public bool AppendEpgTime { get; set; } = false;
    }

    /// <summary>
    /// Which seek bar the player paints: the EPG programme timeline (default) or the plain standard progress bar.
    /// Persisted as its numeric value, so an existing style must never be renumbered.
    /// </summary>
    public enum SeekBarStyle
    {
        /// <summary>Programme timeline with ticks and segment badges; falls back to the plain meter when no EPG data exists.</summary>
        EpgTimeline = 0,

        /// <summary>Plain standard progress bar, even when an EPG schedule is available.</summary>
        Standard = 1
    }

    /// <summary>
    /// Which click gesture switches the channel from a channel list: a double click (the long-standing
    /// default) or a single click. Persisted as its numeric value, so an existing mode must never be
    /// renumbered.
    /// </summary>
    public enum ChannelSwitchClickMode
    {
        /// <summary>A double click on a channel row switches (the default, keeps the familiar gesture).</summary>
        DoubleClick = 0,

        /// <summary>A single click anywhere on a channel row switches immediately.</summary>
        SingleClick = 1
    }

    /// <summary>
    /// Visibility behavior of the video-top playback info overlay. Persisted as its numeric value,
    /// so an existing mode must never be renumbered.
    /// </summary>
    public enum OverlayDisplayMode
    {
        /// <summary>Show the overlay, then hide it after the configured delay.</summary>
        Timed = 0,

        /// <summary>Keep the overlay visible while playback info is available.</summary>
        AlwaysShow = 1,

        /// <summary>Never show the overlay unless the setting is changed.</summary>
        AlwaysHide = 2
    }

    public enum BrowsePlaybackMode
    {
        Thumbnails,
        LiveWall
    }

    public class PlaybackSettings
    {
        public string Decoder { get; set; } = "auto";
        /// <summary>Decode policy for multi-screen playback: auto / hardware / software.</summary>
        public string MultiScreenDecoder { get; set; } = MultiScreenDecodeOptions.Auto;
        public double CacheSecs { get; set; } = 5.0;
        public int DemuxerMaxBytesMiB { get; set; } = 16;
        public int DemuxerMaxBackBytesMiB { get; set; } = 4;
        public int FccPrefetchCount { get; set; } = 2;
        public bool EnableUdpOptimization { get; set; } = false; // Added
        public int SourceTimeoutSec { get; set; } = 5; // NEW-24: 3s was too short for some streams, increased to 5s
        /// <summary>
        /// How long live playback keeps the current channel and automatically retries after the
        /// signal is lost before giving up and showing the manual retry notice. Range 5-120 seconds.
        /// </summary>
        public int LiveReconnectWaitSec { get; set; } = 30;

        // 源健康检测设置
        /// <summary>Master switch for automatic source health scanning. DEFAULT OFF: automatic
        /// probing happens only after the user enables it here (the manual "检测源健康" context
        /// action still works). Playing a channel still marks its current source healthy
        /// without any network probe.</summary>
        public bool EnableSourceHealthScan { get; set; } = false;
        public int SourceHealthProbeTimeoutSec { get; set; } = 5;    // HTTP HEAD 探测超时（秒）
        public int SourceHealthScanIntervalSec { get; set; } = 7200; // (reserved) 后台扫描间隔（秒），当前无定时全量扫描
        public int SourceHealthFailureThreshold { get; set; } = 3;   // 连续失败次数阈值，超过则标记为不健康
        public int SourceHealthBatchSize { get; set; } = 50;        // 每批探测的源数量，避免瞬时并发过高
        public int SourceHealthBatchDelayMs { get; set; } = 200;    // 批次之间的延迟（毫秒）
        public int SourceHealthMaxConcurrent { get; set; } = 5;     // 单次探测最大并发（可调 1~100，默认 5，适配光猫线路额度）

        // 反交错 (Deinterlace) - 针对 1080i/720i 隔行扫描流
        // 模式: "no"=关闭 / "yes"=强制 / "auto"=自动检测(推荐, 零副作用)
        public string Deinterlace { get; set; } = "auto";
        // 场序: "auto"=自动 / "tff"=顶场优先 / "bff"=底场优先
        public string DeinterlaceFieldParity { get; set; } = "auto";
        // 去隔行算法: "yadif"=默认(质量好) / "bwdif"=更优 / "none"=仅用 deinterlace flag 不挂 vf
        public string DeinterlaceAlgorithm { get; set; } = "yadif";
            
            // Adaptive per-protocol tuning
            public bool EnableProtocolAdaptive { get; set; } = true;
            // HLS specific
            public bool HlsStartAtLiveEdge { get; set; } = false;
            public double HlsReadaheadSecs { get; set; } = 0; // 0 = follow mpv default
            // Language preferences
            public string Alang { get; set; } = "";
            public string Slang { get; set; } = "";
            // mpv network timeout (seconds). 0 = keep default
            public int MpvNetworkTimeoutSec { get; set; } = 0;

            // 音频设置
            // 音量增益 (dB): -150 ~ +60 dB，默认 0
            public double VolumeGain { get; set; } = 0;
            // 最大音量 (%): 100 ~ 1000，默认 130
            public int VolumeMax { get; set; } = 130;
            // 初始音量 (0~100): 默认 100（mpv 音量曲线是立方，50 只等于约 -18 dB）
            public double Volume { get; set; } = 100;
            // 静音状态持久化：关闭再打开保持上次的静音选择
            public bool IsMuted { get; set; }
            // 音频延迟 (秒): -100 ~ 100，默认 0
            public double AudioDelay { get; set; } = 0;

        /// <summary>
        /// Seek bar style shared by the windowed bottom bar and the fullscreen overlay. Default = the EPG
        /// programme timeline; <see cref="SeekBarStyle.Standard"/> forces the plain progress bar instead.
        /// </summary>
        public SeekBarStyle SeekBar { get; set; } = SeekBarStyle.EpgTimeline;

        /// <summary>
        /// Click gesture that switches channels from every channel list (all channels, groups, favourites
        /// and the fullscreen drawer). Default = double click, so upgrading users keep the familiar gesture.
        /// </summary>
        public ChannelSwitchClickMode ChannelSwitchClick { get; set; } = ChannelSwitchClickMode.DoubleClick;

        /// <summary>
        /// Video-top playback info overlay visibility mode, shared by live, timeshift, replay and VOD.
        /// </summary>
        public OverlayDisplayMode OverlayDisplay { get; set; } = OverlayDisplayMode.Timed;

        /// <summary>
        /// Delay before the timed info overlay hides, in seconds. Valid range: 1-60.
        /// </summary>
        public int OverlayHideSeconds { get; set; } = 2;

        // Channel browsing audio is mode-specific: rotation has its own switch and volume, while
        // live-wall hover sound is opt-in with a separate volume handled by an audio-only decoder.
        public bool BrowseRotationAudio { get; set; } = true;
        public int BrowseRotationVolume { get; set; } = 50;
        public bool BrowseLiveWallHoverAudio { get; set; } = false;
        public int BrowseLiveWallHoverVolume { get; set; } = 50;
        public BrowsePlaybackMode BrowsePlayback { get; set; } = BrowsePlaybackMode.Thumbnails;
        public int BrowseDwellSeconds { get; set; } = 3;
        // Empty means all channels; otherwise a channel group name.
        public string BrowseScopeGroup { get; set; } = "";

        public EpgConfig Epg { get; set; } = new EpgConfig();
        public LogoConfig Logo { get; set; } = new LogoConfig();
        public ReplayConfig Replay { get; set; } = new ReplayConfig();
        public TimeshiftConfig Timeshift { get; set; } = new TimeshiftConfig();
        public HttpHeaderConfig HttpHeaders { get; set; } = new HttpHeaderConfig();
        
        public TimeOverrideConfig TimeOverride { get; set; } = new TimeOverrideConfig();
        public WebDavConfig WebDav { get; set; } = new WebDavConfig();
        public WebRemoteConfig WebRemote { get; set; } = new WebRemoteConfig();
        public string RecordingLocalDir { get; set; } = "recordings/{channel}";
        public RecordingConfig Recording { get; set; } = new RecordingConfig();

        /// <summary>
        /// 点播采集资源 (AppleCMS) settings. Nullable on load: older user_settings.json files do not
        /// contain this node, and consumers must treat null as "feature off, no sites".
        /// </summary>
        public VodSettings? Vod { get; set; }

        /// <summary>
        /// Real-time speech translation subtitles. Defaults to disabled; older files without this
        /// node load the default instance (feature off, MyMemory as the zero-config provider).
        /// </summary>
        public RealtimeTranslationConfig RealtimeTranslation { get; set; } = new RealtimeTranslationConfig();

        // Compatibility Properties (Deprecated)
        [System.Text.Json.Serialization.JsonIgnore]
        public string CustomEpgUrl { get => Epg.Url; set => Epg.Url = value; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string CustomLogoUrl { get => Logo.Url; set => Logo.Url = value; }
        [System.Text.Json.Serialization.JsonIgnore]
        public int TimeshiftHours { get => Timeshift.DurationHours; set => Timeshift.DurationHours = value; }

        public List<M3uSource> SavedSources { get; set; } = new List<M3uSource>();
        // 更新下载 CDN 持久化列表（仅前缀，例如 https://gh-proxy.org）
        public List<string> UpdateCdnMirrors { get; set; } = new List<string>();
        // Update channel preference: "stable" checks official releases only, "preview" checks pre-releases only.
        public string UpdateChannel { get; set; } = UpdateChannelOptions.StableTag;
        // UTC timestamp of the last background update check (null = never checked)
        public DateTime? LastUpdateCheckUtc { get; set; }
        // App version the last background update check ran with: a version change checks again at once
        public string LastUpdateCheckVersion { get; set; } = "";
        // Newer version the last successful check found ("" = up to date): keeps the title-bar dot
        // lit across restarts until the update is installed.
        public string KnownNewerVersion { get; set; } = "";
        // Full metadata of the newer release found by the last successful check, including the channel it
        // belongs to. Lets the title-bar dot open the update window directly (and offline) after a restart.
        public ReleaseInfo? KnownNewerRelease { get; set; }
        // 调试日志窗口的级别选择（All/Trace/Debug/Info/Warning/Error/Fatal）：选择 TRACE/DEBUG 时会采集
        // 详细调试日志（并从下次启动起挂上 mpv 自身日志文件与 RTSP 探测）
        public string LogLevelFilter { get; set; } = "All";
        // M3U 缓存设置
        public bool EnableM3uCache { get; set; } = true;
        public double M3uCacheTtlHours { get; set; } = 12;
        // 界面语言（例如 zh-CN / en-US；为空表示跟随系统）
        public string Language { get; set; } = "";
        // 主题模式：System/Light/Dark
        public string ThemeMode { get; set; } = "System";
        public string LastLocalM3uPath { get; set; } = "";
        public bool AutoLoadLastSource { get; set; } = true;
        // Memory: resume the channel remembered per playlist, and the stream variant picked per channel
        public bool RememberChannelPerPlaylist { get; set; } = true;
        public bool RememberChannelSource { get; set; } = true;
        // 频道快照预览（需要 rtp2httpd 开启 X-Request-Snapshot）
        public bool EnableChannelPreview { get; set; } = false;
        // 频道快照尺寸（默认 214x120，16:9）
        public int ChannelPreviewWidth { get; set; } = 214;
        public int ChannelPreviewHeight { get; set; } = 120;
        /// <summary>Max concurrent channel-preview snapshot requests (1~16, default 2).</summary>
        public int ChannelPreviewMaxConcurrent { get; set; } = 2;
        public List<ScheduledReminder> ScheduledReminders { get; set; } = new List<ScheduledReminder>();
        public bool ConfirmOnClose { get; set; } = true;
        public string CloseMode { get; set; } = "";
        public List<string> ChannelGroupOrder { get; set; } = new List<string>();
        /// <summary>Per-source group order. Key=source URL, Value=ordered group names. Falls back to ChannelGroupOrder when no entry.</summary>
        public Dictionary<string, List<string>> ChannelGroupOrderBySource { get; set; } = new();
        public bool SkipShortcutsDialog { get; set; } = false;

        // Main window geometry memory (issue #40)
        public bool RememberWindowGeometry { get; set; } = true;
        public double? WindowWidth { get; set; }
        public double? WindowHeight { get; set; }
        public double? WindowLeft { get; set; }
        public double? WindowTop { get; set; }
        public bool WindowMaximized { get; set; }
        // Minimal mode has its own remembered size: the user may resize the playback-area-only window
        // independently of the normal layout.
        public double? MinimalWindowWidth { get; set; }
        public double? MinimalWindowHeight { get; set; }

        // Panel state memory: the next launch opens the same panels as the last session
        public bool ShowChannelList { get; set; } = true;
        public bool ShowEpgPanel { get; set; } = false;

        /// <summary>
        /// Opt-in playback optimizations. All switches default to false; existing installations
        /// keep their current behaviour until one is explicitly enabled.
        /// </summary>
        public PlaybackOptimizationSettings Optimizations { get; set; } = new PlaybackOptimizationSettings();

        /// <summary>
        /// Unknown top-level settings keys (for example a namespaced object written by a newer build)
        /// are kept verbatim across load/save so an older build never strips them from the file.
        /// </summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? UnknownFields { get; set; }

        /// <summary>Name of the settings file, kept next to the executable.</summary>
        public const string FileName = "user_settings.json";

        /// <summary>Schema version written with every save. Bump it when a built-in default changes
        /// so an old file can be migrated exactly once (see MigrateChangedDefaults).</summary>
        public const int CurrentSchemaVersion = 4;

        /// <summary>Schema version the loaded file was written with. 0 = the file predates tracking.</summary>
        public int SettingsSchemaVersion { get; set; }

        static readonly object _saveLock = new object();

        static string DefaultPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);

        public static PlaybackSettings Load() => LoadFrom(DefaultPath);

        internal static PlaybackSettings LoadFrom(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    var json = File.ReadAllText(path);
                    var obj = JsonSerializer.Deserialize<PlaybackSettings>(json);
                    if (obj != null)
                    {
                        MigrateLegacyKeys(json, obj);
                        MigrateChangedDefaults(json, obj);
                        obj.LogLevelFilter = LibmpvIptvClient.Diagnostics.LogLevelSelection.Normalize(obj.LogLevelFilter);
                        // The old boolean toggle is now represented by LogLevelFilter; drop it from the
                        // preserved unknown fields so it cannot resurrect on the next save.
                        obj.UnknownFields?.Remove("DebugLoggingEnabled");
                        obj.MultiScreenDecoder = MultiScreenDecodeOptions.Normalize(obj.MultiScreenDecoder);
                        obj.Optimizations ??= new PlaybackOptimizationSettings();
                        obj.RealtimeTranslation ??= new RealtimeTranslationConfig();
                        obj.RealtimeTranslation.Normalize();
                        obj.UpdateChannel = UpdateChannelOptions.Normalize(obj.UpdateChannel);
                        obj.NormalizeKnownUpdate();
                        return obj;
                    }
                    throw new InvalidDataException($"{Path.GetFileName(path)} deserialized to null");
                }
            }
            catch (Exception ex)
            {
                // Never drop the configuration silently: keep the damaged file for support and log the
                // reset, otherwise the user only notices that every setting is back to default.
                try
                {
                    var broken = path + ".broken";
                    File.Copy(path, broken, overwrite: true);
                    LibmpvIptvClient.Diagnostics.Logger.Error(
                        $"[Settings] 读取 {Path.GetFileName(path)} 失败，已备份为 {Path.GetFileName(broken)}，本次使用默认设置: {ex.Message}");
                }
                catch { }
            }
            return new PlaybackSettings();
        }

        /// <summary>
        /// Keeps the rich "known newer release" record and the legacy version-only field in sync. Files
        /// written before the rich record existed only carry the version; they migrate to a stable-track
        /// record without download metadata, which still lights the badge and makes the window check again.
        /// </summary>
        void NormalizeKnownUpdate()
        {
            if (KnownNewerRelease != null)
            {
                KnownNewerRelease.Channel = UpdateChannelOptions.Normalize(KnownNewerRelease.Channel);
                return;
            }

            var legacy = (KnownNewerVersion ?? "").Trim();
            if (legacy.Length > 0)
            {
                KnownNewerRelease = new ReleaseInfo
                {
                    Version = legacy,
                    Channel = UpdateChannelOptions.StableTag,
                };
            }
        }

        /// <summary>
        /// Copies values that older versions stored as top level properties. Those keys are [JsonIgnore]
        /// computed properties today, so without this an upgrade silently dropped the user's custom EPG
        /// url, custom logo url and timeshift duration - all three are still documented in the guide.
        /// A value from the current nested config always wins.
        /// </summary>
        static void MigrateLegacyKeys(string json, PlaybackSettings settings)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;

                // Only migrate when the current nested value is absent, so a deliberate value (including a
                // default that happens to equal the old one) is never overridden by a stale legacy key.
                if (!HasNestedValue(root, "Epg", "Url") && TryGetString(root, "CustomEpgUrl", out var epgUrl))
                    settings.Epg.Url = epgUrl;

                if (!HasNestedValue(root, "Logo", "Url") && TryGetString(root, "CustomLogoUrl", out var logoUrl))
                    settings.Logo.Url = logoUrl;

                if (!HasNestedValue(root, "Timeshift", "DurationHours") && TryGetInt(root, "TimeshiftHours", out var hours) && hours > 0)
                    settings.Timeshift.DurationHours = hours;

                // Older builds shared one volume and one hover toggle for both browse modes. Keep the
                // saved values as independent starting points, while never overriding new keys.
                var hasRotationVolume = root.TryGetProperty("BrowseRotationVolume", out _);
                var hasHoverVolume = root.TryGetProperty("BrowseLiveWallHoverVolume", out _);
                if ((!hasRotationVolume || !hasHoverVolume) && TryGetInt(root, "BrowseAudioVolume", out var browseVolume))
                {
                    var legacyVolume = Math.Clamp(browseVolume, 0, 100);
                    if (!hasRotationVolume) settings.BrowseRotationVolume = legacyVolume;
                    if (!hasHoverVolume) settings.BrowseLiveWallHoverVolume = legacyVolume;
                }
                if (!root.TryGetProperty("BrowseLiveWallHoverAudio", out _)
                    && root.TryGetProperty("BrowsePreviewAudio", out var legacyHover)
                    && (legacyHover.ValueKind == JsonValueKind.True || legacyHover.ValueKind == JsonValueKind.False))
                    settings.BrowseLiveWallHoverAudio = legacyHover.GetBoolean();

                // Old builds persisted the debug-window toggle as a boolean; that toggle is now the
                // "Debug" level selection. Only migrate when the new token is absent.
                if (!root.TryGetProperty("LogLevelFilter", out _)
                    && root.TryGetProperty("DebugLoggingEnabled", out var legacyDebug)
                    && legacyDebug.ValueKind == JsonValueKind.True)
                    settings.LogLevelFilter = "Debug";
            }
            catch { }
        }

        static bool HasNestedValue(JsonElement root, string section, string name)
            => root.TryGetProperty(section, out var sec)
               && sec.ValueKind == JsonValueKind.Object
               && sec.TryGetProperty(name, out _);

        static bool TryGetString(JsonElement root, string name, out string value)
        {
            value = "";
            if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String) return false;
            value = (el.GetString() ?? "").Trim();
            return value.Length > 0;
        }

        static bool TryGetInt(JsonElement root, string name, out int value)
        {
            value = 0;
            if (!root.TryGetProperty(name, out var el)) return false;
            if (el.ValueKind == JsonValueKind.Number) return el.TryGetInt32(out value);
            if (el.ValueKind == JsonValueKind.String) return int.TryParse(el.GetString(), out value);
            return false;
        }

        static bool TryGetDouble(JsonElement root, string name, out double value)
        {
            value = 0;
            if (!root.TryGetProperty(name, out var el)) return false;
            if (el.ValueKind == JsonValueKind.Number) return el.TryGetDouble(out value);
            if (el.ValueKind == JsonValueKind.String)
                return double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            return false;
        }

        /// <summary>
        /// One-time migrations for built-in defaults that changed value. A file is only rewritten when
        /// it is older than CurrentSchemaVersion and still carries the old default, so a volume the user
        /// set themselves is never overridden. A deliberate value that equals the old default cannot be
        /// told apart from it - the schema version exists to resolve exactly that case, and v1 therefore
        /// adopts the new default once.
        /// </summary>
        static void MigrateChangedDefaults(string json, PlaybackSettings settings)
        {
            try
            {
                if (settings.SettingsSchemaVersion >= CurrentSchemaVersion) return;

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;

                // v0 -> v1: the initial volume used to be 50, which the cubic mpv volume curve turned into
                // roughly -18 dB. 100 is unity gain, so files still sitting on the old default move to it.
                if (settings.SettingsSchemaVersion < 1
                    && TryGetDouble(root, "Volume", out var savedVolume) && Math.Abs(savedVolume - 50) < 0.001)
                    settings.Volume = 100;

                // v1 -> v2: tighten the VOD defaults and drop legacy public proxy presets. The user has
                // to enable external playback or built-in playback explicitly again after this change.
                if (settings.SettingsSchemaVersion < 2)
                {
                    settings.Vod ??= new VodSettings();
                    settings.Vod.LegalConsentVersion = 0;
                    settings.Vod.DefaultPlayMode = VodPlayMode.PlayerPage;
                    settings.Vod.AutoNextEpisode = false;
                    settings.Vod.ShowPrimaryWhenEmpty = false;
                    settings.Vod.Normalize();
                }

                // v2 -> v3: opt-in optimization switches. Added disabled; no existing value changes.
                if (settings.SettingsSchemaVersion < 3)
                {
                    settings.Optimizations ??= new PlaybackOptimizationSettings();
                }

                // v3 -> v4: preset model migration is one-time only. Running it inside Normalize()
                // rewrote user-selected model ids (e.g. deepseek-chat) back to the preset default on
                // every save/reload, so a fetched-and-selected model could never be persisted.
                if (settings.SettingsSchemaVersion < 4)
                {
                    settings.RealtimeTranslation ??= new RealtimeTranslationConfig();
                    foreach (var provider in settings.RealtimeTranslation.Providers ?? new List<TranslationProviderConfig>())
                        TranslationProviderPresets.MigrateLegacy(provider);
                }

                settings.SettingsSchemaVersion = CurrentSchemaVersion;
            }
            catch { }
        }

        public void Save() => SaveTo(DefaultPath);

        /// <summary>Saves and reports whether the settings file actually reached disk.</summary>
        public bool TrySave() => TrySaveTo(DefaultPath);

        internal void SaveTo(string path) => _ = TrySaveTo(path);

        internal bool TrySaveTo(string path)
        {
            lock (_saveLock)
            {
                var tmp = path + ".tmp";
                try
                {
                    // Stamp the schema on every save so a future default change only migrates older files once.
                    SettingsSchemaVersion = CurrentSchemaVersion;
                    var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

                    // Write a scratch file and swap it in: a crash mid-write used to leave a truncated
                    // user_settings.json which the loader then replaced with defaults.
                    File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));

                    if (File.Exists(path))
                    {
                        try { File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true); }
                        catch { File.Copy(tmp, path, overwrite: true); }
                    }
                    else
                    {
                        File.Copy(tmp, path, overwrite: true);
                    }

                    try { File.Delete(tmp); } catch { }
                    LibmpvIptvClient.Diagnostics.Logger.Debug($"[Settings] 已保存 {Path.GetFileName(path)}");
                    return true;
                }
                catch (Exception ex)
                {
                    try { File.Delete(tmp); } catch { }
                    // A failed save used to be completely invisible.
                    LibmpvIptvClient.Diagnostics.Logger.Error($"[Settings] 保存 {Path.GetFileName(path)} 失败: {ex.Message}");
                    return false;
                }
            }
        }
    }

    public static class AppSettings
    {
        public static PlaybackSettings Current { get; set; } = PlaybackSettings.Load();
    }
    
    public class RecordingConfig
    {
        public bool Enabled { get; set; } = true;
        public string DefaultPlayChoice { get; set; } = "prompt";
        public string LastPlayChoice { get; set; } = "";
        public string SaveMode { get; set; } = "local_then_upload";
        public string DirTemplate { get; set; } = "recordings/{channel}";
        public string FileTemplate { get; set; } = "{yyyyMMdd_HHmmss}.ts";
        public bool VerifyDirReady { get; set; } = true;
        public int GrowthTimeoutSec { get; set; } = 20;
        public int RetryCount { get; set; } = 1;
        public int UploadMaxConcurrency { get; set; } = 1;
        public int UploadRetry { get; set; } = 3;
        public int UploadRetryBackoffMs { get; set; } = 1000;
        public int UploadMaxKBps { get; set; } = 0;
        public bool ResumeUpload { get; set; } = false;
        public int RealtimeUploadIntervalSec { get; set; } = 5;
        public string RemoteTempSuffix { get; set; } = ".part";
        public bool RealtimeFinalizeEnabled { get; set; } = false;
        public int RealtimeFinalizeDelaySec { get; set; } = 10;
        public int RealtimeFinalizeMaxKBps { get; set; } = 0;
        public int MaxBackgroundRecordings { get; set; } = 3;
    }
    
    public class WebDavConfig
    {
        public bool Enabled { get; set; } = false;
        public string BaseUrl { get; set; } = "";
        public string Username { get; set; } = "";
        [JsonIgnore]
        public string TokenOrPassword { get; set; } = "";
        public string EncryptedToken { get; set; } = "";
        public bool AllowSelfSignedCert { get; set; } = false;
        public string RootPath { get; set; } = "/srcbox/";
        public string RecordingsPath { get; set; } = "/srcbox/recordings/";
        public string UserDataPath { get; set; } = "/srcbox/user-data/";
        public bool? MoveSupported { get; set; }
        public bool? CopySupported { get; set; }
    }

    public class WebRemoteConfig
    {
        public bool Enabled { get; set; } = false;
        public int HttpPort { get; set; } = 8899;
        public bool RequirePassword { get; set; } = false;
        public string Password { get; set; } = "";
        public bool ShowChannelList { get; set; } = true;
        public bool ShowEpgList { get; set; } = true;
        /// <summary>Flashes the channel number over the player video area when a channel is switched from
        /// the web remote.</summary>
        public bool ShowChannelNumber { get; set; } = true;
        public int MaxEpgItems { get; set; } = 50;

        /// <summary>Spoken control: the page microphone button and the /api/voice endpoint.</summary>
        public VoiceConfig Voice { get; set; } = new VoiceConfig();
    }

    /// <summary>
    /// Settings for the spoken-command pipeline. The grammar and the scoring live in VoiceCommandRouter;
    /// this is only what the user can tune, plus the token a phone-side shortcut authenticates with.
    /// </summary>
    public class VoiceConfig
    {
        /// <summary>Shows the microphone button on the page and answers the endpoint.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Keeps the microphone open after one command instead of push-to-talk.</summary>
        public bool HandsFree { get; set; } = false;

        /// <summary>
        /// Recognizes the phone's recording inside this player instead of the phone's browser: the page
        /// records and uploads, and the offline model on this PC turns it into text. Needs the model
        /// downloaded once; without it the page falls back to its own recognition.
        /// </summary>
        public bool OfflineEnabled { get; set; } = false;

        /// <summary>Reads the reply out loud through speech synthesis.</summary>
        public bool SpeakBack { get; set; } = true;

        /// <summary>Recognition language; empty follows the page language.</summary>
        public string Lang { get; set; } = "";

        /// <summary>Starts a catch-up programme directly when the sentence matches exactly one.</summary>
        public bool AutoReplaySingle { get; set; } = true;

        /// <summary>
        /// How much of a name the sentence has to share to count as a reading: "loose", "standard" (the
        /// built-in thresholds) or "strict".
        /// </summary>
        public string MatchStrictness { get; set; } = "standard";

        /// <summary>
        /// How far before the spoken hour a programme may start. "回看20点的新闻联播" means the bulletin
        /// that started at 19:00, so the window opens this many minutes early.
        /// </summary>
        public int TimeHintMinutes { get; set; } = VoiceTimeParser.DefaultTimeHintMinutes;

        /// <summary>Reads "10月13号" and "上周五" as a date instead of quietly using today.</summary>
        public bool ParseCalendarDates { get; set; } = true;

        /// <summary>Extra words to drop from what the sentence leaves behind as a programme title.</summary>
        public List<string> AdditionalNoiseWords { get; set; } = new List<string>();

        /// <summary>Percent one bare "大声点" moves the volume when the sentence names no amount.</summary>
        public double VolumeStep { get; set; } = 10;

        /// <summary>Secret for GET /api/voice; minted on first start, empty turns the check off.</summary>
        public string Token { get; set; } = "";

        /// <summary>
        /// Words that open the hands-free microphone ("remote", "遥控器"). Empty keeps the built-in
        /// list; the page ignores an utterance when none of them is heard, so ambient speech is safe.
        /// </summary>
        public List<string> WakeWords { get; set; } = new List<string>();

        /// <summary>User phrasings, tried before the built-in table, in list order.</summary>
        public List<VoiceRule> CustomRules { get; set; } = new List<VoiceRule>();
    }

    public class RealtimeTranslationConfig
    {
        public bool Enabled { get; set; } = false;
        public string SourceLanguage { get; set; } = "auto";
        public string TargetLanguage { get; set; } = "zh-Hans";
        public bool FallbackToOriginal { get; set; } = true;

        public int SegmentSilenceMs { get; set; } = 350;
        public string VadSensitivity { get; set; } = "normal";
        public int SegmentMaxSeconds { get; set; } = 4;
        public int BatchWindowMs { get; set; } = 0;
        public int TimeoutMs { get; set; } = 8000;
        public bool AutoStartOnPlay { get; set; } = false;
        public bool PauseOnMute { get; set; } = false;

        public SubtitleStyleConfig Style { get; set; } = new SubtitleStyleConfig();
        public List<TranslationProviderConfig> Providers { get; set; } = TranslationProviderPresets.CreateDefaultProviders().ToList();
        public string CustomSystemPrompt { get; set; } = "";
        /// <summary>Optional glossary, one entry per line ("source term = target term" or a plain term).</summary>
        public string Glossary { get; set; } = "";

        public void Normalize()
        {
            SourceLanguage = TranslationLanguageMap.NormalizeSourceFromAsr(SourceLanguage);
            if (!TranslationLanguageMap.IsSupportedSource(SourceLanguage))
                SourceLanguage = "auto";
            TargetLanguage = string.IsNullOrWhiteSpace(TargetLanguage) ? "zh-Hans" : TargetLanguage;
            VadSensitivity = VadSensitivity is "low" or "high" ? VadSensitivity : "normal";
            SegmentSilenceMs = Math.Clamp(SegmentSilenceMs, 250, 2000);
            SegmentMaxSeconds = Math.Clamp(SegmentMaxSeconds, 2, 15);
            BatchWindowMs = Math.Clamp(BatchWindowMs, 0, 3000);
            TimeoutMs = Math.Clamp(TimeoutMs, 1000, 30000);
            Style ??= new SubtitleStyleConfig();
            Style.Normalize();
            Providers ??= new List<TranslationProviderConfig>();
            foreach (var p in Providers)
            {
                if (p == null) continue;
                if (string.IsNullOrWhiteSpace(p.Id)) p.Id = Guid.NewGuid().ToString("N");
                p.ApiFormat = p.Kind == TranslationProviderKind.OpenAiCompatible
                    ? AiApiFormatAdapter.Normalize(p.ApiFormat)
                    : AiApiFormat.OpenAiChat;
                p.BaseUrlAnthropic ??= "";
                p.BaseUrlOpenAI ??= "";
                if (p.Kind == TranslationProviderKind.OpenAiCompatible)
                {
                    // Migrate single-URL configs into the format-specific field and keep the
                    // legacy BaseUrl pointing at the currently selected format's endpoint.
                    if (string.IsNullOrWhiteSpace(p.BaseUrlAnthropic) && string.IsNullOrWhiteSpace(p.BaseUrlOpenAI))
                    {
                        if (p.ApiFormat == AiApiFormat.AnthropicMessages) p.BaseUrlAnthropic = p.BaseUrl ?? "";
                        else p.BaseUrlOpenAI = p.BaseUrl ?? "";
                    }
                    var active = p.ApiFormat == AiApiFormat.AnthropicMessages ? p.BaseUrlAnthropic : p.BaseUrlOpenAI;
                    if (!string.IsNullOrWhiteSpace(active)) p.BaseUrl = active;
                }
                p.TimeoutMs = Math.Clamp(p.TimeoutMs, 0, 30000);
                p.Rpm = Math.Clamp(p.Rpm, 0, 100000);
                p.Rpd = Math.Clamp(p.Rpd, 0, 10000000);
                p.MonthlyCharLimit = Math.Max(0, p.MonthlyCharLimit);
            }
            CustomSystemPrompt ??= "";
            Glossary ??= "";
        }

        public RealtimeTranslationConfig Clone()
        {
            var copy = new RealtimeTranslationConfig
            {
                Enabled = Enabled,
                SourceLanguage = SourceLanguage ?? "auto",
                TargetLanguage = TargetLanguage ?? "zh-Hans",
                FallbackToOriginal = FallbackToOriginal,
                SegmentSilenceMs = SegmentSilenceMs,
                VadSensitivity = VadSensitivity ?? "normal",
                SegmentMaxSeconds = SegmentMaxSeconds,
                BatchWindowMs = BatchWindowMs,
                TimeoutMs = TimeoutMs,
                AutoStartOnPlay = AutoStartOnPlay,
                PauseOnMute = PauseOnMute,
                Style = (Style ?? new SubtitleStyleConfig()).Clone(),
                CustomSystemPrompt = CustomSystemPrompt ?? "",
                Glossary = Glossary ?? "",
                Providers = new List<TranslationProviderConfig>()
            };
            if (Providers != null)
            {
                foreach (var p in Providers)
                {
                    if (p != null) copy.Providers.Add(p.Clone());
                }
            }
            return copy;
        }

        public void CopyFrom(RealtimeTranslationConfig? other)
        {
            if (other == null) return;
            var copy = other.Clone();
            Enabled = copy.Enabled;
            SourceLanguage = copy.SourceLanguage;
            TargetLanguage = copy.TargetLanguage;
            FallbackToOriginal = copy.FallbackToOriginal;
            SegmentSilenceMs = copy.SegmentSilenceMs;
            VadSensitivity = copy.VadSensitivity;
            SegmentMaxSeconds = copy.SegmentMaxSeconds;
            BatchWindowMs = copy.BatchWindowMs;
            TimeoutMs = copy.TimeoutMs;
            AutoStartOnPlay = copy.AutoStartOnPlay;
            PauseOnMute = copy.PauseOnMute;
            Style = copy.Style;
            Providers = copy.Providers;
            CustomSystemPrompt = copy.CustomSystemPrompt;
            Glossary = copy.Glossary;
        }
    }

    public class SubtitleStyleConfig
    {
        public string FontFamily { get; set; } = "Microsoft YaHei UI";
        public double FontSize { get; set; } = 28;
        public string FontWeight { get; set; } = "Normal";
        public bool Italic { get; set; } = false;

        public string TextColor { get; set; } = "#FFFFFF";
        public bool OutlineEnabled { get; set; } = true;
        public string OutlineColor { get; set; } = "#000000";
        public double OutlineThickness { get; set; } = 2.0;

        public bool BackgroundEnabled { get; set; } = true;
        public string BackgroundColor { get; set; } = "#000000";
        public double BackgroundOpacity { get; set; } = 0.55;
        public double CornerRadius { get; set; } = 6;
        public double PaddingHorizontal { get; set; } = 12;
        public double PaddingVertical { get; set; } = 6;

        public string HorizontalAlignment { get; set; } = "Center";
        public double MaxWidthPercent { get; set; } = 80;
        public int MaxLines { get; set; } = 2;
        public string Position { get; set; } = "Bottom";
        public double BottomMargin { get; set; } = 96;
        public double TopMargin { get; set; } = 56;

        public string SubtitleMode { get; set; } = "Translated";
        public string OriginalPosition { get; set; } = "Below";
        /// <summary>Legacy scale kept for migrating older settings; new edits use <see cref="OriginalFontSize"/>.</summary>
        public double OriginalFontScale { get; set; } = 0.75;
        /// <summary>Independent font size of the original line; 0 means "derive from legacy FontSize * OriginalFontScale".</summary>
        public double OriginalFontSize { get; set; } = 0;
        public string OriginalColor { get; set; } = "#E0E0E0";

        // ---- Independent typography/style of the original line ----
        // Empty / negative sentinels inherit the translated style on migration from older configs.
        public string OriginalFontFamily { get; set; } = "";
        public string OriginalFontWeight { get; set; } = "";
        public bool OriginalItalic { get; set; } = false;
        public bool OriginalOutlineEnabled { get; set; } = true;
        public string OriginalOutlineColor { get; set; } = "";
        public double OriginalOutlineThickness { get; set; } = -1;
        public bool OriginalBackgroundEnabled { get; set; } = false;
        public string OriginalBackgroundColor { get; set; } = "#000000";
        public double OriginalBackgroundOpacity { get; set; } = 0.35;
        public double OriginalBackgroundCornerRadius { get; set; } = 4;
        public double OriginalBackgroundPaddingHorizontal { get; set; } = 6;
        public double OriginalBackgroundPaddingVertical { get; set; } = 2;
        /// <summary>Vertical gap between the translated and original blocks.</summary>
        public double OriginalGap { get; set; } = 6;
        /// <summary>Line height multiplier for multi-line translated text (0.8–2.0).</summary>
        public double LineSpacing { get; set; } = 1.0;
        /// <summary>Line height multiplier for multi-line original text (0.8–2.0).</summary>
        public double OriginalLineSpacing { get; set; } = 1.0;

        public int HoldMs { get; set; } = 3000;
        public bool FadeAnimation { get; set; } = true;
        public bool ShowStatusBadge { get; set; } = true;

        public SubtitleStyleConfig Clone() => (SubtitleStyleConfig)MemberwiseClone();

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(FontFamily)) FontFamily = "Microsoft YaHei UI";
            FontSize = Math.Clamp(FontSize, 16, 72);
            FontWeight = FontWeight is "Normal" or "SemiBold" or "Bold" ? FontWeight : "Normal";
            TextColor = SubtitleColorUtil.NormalizeHex(TextColor, "#FFFFFF");
            OutlineColor = SubtitleColorUtil.NormalizeHex(OutlineColor, "#000000");
            OutlineThickness = Math.Clamp(OutlineThickness, 0, 6);
            BackgroundColor = SubtitleColorUtil.NormalizeHex(BackgroundColor, "#000000");
            BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0, 1);
            CornerRadius = Math.Clamp(CornerRadius, 0, 24);
            PaddingHorizontal = Math.Clamp(PaddingHorizontal, 0, 40);
            PaddingVertical = Math.Clamp(PaddingVertical, 0, 30);
            HorizontalAlignment = HorizontalAlignment is "Left" or "Center" or "Right" ? HorizontalAlignment : "Center";
            MaxWidthPercent = Math.Clamp(MaxWidthPercent, 30, 100);
            MaxLines = Math.Clamp(MaxLines, 1, 4);
            Position = Position is "Top" or "Bottom" ? Position : "Bottom";
            BottomMargin = Math.Clamp(BottomMargin, 0, 600);
            TopMargin = Math.Clamp(TopMargin, 0, 600);
            SubtitleMode = SubtitleMode is "Bilingual" ? "Bilingual" : "Translated";
            OriginalPosition = OriginalPosition is "Above" ? "Above" : "Below";
            OriginalFontScale = Math.Clamp(OriginalFontScale, 0.5, 1.0);
            if (OriginalFontSize <= 0)
                OriginalFontSize = FontSize * OriginalFontScale;
            OriginalFontSize = Math.Clamp(OriginalFontSize, 10, 72);
            OriginalColor = SubtitleColorUtil.NormalizeHex(OriginalColor, "#E0E0E0");
            if (string.IsNullOrWhiteSpace(OriginalFontFamily)) OriginalFontFamily = FontFamily;
            OriginalFontWeight = OriginalFontWeight is "Normal" or "SemiBold" or "Bold" ? OriginalFontWeight : FontWeight;
            OriginalOutlineColor = SubtitleColorUtil.NormalizeHex(OriginalOutlineColor, OutlineColor);
            if (OriginalOutlineThickness < 0) OriginalOutlineThickness = OutlineThickness;
            OriginalOutlineThickness = Math.Clamp(OriginalOutlineThickness, 0, 6);
            OriginalBackgroundColor = SubtitleColorUtil.NormalizeHex(OriginalBackgroundColor, "#000000");
            OriginalBackgroundOpacity = Math.Clamp(OriginalBackgroundOpacity, 0, 1);
            OriginalBackgroundCornerRadius = Math.Clamp(OriginalBackgroundCornerRadius, 0, 24);
            OriginalBackgroundPaddingHorizontal = Math.Clamp(OriginalBackgroundPaddingHorizontal, 0, 40);
            OriginalBackgroundPaddingVertical = Math.Clamp(OriginalBackgroundPaddingVertical, 0, 30);
            OriginalGap = Math.Clamp(OriginalGap, 0, 40);
            LineSpacing = Math.Clamp(LineSpacing, 0.8, 2.0);
            OriginalLineSpacing = Math.Clamp(OriginalLineSpacing, 0.8, 2.0);
            HoldMs = Math.Clamp(HoldMs, 500, 20000);
        }
    }

    public static class SubtitleColorUtil
    {
        /// <summary>Normalizes "#RRGGBB" (or "#AARRGGBB" -> RGB part) to upper-case #RRGGBB with fallback.</summary>
        public static string NormalizeHex(string? raw, string fallback)
        {
            var s = (raw ?? "").Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
            if (s.Length == 8)
            {
                // Treat as AARRGGBB and drop alpha: background opacity is a separate setting.
                s = s.Substring(2);
            }
            if (s.Length != 6) return fallback;
            foreach (var c in s)
            {
                if (!Uri.IsHexDigit(c)) return fallback;
            }
            return "#" + s.ToUpperInvariant();
        }

        public static bool TryParseRgb(string? hex, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            var n = NormalizeHex(hex, "");
            if (n.Length != 7) return false;
            r = Convert.ToByte(n.Substring(1, 2), 16);
            g = Convert.ToByte(n.Substring(3, 2), 16);
            b = Convert.ToByte(n.Substring(5, 2), 16);
            return true;
        }

        public static System.Windows.Media.Color ToMediaColor(string? hex, byte alpha = 255)
        {
            if (!TryParseRgb(hex, out var r, out var g, out var b))
                return System.Windows.Media.Color.FromArgb(alpha, 255, 255, 255);
            return System.Windows.Media.Color.FromArgb(alpha, r, g, b);
        }
    }

    public class TranslationProviderConfig
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string PresetId { get; set; } = TranslationProviderPresets.CustomOpenAiPresetId;
        public string Name { get; set; } = "";
        public TranslationProviderKind Kind { get; set; } = TranslationProviderKind.OpenAiCompatible;
        /// <summary>Wire format used by OpenAI-compatible providers: Chat Completions, Anthropic Messages or Responses.</summary>
        public AiApiFormat ApiFormat { get; set; } = AiApiFormat.OpenAiChat;
        public bool Enabled { get; set; } = true;

        public string BaseUrl { get; set; } = "";
        /// <summary>Endpoint used for the Anthropic Messages wire format.</summary>
        public string BaseUrlAnthropic { get; set; } = "";
        /// <summary>Endpoint used for OpenAI Chat Completions and Responses formats.</summary>
        public string BaseUrlOpenAI { get; set; } = "";
        public string Model { get; set; } = "";
        public string Region { get; set; } = "";
        public string AccountId { get; set; } = "";
        public string AppId { get; set; } = "";
        public string Email { get; set; } = "";

        [JsonIgnore]
        public string ApiKey { get; set; } = "";
        public string EncryptedApiKey { get; set; } = "";
        [JsonIgnore]
        public string SecondarySecret { get; set; } = "";
        public string EncryptedSecondarySecret { get; set; } = "";

        public string SystemPrompt { get; set; } = "";
        /// <summary>Prefer SSE streaming for providers that support it (OpenAI-compatible chat endpoints).</summary>
        public bool Streaming { get; set; } = true;
        public Dictionary<string, string> ExtraHeaders { get; set; } = new Dictionary<string, string>();

        public int TimeoutMs { get; set; } = 0;
        public int Rpm { get; set; } = 0;
        public int Rpd { get; set; } = 0;
        public long MonthlyCharLimit { get; set; } = 0;

        public string ResolveApiKey()
        {
            if (!string.IsNullOrEmpty(ApiKey)) return ApiKey;
            return Services.CryptoUtil.UnprotectString(EncryptedApiKey);
        }

        public string ResolveSecondarySecret()
        {
            if (!string.IsNullOrEmpty(SecondarySecret)) return SecondarySecret;
            return Services.CryptoUtil.UnprotectString(EncryptedSecondarySecret);
        }

        /// <summary>Encrypts the plain form fields using DPAPI; blank plain fields keep the existing ciphertext.</summary>
        public void ProtectSecrets()
        {
            if (!string.IsNullOrEmpty(ApiKey))
            {
                EncryptedApiKey = Services.CryptoUtil.ProtectString(ApiKey);
                ApiKey = "";
            }
            if (!string.IsNullOrEmpty(SecondarySecret))
            {
                EncryptedSecondarySecret = Services.CryptoUtil.ProtectString(SecondarySecret);
                SecondarySecret = "";
            }
        }

        /// <summary>Returns the endpoint matching the wire format, falling back to legacy BaseUrl.</summary>
        public string ResolveBaseUrlForFormat(AiApiFormat format)
        {
            if (AiApiFormatAdapter.Normalize(format) == AiApiFormat.AnthropicMessages)
                return !string.IsNullOrWhiteSpace(BaseUrlAnthropic) ? BaseUrlAnthropic : (BaseUrl ?? "");
            return !string.IsNullOrWhiteSpace(BaseUrlOpenAI) ? BaseUrlOpenAI : (BaseUrl ?? "");
        }

        public TranslationProviderConfig Clone()
        {
            var copy = (TranslationProviderConfig)MemberwiseClone();
            copy.ExtraHeaders = ExtraHeaders != null
                ? new Dictionary<string, string>(ExtraHeaders)
                : new Dictionary<string, string>();
            return copy;
        }
    }

    public class TimeOverrideConfig
    {
        public bool Enabled { get; set; } = false;
        public string Mode { get; set; } = "time_only";
        public string Layout { get; set; } = "start_end";
        public string Encoding { get; set; } = "local";
        public string StartKey { get; set; } = "start";
        public string EndKey { get; set; } = "end";
        public string DurationKey { get; set; } = "duration";
        public string PlayseekKey { get; set; } = "playseek";
        public bool UrlEncode { get; set; } = true;
    }

    public class HttpHeaderConfig
    {
        // HTTP/HTTPS 流 Header（多行文本）
        public string Headers { get; set; } = "";
        // RTSP User-Agent
        public string RtspUserAgent { get; set; } = "";
        // RTSP 用户名
        public string RtspUser { get; set; } = "";
        // RTSP 密码（加密存储）
        public string EncryptedRtspPassword { get; set; } = "";
        // RTSP 传输模式：tcp/udp/http
        public string RtspTransport { get; set; } = "tcp";
        // rtp2httpd：请求里带 "TZ/UTC+N" 标记时，代理按其时区解释 epg/playseek 时间（缺省按 UTC）
        public bool Rtp2httpdTimezoneEnabled { get; set; } = false;
        public double Rtp2httpdTimezoneOffsetHours { get; set; } = 8;
        // rtp2httpd：自定义 User-Agent（留空=浏览器 UA，并按上面的开关追加时区标记）
        public string Rtp2httpdUserAgent { get; set; } = "";
        // 附加到播放/回看地址的查询参数，例如 rtp2httpd 的 r2h-seek-mode=range(UTC+8/3600)
        public string ExtraPlaybackQuery { get; set; } = "";
        // 允许无效/自签名证书（默认关闭：开启后所有 https 下载都不再校验证书）
        public bool AllowInvalidCertificates { get; set; } = false;
    }
    
    public class ScheduledReminder
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string ChannelId { get; set; } = "";
        public string ChannelName { get; set; } = "";
        public string ChannelLogo { get; set; } = "";
        public DateTime StartAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime EndTimeUtc { get; set; } = DateTime.UtcNow.AddHours(1);
        public int PreAlertSeconds { get; set; } = 0;
        public string Action { get; set; } = "notify";
        public string? PlayMode { get; set; } = "default";
        public bool Enabled { get; set; } = true;
        public bool Completed { get; set; } = false;
        public string Note { get; set; } = "";
        public string? RecordMode { get; set; }
        public int? RecordDurationMin { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Selected { get; set; } = false;
    }
}
