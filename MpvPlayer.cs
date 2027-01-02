using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using LibmpvIptvClient.Diagnostics;
using LibmpvIptvClient.Helpers;
using LibmpvIptvClient.Architecture.Application.Player;
using LibmpvIptvClient.Services.Vod;
using System.Globalization;

namespace LibmpvIptvClient
{
    public partial class MpvInterop : IDisposable
    {
        IntPtr _handle = IntPtr.Zero;
        PlaybackSettings _settings = AppSettings.Current;
        private bool _recordingMode = false;
        private bool _audioFilterChainActive = false;
        private string _appliedAudioFilterChain = "";
        private PlaybackBufferMode _bufferMode = PlaybackBufferMode.Live;
        private PlaybackPhase _phase = PlaybackPhase.Playing;
        private bool _recoveringPhaseRequested;
        private string? _probeOverrideSize;
        private string? _probeOverrideAnalyze;
        // Last successfully applied http-proxy value; empty means direct playback.
        private string _activePlaybackProxy = "";
        private bool _browsePreviewMode = false;
        private bool _browseVideoPreviewMode = false;
        private bool _browseVideoPlaybackQuality = false;
        private bool _browsePreviewAudioEnabled = false;
        private bool _browsePreviewAudioOnly = false;
        private bool _multiScreenMode = false;
        private bool _mpvDebugLogFileActive;

        /// <summary>Labels this instance's debug log; a playback log can then be told apart from a test/probe one.</summary>
        private readonly string _logTag;

        /// <summary>Serial number inside this process, so two instances started in the same second stay separate.</summary>
        private static int _logSequence;

        /// <param name="logTag">Short label for the mpv debug log file name (main / test-rtsp / probe / multi).</param>
        public MpvInterop(string logTag = "player")
        {
            _logTag = string.IsNullOrWhiteSpace(logTag) ? "player" : logTag;
        }
        // URL of the playlist entry mpv currently prefetches (immediate next entry).
        private string? _prefetchedNextUrl;
        // URL of the entry currently playing, so a prefetched neighbour cannot leave its cache
        // profile or protocol tuning behind on the active session.
        private string _activeLoadUrl = "";
        // Exact mpv paths (post auth/percent-encoding) of the active entry and the appended
        // prefetched neighbours, used to detect an unintended playlist advance.
        private string _activeMpvPath = "";
        private readonly System.Collections.Generic.List<string> _prefetchedNeighborMpvPaths = new();
        public void SetRecordingMode(bool recording) { _recordingMode = recording; }

        /// <summary>
        /// Live, replay, timeshift and VOD need different mpv cache profiles. Live must never pause on
        /// a cache underrun (a gap becomes a frozen frame); archive/VOD buffer generously so a slow
        /// source shows a buffering state instead of black video + audio. Applied on the next load.
        /// </summary>
        public void SetPlaybackBufferMode(PlaybackBufferMode mode) { _bufferMode = mode; }

        /// <summary>
        /// Updates the opt-in cache phase. Re-applies the active profile immediately when the
        /// overlay is enabled; when disabled this only records the phase and changes nothing.
        /// </summary>
        public void SetPlaybackPhase(PlaybackPhase phase)
        {
            // Recovering is a one-shot marker for the next recovery load (archive retry / auto-degrade);
            // it must not re-apply the overlay to the failing stream that is about to be replaced.
            if (phase == PlaybackPhase.Recovering)
            {
                _recoveringPhaseRequested = _settings?.Optimizations?.EnableCachePhaseOverlay == true;
                _phase = phase;
                return;
            }
            _recoveringPhaseRequested = false;
            if (_phase == phase) return;
            _phase = phase;
            if (_settings?.Optimizations?.EnableCachePhaseOverlay != true) return;
            if (_handle == IntPtr.Zero || string.IsNullOrWhiteSpace(_activeLoadUrl)) return;
            try
            {
                ApplyCacheProfileForLoad(log: false, url: _activeLoadUrl);
                Logger.Debug($"[Player] 按态缓存切换 phase={phase} url={LogRedactor.Redact(_activeLoadUrl)}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 按态缓存切换失败 phase={phase}: {ex.Message}");
            }
        }

        /// <summary>Overrides lavf probe values for the next load only (no-audio recovery).</summary>
        public void SetProbeOverride(string? probeSize, string? analyzeDuration)
        {
            _probeOverrideSize = string.IsNullOrWhiteSpace(probeSize) ? null : probeSize!.Trim();
            _probeOverrideAnalyze = string.IsNullOrWhiteSpace(analyzeDuration) ? null : analyzeDuration!.Trim();
        }

        void ApplyPendingProbeOverride()
        {
            if (_probeOverrideSize == null && _probeOverrideAnalyze == null) return;
            if (_probeOverrideSize != null) SetString("demuxer-lavf-probesize", _probeOverrideSize);
            if (_probeOverrideAnalyze != null) SetString("demuxer-lavf-analyzeduration", _probeOverrideAnalyze);
            _probeOverrideSize = null;
            _probeOverrideAnalyze = null;
        }

        /// <summary>Compatibility shim for callers that only distinguish VOD from live playback.</summary>
        public void SetVodMode(bool vod)
        {
            _bufferMode = vod ? PlaybackBufferMode.Vod : PlaybackBufferMode.Live;
        }
        public void Create()
        {
            if (_handle != IntPtr.Zero) return;
            _handle = mpv_create();
        }
        public void SetSettings(PlaybackSettings s) { _settings = s; }

        /// <summary>
        /// Mirrors mpv's own log into a file when the debug mode is on, so a stream that never starts can
        /// be diagnosed from the FFmpeg/demuxer messages (which player-side log lines cannot show). Must run
        /// before mpv_initialize: log-file/msg-level are start-up options.
        ///
        /// Every instance writes to its own file: they used to share "mpv-yyyyMMdd.log", and opening that
        /// path truncates it, so a settings test player or a duration probe discarded the main player's log -
        /// precisely the session needed to explain an archive that never shows a picture.
        /// </summary>
        void EnableDebugLogIfRequested()
        {
            try
            {
                if (!Logger.IsLevelEnabled(LogLevel.Debug)) return;

                var dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                System.IO.Directory.CreateDirectory(dir);
                var seq = System.Threading.Interlocked.Increment(ref _logSequence);
                var path = BuildDebugLogPath(dir, _logTag, DateTime.Now, seq);

                var rc = mpv_set_option_string(_handle, "log-file", path);
                if (rc < 0)
                {
                    Logger.Warn($"[Player] 无法启用 mpv 日志文件 (rc={rc})");
                    return;
                }
                _mpvDebugLogFileActive = true;

                // Verbose everywhere except the video/filter/audio plumbing, whose SPIR-V and filter-graph
                // dumps are megabytes of noise and hide the RTSP/FFmpeg lines this log exists for.
                mpv_set_option_string(_handle, "msg-level", "all=v,vo=warn,vf=warn,af=warn,ao=warn,osd=warn");
                PruneMpvLogs(dir);
                Logger.Info($"[Player] 调试日志已开启: {path}（反馈播放问题时请附上 logs 下最新的 mpv-*.log 与 SrcBox-*.log）");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 调试日志设置失败: {ex.Message}");
            }
        }

        /// <summary>
        /// One file per instance: a shared name meant the last instance to start truncated whatever the
        /// others had already written, and the log of the playback under investigation was the one lost.
        /// </summary>
        internal static string BuildDebugLogPath(string dir, string logTag, DateTime now, int sequence)
            => System.IO.Path.Combine(dir, $"mpv-{now:yyyyMMdd-HHmmss}-{logTag}-{sequence}.log");

        /// <summary>Verbose mpv logs add up fast; keep only the newest handful of them.</summary>
        internal static void PruneMpvLogs(string dir, int keep = 12)
        {
            try
            {
                var stale = System.IO.Directory.GetFiles(dir, "mpv-*.log")
                    .Select(f => new System.IO.FileInfo(f))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(keep);
                foreach (var file in stale)
                {
                    try { file.Delete(); } catch { }
                }
            }
            catch { }
        }
        public void Initialize()
        {
            EnableDebugLogIfRequested();
            var initRc = mpv_initialize(_handle);
            if (initRc < 0)
                Logger.Error($"[Player] mpv 初始化失败 rc={initRc}");
            SetFlag("keep-open", true);
            SetFlag("idle", true);
            // Prevent playback from pausing during buffering (both initial and ongoing)
            SetString("cache-pause", "no");
            SetString("cache-pause-initial", "no");
            SetString("ytdl", "no");
            SetString("hwdec", _settings.Decoder ?? "auto");
            SetString("gpu-api", "d3d11");
            // Leave two cores for the UI/compositor and other player instances (background
            // recording, probe) instead of letting decoding starve the rest of the app.
            var threads = Math.Clamp(Environment.ProcessorCount - 2, 2, 8);
            SetString("vd-lavc-threads", threads.ToString(System.Globalization.CultureInfo.InvariantCulture));
            // 确保音频输出正常
            SetString("mute", "no");
            SetString("audio", "auto");
            SetString("audio-device", "auto");
            SetString("ad-lavc-threads", Math.Min(16, threads).ToString(System.Globalization.CultureInfo.InvariantCulture));
            SetString("audio-channels", "stereo");
            // 注：5.1→stereo 的下混由上面的 audio-channels=stereo 完成；本版 libmpv-2.dll 的
            // audio-normalize-downmix 默认为 no（实测下混不会额外衰减），无需再设 ad-lavc-downmix。
            SetString("audio-pitch-correction", "yes");
            
            // 设置全局通用 User-Agent，解决部分源因空 UA 拒绝访问的问题
            SetString("user-agent", BuildUserAgent());
            // 忽略 HTTPS 证书错误，解决部分自签名源无法播放的问题
            SetString("tls-verify", "no");
            // 用户语言偏好与网络超时
            if (!string.IsNullOrWhiteSpace(_settings.Alang)) SetString("alang", _settings.Alang);
            if (!string.IsNullOrWhiteSpace(_settings.Slang)) SetString("slang", _settings.Slang);
            if (_settings.MpvNetworkTimeoutSec > 0) SetString("network-timeout", _settings.MpvNetworkTimeoutSec.ToString(System.Globalization.CultureInfo.InvariantCulture));


            // 反交错（针对 1080i/720i 隔行流）
            // 在 Initialize 阶段设置，对后续所有 loadfile 自动生效
            try
            {
                var diMode = string.IsNullOrWhiteSpace(_settings.Deinterlace) ? "no" : _settings.Deinterlace;
                SetString("deinterlace", diMode);
                if (!string.Equals(diMode, "no", StringComparison.OrdinalIgnoreCase))
                {
                    var diParity = string.IsNullOrWhiteSpace(_settings.DeinterlaceFieldParity) ? "auto" : _settings.DeinterlaceFieldParity;
                    SetString("deinterlace-field-parity", diParity);
                    var diAlgo = string.IsNullOrWhiteSpace(_settings.DeinterlaceAlgorithm) ? "yadif" : _settings.DeinterlaceAlgorithm;
                    if (!string.Equals(diAlgo, "none", StringComparison.OrdinalIgnoreCase))
                    {
                        // yadif=mode=1: 无延迟；bwdif=mode=1: 无延迟
                        SetString("vf", $"{diAlgo}=mode=1");
                    }
                }

            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 反交错设置失败: {ex.Message}");
            }

            // 音频设置
            try
            {
                // volume: mpv 以 100 为 0 dB(unity)，低于 100 按立方曲线衰减
                var initVolume = Math.Max(0, Math.Min(100, _settings.Volume));
                SetString("volume", initVolume.ToString(CultureInfo.InvariantCulture));
                ApplyAudioSettings();
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 音频设置失败: {ex.Message}");
            }

            var initDiMode = string.IsNullOrWhiteSpace(_settings.Deinterlace) ? "no" : _settings.Deinterlace;
            Logger.Debug($"[Player] 初始化参数 alang={_settings.Alang} slang={_settings.Slang} di={initDiMode} gain={VolumeMath.GainDb(_settings.VolumeGain, _settings.VolumeMax).ToString("0.00", CultureInfo.InvariantCulture)}dB");
            ApplyBrowsePreviewOverrides();
            ApplyMultiScreenOverrides();
        }

        /// <summary>
        /// Starts a sink-less mpv for background stream recording. It has no window, audio device
        /// or overlays, so recording does not depend on the main player or the selected channel.
        /// Null outputs discard decoded frames while the demuxer feeds stream-record.
        /// </summary>
        public void InitializeHeadlessRecording()
        {
            EnableDebugLogIfRequested();
            // Select the recording cache profile on every load; only the demuxer and record sink run.
            _recordingMode = true;
            // Track selection and sinks are start-up options; disabling them after initialize can
            // still leave a decoder or audio device created for the first file.
            mpv_set_option_string(_handle, "vo", "null");
            mpv_set_option_string(_handle, "ao", "null");
            // Keep media tracks selected: with both vid=no and aid=no mpv never pulls packets
            // from the demuxer, so stream-record stays empty. The null outputs discard decoded
            // frames; the separate mpv instance still has no window and no audio device.
            mpv_set_option_string(_handle, "sid", "no");
            mpv_set_option_string(_handle, "audio-display", "no");
            mpv_set_option_string(_handle, "osc", "no");
            mpv_set_option_string(_handle, "osd-level", "0");
            mpv_set_option_string(_handle, "terminal", "no");
            mpv_set_option_string(_handle, "input-terminal", "no");
            mpv_set_option_string(_handle, "input-default-bindings", "no");
            mpv_set_option_string(_handle, "input-vo-keyboard", "no");
            var initRc = mpv_initialize(_handle);
            if (initRc < 0)
                Logger.Error($"[Player] 后台录制 mpv 初始化失败 rc={initRc}");
            SetFlag("keep-open", true);
            SetFlag("idle", true);
            SetString("cache-pause", "no");
            SetString("cache-pause-initial", "no");
            SetString("ytdl", "no");
            SetString("user-agent", BuildUserAgent());
            SetString("tls-verify", "no");
            if (!string.IsNullOrWhiteSpace(_settings.Alang)) SetString("alang", _settings.Alang);
            if (!string.IsNullOrWhiteSpace(_settings.Slang)) SetString("slang", _settings.Slang);
            if (_settings.MpvNetworkTimeoutSec > 0)
                SetString("network-timeout", _settings.MpvNetworkTimeoutSec.ToString(CultureInfo.InvariantCulture));
            Logger.Debug("[Player] 后台录制 mpv 已初始化 vo=null ao=null video/audioDecoding=enabled sid=no");
        }

        /// <summary>
        /// Applies the audio properties that can change at runtime: the gain (user gain plus the headroom the
        /// "最大音量" ceiling unlocks), the ceiling itself and the audio delay. mpv's "volume" stays at 100 =
        /// unity, so any loudness above the source level has to come from "volume-gain".
        /// </summary>
        public void ApplyAudioSettings()
        {
            try
            {
                var gain = VolumeMath.GainDb(_settings.VolumeGain, _settings.VolumeMax);
                // libmpv defaults to volume-gain -96..+12 dB and rejects values outside that range.
                // Widen the runtime range first so every value permitted by the UI is actually applied.
                SetString("volume-gain-max", VolumeMath.MpvGainMaxDb.ToString(CultureInfo.InvariantCulture));
                SetString("volume-gain-min", VolumeMath.MpvGainMinDb.ToString(CultureInfo.InvariantCulture));
                // volume-max: 最大音量 (%), 100 ~ 1000 (kept as the final soft limiter in both paths)
                var volMax = Math.Max(100, Math.Min(1000, _settings.VolumeMax));
                SetString("volume-max", volMax.ToString(CultureInfo.InvariantCulture));

                // Opt-in CAP-AUDIO-CHAIN (default off): move the gain into the af chain so the
                // alimiter sits after it (R-12). Off keeps the exact legacy volume-gain path.
                if (AudioFilterChain.IsEnabled(_settings))
                {
                    var chain = AudioFilterChain.Build(gain);
                    // Only rebuild the graph when the chain actually changes; dragging the volume
                    // slider must not recreate an identical af graph on every tick.
                    if (_audioFilterChainActive && string.Equals(_appliedAudioFilterChain, chain, StringComparison.Ordinal))
                    {
                        SetString("volume-gain", "0");
                    }
                    else
                    {
                        SetString("af", chain);
                        var readback = GetString("af");
                        if (AudioFilterChain.VerifyApplied(readback))
                        {
                            SetString("volume-gain", "0");
                            Logger.Info($"[Player] 音频限幅链已启用 gain={gain.ToString("0.00", CultureInfo.InvariantCulture)}dB chain={chain}");
                            _appliedAudioFilterChain = chain;
                            _audioFilterChainActive = true;
                        }
                        else
                        {
                            // R-12: never leave a half-built chain behind; fall back to the legacy path.
                            SetString("af", "");
                            SetString("volume-gain", gain.ToString(CultureInfo.InvariantCulture));
                            _appliedAudioFilterChain = "";
                            _audioFilterChainActive = false;
                            Logger.Warn($"[Player] 音频限幅链不可用，已回退 volume-gain（af=[{readback ?? ""}]）");
                        }
                    }
                }
                else
                {
                    if (_audioFilterChainActive || _appliedAudioFilterChain.Length > 0)
                    {
                        SetString("af", "");
                        _appliedAudioFilterChain = "";
                        _audioFilterChainActive = false;
                    }
                    SetString("volume-gain", gain.ToString(CultureInfo.InvariantCulture));
                }

                // audio-delay: 音频延迟 (秒), -100 ~ 100
                var delay = Math.Max(-100.0, Math.Min(100.0, _settings.AudioDelay));
                SetString("audio-delay", delay.ToString(CultureInfo.InvariantCulture));
                Logger.Debug($"[Player] 音频参数 gain={gain.ToString("0.00", CultureInfo.InvariantCulture)}dB volume-max={volMax}% delay={delay.ToString(CultureInfo.InvariantCulture)}s afChain={_audioFilterChainActive}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 音频参数应用失败: {ex.Message}");
            }
        }

        public void SetSpeed(double speed)
        {
            SetDouble("speed", speed);
        }
        public void SetHwdec(string hwdec)
        {
            try
            {
                SetString("hwdec", hwdec ?? "auto");
                Logger.Debug($"[Player] hwdec 已切换 hwdec={hwdec}");
            }
            catch (Exception ex)
            {
                Logger.Error($"[Player] 设置 hwdec 失败: {ex.Message}");
            }
        }
        public void SetWid(IntPtr hwnd)
        {
            if (_handle == IntPtr.Zero) return;
            var prop = "wid";
            var val = BitConverter.GetBytes(hwnd.ToInt64());
            mpv_set_property(_handle, prop, mpv_format.MPV_FORMAT_INT64, val);
        }
        void SetFlag(string name, bool value)
        {
            if (_handle == IntPtr.Zero) return;
            var data = BitConverter.GetBytes(value ? 1 : 0);
            mpv_set_property(_handle, name, mpv_format.MPV_FORMAT_FLAG, data);
        }
        public void Mute(bool mute)
        {
            SetFlag("mute", mute);
        }
        public void SetString(string name, string value)
        {
            if (_handle == IntPtr.Zero) return;
            var rc = mpv_set_property_string(_handle, name, value);
            if (rc < 0)
            {
                // Silent failures used to hide broken properties (e.g. options missing from this build).
                Logger.Warn($"[Player] 设置 {name}={value} 失败 (rc={rc})");
            }
        }

        /// <summary>
        /// User agent for HTTP based streams. rtp2httpd reads a "TZ/UTC+N" marker from the request to
        /// decide which timezone its epg/playseek times are expressed in (without it UTC is assumed), so
        /// the marker is appended to the browser user agent unless a custom one is configured.
        /// </summary>
        string BuildUserAgent()
        {
            const string browserUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
            try
            {
                var headers = _settings?.HttpHeaders;
                if (headers == null) return browserUa;
                if (!string.IsNullOrWhiteSpace(headers.Rtp2httpdUserAgent)) return headers.Rtp2httpdUserAgent.Trim();
                if (!headers.Rtp2httpdTimezoneEnabled) return browserUa;

                var hours = headers.Rtp2httpdTimezoneOffsetHours;
                var text = System.Math.Abs(hours - System.Math.Round(hours)) < 0.001
                    ? ((int)System.Math.Round(hours)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : hours.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

                return $"{browserUa} TZ/UTC{(hours < 0 ? "-" : "+")}{text}";
            }
            catch { return browserUa; }
        }
        public void SetOptionString(string name, string value)
        {
            if (_handle == IntPtr.Zero) return;
            mpv_set_property_string(_handle, name, value);
        }
        public void SetPropertyString(string name, string value)
        {
            if (_handle == IntPtr.Zero) return;
            mpv_set_property_string(_handle, name, value);
        }
        void SetupProtocolOptions(string url)
        {
            var u = url.ToLowerInvariant();

            // 1. RTSP Special Handling
            if (u.StartsWith("rtsp://"))
            {
                var headers = _settings.HttpHeaders;

                // RTSP 传输模式（默认 TCP）
                SetString("rtsp-transport", string.IsNullOrWhiteSpace(headers?.RtspTransport) ? "tcp" : headers.RtspTransport);

                // RTSP User-Agent（使用自定义或默认）
                var rtspUa = string.IsNullOrWhiteSpace(headers?.RtspUserAgent) ? "VLC/3.0.18Libmpv" : headers.RtspUserAgent;
                SetString("user-agent", rtspUa);

                // RTSP 认证：随包 libmpv-2.dll 没有 rtsp-user / rtsp-password 属性，写入会静默失败。
                // 凭据改由 WithRtspCredentials 在 loadfile 前注入 URL（rtsp://user:pass@host/...）。
                if (!string.IsNullOrWhiteSpace(headers?.RtspUser))
                    Logger.Debug("[Player] RTSP 凭据将注入到播放地址");

                // Enable cache for RTSP to allow smoother playback
                SetString("cache", _settings.CacheSecs > 0 ? "yes" : "no");
                if (_settings.CacheSecs > 0)
                    SetString("cache-secs", _settings.CacheSecs.ToString(System.Globalization.CultureInfo.InvariantCulture));
                // RTSP doesn't need forced demuxer, let ffmpeg handle it
                SetString("demuxer-lavf-format", "");
                SetString("demuxer-lavf-probesize", "32"); // Fast probe
                SetString("demuxer-lavf-analyzeduration", "0");

                return;
            }

            // 2. RTP Direct Address Handling (rtp://@host:port)
            if (u.StartsWith("rtp://"))
            {
                // RTP uses MPEG-TS demuxer via lavf to receive RTP packets over UDP
                SetString("demuxer", "lavf");
                SetString("demuxer-lavf-format", "mpegts");
                SetString("demuxer-lavf-probesize", "32"); // Minimal probe for fast first frame
                SetString("demuxer-lavf-analyzeduration", "0"); // Disable analysis duration
                // demuxer-lavf-timeout / rtp-max-dropout / rtp-max-misorder 在该 DLL 中都不存在（写入静默失败）：
                // 源超时改用真实存在的 network-timeout（秒），RTP 的抗丢包与乱序交给 ffmpeg 默认值。
                if (_settings.SourceTimeoutSec > 0)
                    SetString("network-timeout", _settings.SourceTimeoutSec.ToString(CultureInfo.InvariantCulture));

                if (_settings.EnableUdpOptimization)
                {
                    // Optimization mode: larger cache, longer timeout for stability
                    SetString("cache", "yes");
                    SetString("cache-secs", "12");
                    SetString("demuxer-max-back-bytes", "256MiB");
                    SetString("demuxer-lavf-buffersize", "256000");
                }
                else
                {
                    // Low-latency mode
                    SetString("cache", "yes");
                    SetString("cache-secs", _settings.CacheSecs > 0 ? _settings.CacheSecs.ToString(CultureInfo.InvariantCulture) : "5");
                    SetString("demuxer-max-back-bytes", "128MiB");
                }

                Logger.Debug($"[Player] RTP 直连地址 udpOptimization={_settings.EnableUdpOptimization}");
                return;
            }

            // 3. TS / MPEG-TS / UDP Handling
            var looksTs = MpegTsProbeRules.IsMpegTsUrl(u);
            if (looksTs)
            {
                SetString("demuxer", "lavf");
                SetString("demuxer-lavf-format", "mpegts");
                // Probe budgets are delegated to MpegTsProbeRules: recording keeps 5MB/1s for valid
                // headers, LAN/realtime VOD TS uses 32KB/0.2s for snappy episode switches, public VOD
                // TS keeps 256KB/1.0s for full track detection, and live keeps 32B/0s low latency.
                var probe = MpegTsProbeRules.Resolve(url, _bufferMode, _recordingMode);
                SetString("demuxer-lavf-probesize", probe.ProbeSize);
                SetString("demuxer-lavf-analyzeduration", probe.AnalyzeDuration);
                SetString("demuxer-lavf-buffersize", "128000"); // 减小缓冲区
                if (u.StartsWith("udp://"))
                {
                    // 改为开启缓存以支持录制，通过 cache-secs 控制延迟
                    SetString("cache", "yes");
                    SetString("cache-secs", _settings.CacheSecs > 0 ? _settings.CacheSecs.ToString(System.Globalization.CultureInfo.InvariantCulture) : "10");
                    SetString("demuxer-max-back-bytes", "128MiB"); // 允许回溯

                }
                else
                {
                    SetString("cache", _settings.CacheSecs > 0 ? "yes" : "no");
                    if (_settings.CacheSecs > 0)
                        SetString("cache-secs", _settings.CacheSecs.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    SetString("demuxer-max-bytes", $"{_settings.DemuxerMaxBytesMiB}MiB");
                    SetString("demuxer-max-back-bytes", $"{_settings.DemuxerMaxBackBytesMiB}MiB");

                }
            }
            else
            {
                // 清空强制格式，恢复自动探测
                SetString("demuxer-lavf-format", "");

                if (_recordingMode)
                {
                    // 录制模式：使用大缓存以支持 stream-record
                    SetString("cache", "yes");
                    SetString("demuxer-max-bytes", "512MiB");
                    SetString("demuxer-max-back-bytes", "256MiB");
                    SetString("force-seekable", "yes");
                    SetString("demuxer-readahead-secs", "60");
                    SetString("demuxer-cache-wait", "no");
                }
                else
                {
                    // 纯播放模式：使用小缓存，避免内存增长
                    SetString("cache", _settings.CacheSecs > 0 ? "yes" : "no");
                    if (_settings.CacheSecs > 0)
                        SetString("cache-secs", _settings.CacheSecs.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    SetString("demuxer-max-bytes", $"{_settings.DemuxerMaxBytesMiB}MiB");
                    SetString("demuxer-max-back-bytes", $"{_settings.DemuxerMaxBackBytesMiB}MiB");
                }
            }

            // 4. HTTP/HTTPS 自定义 Header（适用于所有 HTTP 流）
            if ((u.StartsWith("http://") || u.StartsWith("https://")) && !string.IsNullOrWhiteSpace(_settings.HttpHeaders?.Headers))
            {
                // mpv 格式：每行用 \n 分隔
                var headers = _settings.HttpHeaders.Headers.Replace("\r\n", "\n").Replace("\n", "\\n");
                SetString("http-header-fields", headers);

            }
            // 3. HLS 自适应（仅在启用时）
            if (_settings.EnableProtocolAdaptive && (u.Contains(".m3u8") || u.Contains("format=hls")))
            {
                if (_settings.HlsStartAtLiveEdge)
                {
                    // hls-playlist-start 在该 DLL 中不存在；贴近直播边缘用较小的预读实现。
                    var readahead = _settings.HlsReadaheadSecs > 0 ? _settings.HlsReadaheadSecs : 3;
                    SetString("demuxer-readahead-secs", readahead.ToString(CultureInfo.InvariantCulture));
                }
                if (_settings.HlsReadaheadSecs > 0)
                    SetString("demuxer-readahead-secs", _settings.HlsReadaheadSecs.ToString(CultureInfo.InvariantCulture));
            }

            var proto = u.StartsWith("rtsp://") ? "RTSP" :
                        u.StartsWith("rtp://") ? "RTP" :
                        u.StartsWith("udp://") ? "UDP" :
                        looksTs ? "TS" :
                        u.Contains(".m3u8") ? "HLS" : "HTTP";
            Logger.Debug($"[Player] 协议参数 proto={proto} cache={_settings.CacheSecs > 0}");
        }

        /// <summary>
        /// Restores mpv's defaults for buffering-related options before every load. Without this a
        /// previous VOD load leaves cache-pause, a 30s readahead and a network timeout behind, which
        /// then changes how the next live channel (or a prefetched playlist entry) buffers.
        /// </summary>
        void ResetBufferingOverrides()
        {
            SetString("cache-pause", "no");
            SetString("cache-pause-initial", "no");
            SetString("cache-pause-wait", "1");
            SetString("demuxer-readahead-secs", "1");
            SetString("network-timeout", "0");
            SetString("demuxer-lavf-probesize", "5000000");
            SetString("demuxer-lavf-analyzeduration", "0");
            // Live playback enables force-seekable=yes on the shared mpv handle; clear it for VOD
            // so mpv reports the true seekable/partially-seekable state of HTTP-TS streams.
            if (_bufferMode == PlaybackBufferMode.Vod)
                SetString("force-seekable", "no");
        }

        /// <summary>
        /// Applies mpv's HTTP proxy for one VOD-only load. Every other load clears it, so a previous
        /// VOD episode can never leak its proxy settings into live, replay, timeshift or recordings.
        /// </summary>
        void ApplyPlaybackProxy(string? proxyUrl)
        {
            var value = "";
            if (!string.IsNullOrWhiteSpace(proxyUrl))
            {
                if (VodPlaybackProxy.TryNormalize(proxyUrl, out var normalized))
                    value = normalized;
                else
                    Logger.Warn("[Vod] 点播代理地址格式无效，仅支持 http://[用户名:密码@]主机:端口");
            }

            if (value.Length == 0)
            {
                if (_activePlaybackProxy.Length == 0) return;
                var clearRc = mpv_set_property_string(_handle, "http-proxy", "");
                if (clearRc < 0)
                {
                    Logger.Warn($"[Vod] 无法关闭点播代理 (rc={clearRc})");
                    return;
                }
                _activePlaybackProxy = "";
                Logger.Info("[Vod] 当前播放直连（点播代理未启用）");
                return;
            }

            if (string.Equals(_activePlaybackProxy, value, StringComparison.Ordinal)) return;
            var display = VodPlaybackProxy.Describe(value);
            var rc = mpv_set_property_string(_handle, "http-proxy", value);
            if (rc < 0)
            {
                Logger.Warn($"[Vod] 无法启用点播代理 {display} (rc={rc})");
                if (_activePlaybackProxy.Length > 0)
                {
                    mpv_set_property_string(_handle, "http-proxy", "");
                    _activePlaybackProxy = "";
                }
                return;
            }
            _activePlaybackProxy = value;
            Logger.Info($"[Vod] 点播播放代理已启用: {display}");
        }

        static bool IsMpegTsUrl(string? url) => MpegTsProbeRules.IsMpegTsUrl(url);

        /// <summary>
        /// Applies the resolved cache profile for the active <see cref="_bufferMode"/>. This runs after
        /// <see cref="SetupProtocolOptions"/> so the profile's cache budget wins over the legacy
        /// protocol branches, while protocol-only tuning (headers, HLS readahead) is preserved.
        /// </summary>
        PlaybackCacheProfile ApplyCacheProfileForLoad(bool log, string? url = null)
        {
            var profile = PlaybackCacheProfiles.For(
                _bufferMode,
                _settings ?? AppSettings.Current,
                _recordingMode && _bufferMode == PlaybackBufferMode.Live,
                _phase);
            foreach (var kv in profile.ToMpvProperties())
                SetString(kv.Key, kv.Value);
            // Live-paced MPEG-TS VOD streams (e.g. IPTV RTSP-over-HTTP via rtp2httpd) arrive at
            // strictly 1.0x real-time, so cache-pause=yes turns normal sub-second keyframe jitter
            // into a 1s stall + buffering banner. Keep the VOD cache budget, match Live TS pacing.
            if (_bufferMode == PlaybackBufferMode.Vod && IsMpegTsUrl(url))
                SetString("cache-pause", "no");
            if (log)
            {
                var phaseSuffix = _settings?.Optimizations?.EnableCachePhaseOverlay == true && _phase != PlaybackPhase.Playing
                    ? $" phase={_phase}"
                    : "";
                Logger.Debug($"[Player] 加载缓存策略 - {profile.Describe()}{phaseSuffix}");
            }
            else
                Logger.Debug($"[Player] 恢复当前播放缓存策略 - {profile.Describe()}");
            return profile;
        }
        /// <summary>
        /// Raises the VOD demuxer budget once mpv reports a 4K/high-bitrate stream. Safe to call on
        /// a non-VOD load: it only touches VOD cache properties while a VOD session is active.
        /// </summary>
        public void ApplyVodHeavyBufferTier()
        {
            if (_bufferMode != PlaybackBufferMode.Vod || _handle == IntPtr.Zero) return;
            try
            {
                SetString("demuxer-max-bytes", PlaybackCacheProfiles.VodHighMaxBytes);
                SetString("demuxer-max-back-bytes", PlaybackCacheProfiles.VodHighBackBytes);
                SetString("demuxer-readahead-secs", PlaybackCacheProfiles.VodHighReadaheadSecs.ToString("0.###", CultureInfo.InvariantCulture));
                Logger.Debug("[Player] VOD 高码率档位已启用 (4K/high bitrate)");
            }
            catch { }
        }

        public string? GetString(string name)
        {
            if (_handle == IntPtr.Zero) return null;
            var p = mpv_get_property_string(_handle, name);
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUTF8(p); }
            finally { mpv_free(p); }
        }
        public int? GetInt(string name)
        {
            var s = GetString(name);
            if (int.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) return v;
            return null;
        }
        public double? GetDouble(string name)
        {
            var s = GetString(name);
            if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) return v;
            return null;
        }

        /// <summary>
        /// mpv's own log-file bypasses the managed logger. Before a credentialed URL reaches mpv,
        /// stop that raw sink for this instance so request query strings cannot be persisted there.
        /// </summary>
        bool DisableRawDebugLogForCredentialedUrl(string? url, string? playbackProxy = null)
        {
            if (!_mpvDebugLogFileActive) return true;
            var proxyHasCredentials = VodPlaybackProxy.TryNormalize(playbackProxy, out var normalizedProxy) &&
                Uri.TryCreate(normalizedProxy, UriKind.Absolute, out var proxyUri) &&
                !string.IsNullOrEmpty(proxyUri.UserInfo);
            var urlHasCredentials = !string.IsNullOrEmpty(url) &&
                (url.Contains("r2h-token=", StringComparison.OrdinalIgnoreCase) ||
                 url.Contains("admin_token=", StringComparison.OrdinalIgnoreCase));
            if (!proxyHasCredentials && !urlHasCredentials) return true;
            try
            {
                // "no" is a relative file name to mpv, not a disable switch. Only empty clears log-file.
                var rc = mpv_set_option_string(_handle, "log-file", "");
                if (rc < 0 || !string.IsNullOrEmpty(GetString("log-file")))
                    throw new InvalidOperationException("mpv did not clear log-file");
                _mpvDebugLogFileActive = false;
                Logger.Info(proxyHasCredentials
                    ? "[Player] 点播代理凭据已改用脱敏日志，mpv 原始调试日志已关闭"
                    : "[Player] 凭据播放 URL 已改用脱敏日志，mpv 原始调试日志已关闭");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn("[Player] 无法关闭原始调试日志，已阻止凭据播放: " + ex.GetType().Name);
                return false;
            }
        }

        public void LoadFile(string url)
        {
            LoadFileCore(url, null);
        }

        /// <summary>Loads a VOD episode with an optional HTTP proxy. Passing null keeps it direct.</summary>
        public void LoadVodFile(string url, string? proxyUrl)
        {
            LoadFileCore(url, proxyUrl);
        }

        /// <summary>
        /// Phase assigned at load time for the opt-in cache overlay. A pending probe override means
        /// this load is a no-audio recovery reload (Probing); every other load starts at Opening.
        /// </summary>
        internal static PlaybackPhase ResolveLoadPhase(bool overlayEnabled, bool probeOverridePending, bool recoveringPending = false)
        {
            if (!overlayEnabled) return PlaybackPhase.Playing;
            if (probeOverridePending) return PlaybackPhase.Probing;
            return recoveringPending ? PlaybackPhase.Recovering : PlaybackPhase.Opening;
        }

        void LoadFileCore(string url, string? proxyUrl)
        {
            if (_handle == IntPtr.Zero) return;
            if (!DisableRawDebugLogForCredentialedUrl(url, proxyUrl)) return;
            _phase = ResolveLoadPhase(
                _settings?.Optimizations?.EnableCachePhaseOverlay == true,
                _probeOverrideSize != null || _probeOverrideAnalyze != null,
                _recoveringPhaseRequested);
            _recoveringPhaseRequested = false;
            ResetBufferingOverrides();
            SetupProtocolOptions(url);
            ApplyPendingProbeOverride();
            ApplyCacheProfileForLoad(log: true, url: url);
            ApplyPlaybackProxy(proxyUrl);
            // Clear the playlist before loading: a bare "loadfile" keeps the previous entry around,
            // so zapping between two streams that share an upstream port left the old socket alive
            // and the new demuxer often received nothing (issue #50). "replace" makes mpv tear the
            // previous stream (and its socket) down first.
            var clear = new string[] { "playlist-clear", null! };
            mpv_command(_handle, clear);
            // mpv expects UTF-8. The string[] overload of mpv_command marshals as
            // UnmanagedType.LPStr (system ANSI code page), which re-encodes non-ASCII
            // URLs to GBK and breaks proxies such as rtp2httpd, so use the explicit
            // UTF-8 marshalling path instead.
            Command("loadfile", ToMpvUrlWithAuth(url), "replace");
            // Non-prefetch loads own the whole playlist: a plain live stream must stay on its own
            // entry at EOF (keep-open=yes pauses on the last entry) and never inherit the
            // prefetched-neighbour playlist mode from a previous load.
            SetString("keep-open", "yes");
            _activeMpvPath = ToMpvUrlWithAuth(url);
            _prefetchedNeighborMpvPaths.Clear();
            _activeLoadUrl = url ?? "";
            _prefetchedNextUrl = null;
            Logger.Debug("[Player] loadfile 调用完成");
        }

        public void LoadWithPrefetch(string url, string? nextUrl)
        {
            if (_handle == IntPtr.Zero) return;
            if (!DisableRawDebugLogForCredentialedUrl(url) || !DisableRawDebugLogForCredentialedUrl(nextUrl)) return;
            SetFlag("prefetch-playlist", true);
            var clear = new string[] { "playlist-clear", null! };
            mpv_command(_handle, clear);
            _phase = ResolveLoadPhase(
                _settings?.Optimizations?.EnableCachePhaseOverlay == true,
                _probeOverrideSize != null || _probeOverrideAnalyze != null,
                _recoveringPhaseRequested);
            _recoveringPhaseRequested = false;
            ResetBufferingOverrides();
            SetupProtocolOptions(url);
            ApplyPendingProbeOverride();
            ApplyCacheProfileForLoad(log: true, url: url);
            ApplyPlaybackProxy(null);
            var activePath = ToMpvUrlWithAuth(url);
            Command("loadfile", activePath, "replace");
            _prefetchedNeighborMpvPaths.Clear();
            if (!string.IsNullOrWhiteSpace(nextUrl))
            {
                SetupProtocolOptions(nextUrl!);
                var nextPath = ToMpvUrlWithAuth(nextUrl!);
                Command("loadfile", nextPath, "append-play");
                _prefetchedNeighborMpvPaths.Add(nextPath);
                Logger.Debug("[Player] 已预取下一频道");
                // SetupProtocolOptions(nextUrl) touched demuxer/readahead/timeout; restore the profile
                // of the entry that is actually playing now that the prefetched entry is queued.
                ApplyCacheProfileForLoad(log: false, url: url);
            }
            // keep-open=always: a live entry that reaches EOF must pause on its own frame instead of
            // mpv auto-advancing into the prefetched neighbour channel (which looked like a channel jump).
            SetString("keep-open", "always");
            _activeMpvPath = activePath;
            _activeLoadUrl = url ?? "";
            _prefetchedNextUrl = string.IsNullOrWhiteSpace(nextUrl) ? null : nextUrl!.Trim();
            Logger.Debug("[Player] loadfile + prefetch 调用完成");
        }
        public void LoadWithPrefetch(string url, System.Collections.Generic.IEnumerable<string> nextUrls)
        {
            if (_handle == IntPtr.Zero) return;
            var entries = nextUrls.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
            if (!DisableRawDebugLogForCredentialedUrl(url) ||
                entries.Any(n => !DisableRawDebugLogForCredentialedUrl(n))) return;
            SetFlag("prefetch-playlist", true);
            var clear = new string[] { "playlist-clear", null! };
            mpv_command(_handle, clear);
            _phase = ResolveLoadPhase(
                _settings?.Optimizations?.EnableCachePhaseOverlay == true,
                _probeOverrideSize != null || _probeOverrideAnalyze != null,
                _recoveringPhaseRequested);
            _recoveringPhaseRequested = false;
            ResetBufferingOverrides();
            SetupProtocolOptions(url);
            ApplyPendingProbeOverride();
            ApplyCacheProfileForLoad(log: true, url: url);
            ApplyPlaybackProxy(null);
            var activePath = ToMpvUrlWithAuth(url);
            Command("loadfile", activePath, "replace");
            _prefetchedNeighborMpvPaths.Clear();
            string? firstNext = null;
            foreach (var n in entries)
            {
                if (firstNext == null) firstNext = n;
                SetupProtocolOptions(n);
                var nextPath = ToMpvUrlWithAuth(n);
                Command("loadfile", nextPath, "append-play");
                _prefetchedNeighborMpvPaths.Add(nextPath);
            }
            if (entries.Count > 0)
                ApplyCacheProfileForLoad(log: false, url: url);
            // keep-open=always: a live entry that reaches EOF must pause on its own frame instead of
            // mpv auto-advancing into the prefetched neighbour channel (which looked like a channel jump).
            SetString("keep-open", "always");
            _activeMpvPath = activePath;
            _activeLoadUrl = url ?? "";
            _prefetchedNextUrl = firstNext;
            Logger.Debug("[Player] 播放加载完成");
        }

        /// <summary>
        /// True when mpv's current playlist entry is one of the prefetched neighbour channels rather
        /// than the active live URL. Happens when an upstream error/EOF makes mpv advance the playlist
        /// on its own; the shell then keeps the original channel and starts a reconnect.
        /// </summary>
        public bool IsPlayingPrefetchedNeighbor()
        {
            if (_handle == IntPtr.Zero || _prefetchedNeighborMpvPaths.Count == 0) return false;
            string? path;
            try { path = GetString("path"); } catch { return false; }
            if (string.IsNullOrWhiteSpace(path)) return false;
            path = path!.Trim();
            if (string.Equals(path, _activeMpvPath, StringComparison.OrdinalIgnoreCase)) return false;
            foreach (var neighbor in _prefetchedNeighborMpvPaths)
            {
                if (string.Equals(path, neighbor, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Fast-zap: switches to the playlist entry mpv is currently prefetching, if it matches
        /// the requested URL (mpv only prefetches the immediate next playlist entry). Returns
        /// false when the target was not prefetched so the caller falls back to a normal load.
        /// </summary>
        public bool SwitchToPrefetchedNext(string url)
        {
            if (_handle == IntPtr.Zero || string.IsNullOrWhiteSpace(url)) return false;
            if (_prefetchedNextUrl == null ||
                !string.Equals(_prefetchedNextUrl, url.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
            try
            {
                var next = _prefetchedNextUrl;
                _prefetchedNextUrl = null;
                Command("playlist-next");
                _activeLoadUrl = next ?? _activeLoadUrl;
                _activeMpvPath = ToMpvUrlWithAuth(next ?? "");
                // After an explicit zap the new active entry is no longer a "neighbour".
                _prefetchedNeighborMpvPaths.Clear();
                Logger.Debug($"[Player] fast-zap playlist-next url={LogRedactor.Redact(url)}");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] fast-zap playlist-next 失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// (Re)anchors the prefetch window to one upcoming URL WITHOUT interrupting the
        /// currently playing entry (playlist-clear keeps the playing file). Pass null to
        /// drop the prefetch and release the extra network line.
        /// </summary>
        public void AnchorPrefetch(string? nextUrl)
        {
            if (_handle == IntPtr.Zero) return;
            try
            {
                var hasNext = !string.IsNullOrWhiteSpace(nextUrl);
                if (hasNext && !DisableRawDebugLogForCredentialedUrl(nextUrl)) return;
                SetFlag("prefetch-playlist", hasNext);
                Command("playlist-clear"); // keeps the currently playing entry
                _prefetchedNeighborMpvPaths.Clear();
                if (hasNext)
                {
                    SetupProtocolOptions(nextUrl!);
                    var nextPath = ToMpvUrlWithAuth(nextUrl!);
                    Command("loadfile", nextPath, "append-play");
                    _prefetchedNeighborMpvPaths.Add(nextPath);
                }
                // A live entry with a prefetched neighbour must pause at EOF instead of letting mpv
                // auto-advance into the neighbour channel.
                SetString("keep-open", hasNext ? "always" : "yes");
                // setup for next changes global readahead/timeout; restore current profile
                if (hasNext)
                    ApplyCacheProfileForLoad(log: false, url: string.IsNullOrWhiteSpace(_activeLoadUrl) ? nextUrl : _activeLoadUrl);
                _prefetchedNextUrl = hasNext ? nextUrl!.Trim() : null;
                Logger.Debug(hasNext
                    ? $"[Player] 预取锚点已设置 url={LogRedactor.Redact(nextUrl)}"
                    : "[Player] 预取锚点已清除");
            }
            catch (Exception ex)
            {
                Logger.Warn($"[Player] 预取锚点设置失败: {ex.Message}");
            }
        }
        public void Pause(bool pause)
        {
            SetFlag("pause", pause);
        }
        public void SeekRelative(double seconds)
        {
            Command("seek", seconds.ToString(CultureInfo.InvariantCulture), "relative");
        }
        public void SeekAbsolute(double seconds)
        {
            Command("seek", seconds.ToString(CultureInfo.InvariantCulture), "absolute");
        }
        public void SetVolume(double volume)
        {
            SetString("volume", volume.ToString(CultureInfo.InvariantCulture));
        }
        public void SetAspectRatio(string ratio)
        {
            // ratio: "default", "16:9", "4:3", "stretch", "fill", "crop"
            switch (ratio.ToLowerInvariant())
            {
                case "16:9":
                    SetString("video-aspect-override", "16:9");
                    SetString("keepaspect", "yes");
                    SetDouble("panscan", 0.0);
                    break;
                case "4:3":
                    SetString("video-aspect-override", "4:3");
                    SetString("keepaspect", "yes");
                    SetDouble("panscan", 0.0);
                    break;
                case "stretch":
                    SetString("video-aspect-override", "-1");
                    SetString("keepaspect", "no");
                    SetDouble("panscan", 0.0);
                    break;
                case "fill":
                    SetString("video-aspect-override", "-1");
                    SetString("keepaspect", "yes");
                    SetDouble("panscan", 1.0);
                    break;
                case "crop":
                    SetString("video-aspect-override", "-1");
                    SetString("keepaspect", "yes");
                    SetDouble("panscan", 1.0); // panscan=1.0 is crop/fill
                    break;
                default: // default
                    SetString("video-aspect-override", "-1");
                    SetString("keepaspect", "yes");
                    SetDouble("panscan", 0.0);
                    break;
            }
        }
        void SetDouble(string name, double value)
        {
            if (_handle == IntPtr.Zero) return;
            mpv_set_property(_handle, name, mpv_format.MPV_FORMAT_DOUBLE, BitConverter.GetBytes(value));
        }
        public void SetFullscreen(bool on)
        {
            SetFlag("fullscreen", on);
        }
        public double? GetTimePos()
        {
            return GetPropertyDouble("time-pos");
        }
        public double? GetDuration()
        {
            return GetPropertyDouble("duration");
        }

        /// <summary>Reads a string mpv property; used by long-running capture health checks.</summary>
        public string? GetPropertyString(string name)
        {
            if (_handle == IntPtr.Zero) return null;
            var p = mpv_get_property_string(_handle, name);
            if (p == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(p);
            }
            finally
            {
                mpv_free(p);
            }
        }

        /// <summary>
        /// Attaches or detaches stream-record at runtime. Empty string clears the target so mpv
        /// flushes and closes the capture without disturbing playback.
        /// </summary>
        public bool SetStreamRecordPath(string? path)
        {
            if (_handle == IntPtr.Zero) return false;
            var rc = mpv_set_property_string(_handle, "stream-record", string.IsNullOrWhiteSpace(path) ? "" : path);
            return rc >= 0;
        }

        double? GetPropertyDouble(string name)
        {
            if (_handle == IntPtr.Zero) return null;
            var p = mpv_get_property_string(_handle, name);
            if (p == IntPtr.Zero) return null;
            try
            {
                var s = Marshal.PtrToStringUTF8(p);
                if (string.IsNullOrEmpty(s)) return null;
                if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) return d;
                return null;
            }
            finally
            {
                mpv_free(p);
            }
        }
        public void Stop()
        {
            Command("stop");
            _activeMpvPath = "";
            _prefetchedNeighborMpvPaths.Clear();
            _prefetchedNextUrl = null;
        }

        /// <summary>
        /// mpv requires percent-encoded URLs. Non-ASCII characters are escaped as UTF-8 so the
        /// request stays ASCII on the wire; otherwise upstream proxies receive the path
        /// re-encoded with the local ANSI code page (GBK on zh-CN) and fail to route it.
        /// </summary>
        private static string ToMpvUrl(string url)
        {
            if (string.IsNullOrEmpty(url) || !url.Contains("://", StringComparison.Ordinal)) return url;
            foreach (var c in url)
            {
                if (c > 127)
                {
                    try { return new Uri(url).AbsoluteUri; }
                    catch { return url; }
                }
            }
            return url;
        }

        /// <summary>Url handed to mpv with RTSP credentials injected when they are configured.</summary>
        private string ToMpvUrlWithAuth(string url) => ToMpvUrl(WithRtspCredentials(url));

        /// <summary>
        /// Injects the configured RTSP credentials into the url. This build of libmpv has no
        /// "rtsp-user"/"rtsp-password" properties (writing them fails silently), so the credentials have to
        /// travel inside the url. Urls that already carry credentials are returned unchanged.
        /// </summary>
        internal string WithRtspCredentials(string url)
        {
            try
            {
                var headers = _settings?.HttpHeaders;
                if (headers == null || string.IsNullOrWhiteSpace(headers.RtspUser)) return url;
                if (string.IsNullOrEmpty(url) || !url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase)) return url;

                var rest = url.Substring("rtsp://".Length);
                if (rest.Contains('@')) return url;

                var userInfo = Uri.EscapeDataString(headers.RtspUser.Trim());
                if (!string.IsNullOrWhiteSpace(headers.EncryptedRtspPassword))
                {
                    try
                    {
                        var pwd = LibmpvIptvClient.Services.CryptoUtil.UnprotectString(headers.EncryptedRtspPassword);
                        if (!string.IsNullOrEmpty(pwd)) userInfo += ":" + Uri.EscapeDataString(pwd);
                    }
                    catch { }
                }

                return "rtsp://" + userInfo + "@" + rest;
            }
            catch { return url; }
        }

        public void Command(params string[] args)
        {
            if (_handle == IntPtr.Zero || args == null) return;
            var ptrs = new IntPtr[args.Length + 1];
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == null)
                {
                    ptrs[i] = IntPtr.Zero;
                    continue;
                }
                var bytes = Encoding.UTF8.GetBytes(args[i]);
                var mem = Marshal.AllocHGlobal(bytes.Length + 1);
                Marshal.Copy(bytes, 0, mem, bytes.Length);
                Marshal.WriteByte(mem, bytes.Length, 0);
                ptrs[i] = mem;
            }
            ptrs[args.Length] = IntPtr.Zero;
            try
            {
                var rc = mpv_command_ptr(_handle, ptrs);
                if (rc < 0)
                    Logger.Warn($"[Player] mpv 命令失败 cmd={(args.Length > 0 ? args[0] : "")} rc={rc}");
            }
            finally
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
                }
            }
        }
        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                mpv_terminate_destroy(_handle);
                _handle = IntPtr.Zero;
            }
            _mpvDebugLogFileActive = false;
            _activeLoadUrl = "";
            _prefetchedNextUrl = null;
        }
        enum mpv_format
        {
            MPV_FORMAT_NONE = 0,
            MPV_FORMAT_STRING = 1,
            MPV_FORMAT_OSD_STRING = 2,
            MPV_FORMAT_FLAG = 3,
            MPV_FORMAT_INT64 = 4,
            MPV_FORMAT_DOUBLE = 5,
            MPV_FORMAT_NODE = 6,
            MPV_FORMAT_NODE_ARRAY = 7,
            MPV_FORMAT_NODE_MAP = 8,
            MPV_FORMAT_BYTE_ARRAY = 9
        }
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr mpv_create();
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int mpv_initialize(IntPtr ctx);
        // Start-up options (must be set before mpv_initialize): used for the debug log file.
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int mpv_set_option_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int mpv_set_property(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, mpv_format format, byte[] data);
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int mpv_set_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
        // WARNING: LPStr marshals strings with the system ANSI code page (GBK on zh-CN).
        // Only use this overload with ASCII-only arguments; URLs must go through
        // Command()/mpv_command_ptr so they are marshalled as UTF-8.
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int mpv_command(IntPtr ctx, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] args);
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "mpv_command")]
        static extern int mpv_command_ptr(IntPtr ctx, IntPtr[] args);
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr mpv_get_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern void mpv_free(IntPtr data);
        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern void mpv_terminate_destroy(IntPtr ctx);
    }
}
