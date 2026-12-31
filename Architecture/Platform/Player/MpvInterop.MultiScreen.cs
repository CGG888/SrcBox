using System;
using System.Globalization;
using LibmpvIptvClient.Architecture.Application.Player;

namespace LibmpvIptvClient
{
    public partial class MpvInterop
    {
        /// <summary>
        /// Frame-rate deinterlacing for multi-screen tiles. Hardware d3d11vpp deinterlacing and
        /// mpv's default high-quality GPU scalers could not keep up with several 1080i50 tiles on
        /// the same GPU (render rate collapsed from 50 to 8-12 fps), so the tiles keep mpv's
        /// automatic software deinterlacer plus bilinear scaling and a yadif pass-through. That is
        /// why hardware tiles use the copy-back decoder variants: decoded frames return to system
        /// memory and run through the same proven software filter chain as the software path.
        /// </summary>
        internal const string MultiScreenVideoFilter = "yadif=mode=0";

        /// <summary>
        /// Keep mpv's automatic deinterlacing enabled for tiles. With software frames (either
        /// software decoding or a copy-back hardware decoder) mpv inserts its software bwdif
        /// filter for interlaced frames, so 1080i50 channels render at 50 fps just like the
        /// single player; disabling deinterlacing would halve them to 25 fps.
        /// </summary>
        internal const string MultiScreenDeinterlaceMode = "auto";

        /// <summary>Decode policy selected by the user for this multi-screen session.</summary>
        private string _multiScreenDecodeMode = MultiScreenDecodeOptions.Auto;

        /// <summary>
        /// Decode threads for one tile. Each software-decoded tile has to leave room for every
        /// other tile plus audio and GUI work on the same CPU.
        /// </summary>
        internal static int ResolveMultiScreenDecodeThreads(int processorCount)
            => Math.Clamp(processorCount / 6, 2, 6);

        /// <summary>
        /// Resolves the mpv hwdec value for a multi-screen tile from the dedicated multi-screen
        /// policy and the global decoder setting. "auto" follows the global decoder and prefers a
        /// copy-back hardware decoder (falling back to software when the global decoder is "no");
        /// "hardware" forces copy-back hardware decoding even when the global decoder is "no";
        /// "software" keeps the legacy software-only pipeline. Copy-back variants are used because
        /// the tile pipeline keeps software deinterlacing and must not fall into the GPU d3d11vpp
        /// deinterlacing path that previously collapsed multi-tile frame rates.
        /// </summary>
        internal static string ResolveMultiScreenHwdec(string? multiScreenMode, string? globalDecoder)
        {
            var mode = MultiScreenDecodeOptions.Normalize(multiScreenMode);
            if (mode == MultiScreenDecodeOptions.Software) return "no";

            var decoder = (globalDecoder ?? string.Empty).Trim().ToLowerInvariant();
            if (mode == MultiScreenDecodeOptions.Auto && decoder == "no") return "no";

            return decoder switch
            {
                "d3d11va" => "d3d11va-copy",
                "dxva2" => "dxva2-copy",
                "nvdec" => "nvdec-copy",
                _ => "auto-copy"
            };
        }

        /// <summary>True when mpv reported no active hardware decoder for the current load.</summary>
        internal static bool IsSoftwareHwdec(string? hwdecCurrent)
            => string.IsNullOrWhiteSpace(hwdecCurrent)
               || string.Equals(hwdecCurrent.Trim(), "no", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Marks this instance as a multi-screen tile. Call after Create()/SetSettings() and before
        /// Initialize(), which applies the lightweight per-tile pipeline at the end of start-up.
        /// </summary>
        public void ConfigureMultiScreen(string decodeMode = MultiScreenDecodeOptions.Auto)
        {
            _multiScreenMode = true;
            _multiScreenDecodeMode = MultiScreenDecodeOptions.Normalize(decodeMode);
        }

        /// <summary>
        /// Replaces the full-quality single-channel playback pipeline that Initialize() applied.
        /// Multi-screen walls run several decoders and video outputs at once, so quality is traded
        /// for stable frame pacing: the configured decode policy (copy-back hardware decode with
        /// software fallback, or software decode), automatic software deinterlacing plus a yadif
        /// frame-rate pass-through, bilinear scaling and a bounded per-tile decode thread budget.
        /// </summary>
        private void ApplyMultiScreenOverrides()
        {
            if (!_multiScreenMode) return;

            int decodeThreads = ResolveMultiScreenDecodeThreads(Environment.ProcessorCount);
            var hwdec = ResolveMultiScreenHwdec(_multiScreenDecodeMode, _settings.Decoder);
            SetString("hwdec", hwdec);
            SetString("deinterlace", MultiScreenDeinterlaceMode);
            SetString("vf", MultiScreenVideoFilter);
            SetString("vd-lavc-threads", decodeThreads.ToString(CultureInfo.InvariantCulture));
            SetString("ad-lavc-threads", "1");
            SetString("scale", "bilinear");
            SetString("dscale", "bilinear");
            SetString("cscale", "bilinear");
            SetString("deband", "no");
            SetString("correct-downscaling", "no");
            SetString("linear-downscaling", "no");
            SetString("sigmoid-upscaling", "no");
            Diagnostics.Logger.Info($"[MultiScreen] tile pipeline: mode={_multiScreenDecodeMode}, hwdec={hwdec}, vf={MultiScreenVideoFilter}, videoDecodeThreads={decodeThreads}, audioDecodeThreads=1, scale=bilinear, deinterlace={MultiScreenDeinterlaceMode}");
        }

        /// <summary>
        /// Switches this tile to the software decode pipeline after the hardware decoder failed to
        /// start or could not sustain the frame rate. The caller reloads the stream so mpv
        /// re-creates the decoder with the new setting.
        /// </summary>
        public void ApplyMultiScreenSoftwareDecode()
        {
            if (!_multiScreenMode) return;
            SetString("hwdec", "no");
            Diagnostics.Logger.Info("[MultiScreen] tile pipeline switched to software decode (hwdec=no)");
        }

        /// <summary>Active decoder reported by mpv for the current load (empty/"no" means software).</summary>
        public string? GetMultiScreenHwdecCurrent()
        {
            if (_handle == IntPtr.Zero) return null;
            try
            {
                return GetString("hwdec-current");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reads the live playback state used by the multi-screen health monitor. The "idle" option
        /// is intentionally not read here: it is a start-up flag that always reports "yes"; the
        /// read-only "idle-active" property reports whether the core actually has nothing playing.
        /// </summary>
        public MultiScreenPlaybackSample GetMultiScreenPlaybackSnapshot()
        {
            if (_handle == IntPtr.Zero) return default;
            try
            {
                return new MultiScreenPlaybackSample(
                    GetDouble("time-pos"),
                    IsMpvYes(GetString("idle-active")),
                    IsMpvYes(GetString("eof-reached")),
                    IsMpvYes(GetString("paused-for-cache")),
                    IsMpvYes(GetString("pause")),
                    GetString("hwdec-current"),
                    GetDouble("frame-drop-count"));
            }
            catch
            {
                return default;
            }
        }
    }
}
