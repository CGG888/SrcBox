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
        /// the same GPU (render rate collapsed from 50 to 8-12 fps), while software h264 decode,
        /// mpv's automatic software deinterlacer and bilinear scaling hold 50 fps for every tile on
        /// the same machine. yadif mode=0 is the "send frame" mode: it acts as a pass-through once
        /// the automatic deinterlacer has emitted progressive frames, and it keeps progressive
        /// sources at their native frame rate.
        /// </summary>
        internal const string MultiScreenVideoFilter = "yadif=mode=0";

        /// <summary>
        /// Keep mpv's automatic deinterlacing enabled for tiles. With hardware decoding disabled
        /// mpv inserts its software bwdif filter (send_field, interlaced-only) for interlaced
        /// frames, so 1080i50 channels render at 50 fps just like the hardware-deinterlaced single
        /// player; disabling deinterlacing would halve them to 25 fps and reintroduce judder.
        /// </summary>
        internal const string MultiScreenDeinterlaceMode = "auto";

        /// <summary>
        /// Decode threads for one tile. Each tile decodes in software, so the per-tile budget has
        /// to leave room for every other tile plus audio and GUI work on the same CPU.
        /// </summary>
        internal static int ResolveMultiScreenDecodeThreads(int processorCount)
            => Math.Clamp(processorCount / 6, 2, 6);

        /// <summary>
        /// Marks this instance as a multi-screen tile. Call after Create()/SetSettings() and before
        /// Initialize(), which applies the lightweight per-tile pipeline at the end of start-up.
        /// </summary>
        public void ConfigureMultiScreen()
        {
            _multiScreenMode = true;
        }

        /// <summary>
        /// Replaces the full-quality single-channel playback pipeline that Initialize() applied.
        /// Multi-screen walls run several decoders and video outputs at once, so quality is traded
        /// for stable frame pacing: software decode (keeps the decoder off the saturated GPU video
        /// engine), yadif frame-rate deinterlacing (replaces the slow d3d11vpp path), bilinear
        /// scaling and a bounded per-tile decode thread budget.
        /// </summary>
        private void ApplyMultiScreenOverrides()
        {
            if (!_multiScreenMode) return;

            int decodeThreads = ResolveMultiScreenDecodeThreads(Environment.ProcessorCount);
            SetString("hwdec", "no");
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
            Diagnostics.Logger.Info($"[MultiScreen] tile pipeline: hwdec=no, vf={MultiScreenVideoFilter}, videoDecodeThreads={decodeThreads}, audioDecodeThreads=1, scale=bilinear, deinterlace={MultiScreenDeinterlaceMode}");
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
                    IsMpvYes(GetString("pause")));
            }
            catch
            {
                return default;
            }
        }
    }
}
