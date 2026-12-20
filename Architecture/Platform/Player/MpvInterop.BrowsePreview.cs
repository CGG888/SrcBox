using System;
using System.Runtime.InteropServices;
using System.Text;

namespace LibmpvIptvClient
{
    /// <summary>A decoded preview frame, normalized to tightly packed BGRA (WPF Bgr32).</summary>
    public sealed class MpvRawFrame
    {
        public byte[] Pixels { get; init; } = Array.Empty<byte>();
        public int Width { get; init; }
        public int Height { get; init; }
        public int Stride { get; init; }
    }

    public partial class MpvInterop
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MpvNode
        {
            public IntPtr u;
            public int format;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MpvNodeList
        {
            public int num;
            public IntPtr values;
            public IntPtr keys;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MpvByteArray
        {
            public IntPtr data;
            public UIntPtr size;
        }

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_command_ret(IntPtr ctx, IntPtr[] args, out MpvNode result);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void mpv_free_node_contents(ref MpvNode node);

        /// <summary>
        /// Configures this instance as a windowless preview decoder. Call after Create() and before
        /// Initialize(). Thumbnail decoders stay silent; the dedicated hover-audio decoder requests
        /// audio only and leaves video decoding disabled.
        /// </summary>
        public void ConfigureBrowsePreview(bool audioEnabled = false, bool audioOnly = false)
        {
            _browsePreviewMode = true;
            _browsePreviewAudioEnabled = audioEnabled;
            _browsePreviewAudioOnly = audioEnabled && audioOnly;
            if (_handle == IntPtr.Zero) return;
            foreach (var (name, value) in new[]
            {
                ("vo", "null"),
                ("audio", audioEnabled ? "auto" : "no"), ("mute", audioEnabled ? "no" : "yes"),
                ("vid", _browsePreviewAudioOnly ? "no" : "auto"),
                ("hwdec", "no"), ("force-window", "no"), ("keep-open", "no")
            })
            {
                mpv_set_option_string(_handle, name, value);
            }
            // libmpv treats ao=auto as a literal driver name on Windows. When audio is wanted,
            // leave the option untouched so it picks the platform default (WASAPI); silent
            // previews explicitly use the null sink.
            if (!audioEnabled) mpv_set_option_string(_handle, "ao", "null");
        }

        private void ApplyBrowsePreviewOverrides()
        {
            if (!_browsePreviewMode) return;
            // Initialize() restores user playback settings; keep the preview headless and only allow
            // audio for the dedicated hover-audio decoder.
            // The ao option is intentionally left to libmpv when audio is enabled.
            SetString("audio", _browsePreviewAudioEnabled ? "auto" : "no");
            SetFlag("mute", !_browsePreviewAudioEnabled);
            if (_browsePreviewAudioOnly) SetString("vid", "no");
            SetString("hwdec", "no");
            if (!_browsePreviewAudioEnabled) SetString("ao", "null");
            SetString("force-window", "no");
        }

        /// <summary>
        /// Grabs the most recently decoded video frame from this instance. Returns false while
        /// no frame is available or if libmpv produces an unexpected payload.
        /// </summary>
        public bool TryCaptureRawFrame(out MpvRawFrame? frame)
        {
            frame = null;
            if (_handle == IntPtr.Zero || !_browsePreviewMode) return false;

            var args = new[] { "screenshot-raw", "video" };
            var ptrs = new IntPtr[args.Length + 1];
            MpvNode result = default;
            var hasResult = false;
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    var bytes = Encoding.UTF8.GetBytes(args[i]);
                    var mem = Marshal.AllocHGlobal(bytes.Length + 1);
                    Marshal.Copy(bytes, 0, mem, bytes.Length);
                    Marshal.WriteByte(mem, bytes.Length, 0);
                    ptrs[i] = mem;
                }
                ptrs[args.Length] = IntPtr.Zero;

                var rc = mpv_command_ret(_handle, ptrs, out result);
                if (rc < 0)
                {
                    Diagnostics.Logger.Debug($"[Browse] screenshot-raw rc={rc}");
                    return false;
                }
                hasResult = true;
                return TryReadFrameMap(in result, out frame);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Debug($"[Browse] raw frame capture failed: {ex.Message}");
                return false;
            }
            finally
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
                }
                if (hasResult) mpv_free_node_contents(ref result);
            }
        }

        private static bool TryReadFrameMap(in MpvNode root, out MpvRawFrame? frame)
        {
            frame = null;
            const int NodeMap = 8, NodeInt64 = 4, NodeString = 1, NodeByteArray = 9;
            if (root.format != NodeMap) return false;
            var map = Marshal.PtrToStructure<MpvNodeList>(root.u);
            if (map.num <= 0 || map.num > 32 || map.values == IntPtr.Zero || map.keys == IntPtr.Zero) return false;

            int width = 0, height = 0, stride = 0;
            string? pixelFormat = null;
            MpvByteArray data = default;
            for (int i = 0; i < map.num; i++)
            {
                var keyPtr = Marshal.ReadIntPtr(map.keys, i * IntPtr.Size);
                var node = Marshal.PtrToStructure<MpvNode>(map.values + i * Marshal.SizeOf<MpvNode>());
                if (keyPtr == IntPtr.Zero) continue;
                var key = Marshal.PtrToStringUTF8(keyPtr);
                switch (key)
                {
                    case "w" when node.format == NodeInt64: width = checked((int)node.u.ToInt64()); break;
                    case "h" when node.format == NodeInt64: height = checked((int)node.u.ToInt64()); break;
                    case "stride" when node.format == NodeInt64: stride = checked((int)node.u.ToInt64()); break;
                    case "format" when node.format == NodeString: pixelFormat = Marshal.PtrToStringUTF8(node.u); break;
                    case "data" when node.format == NodeByteArray: data = Marshal.PtrToStructure<MpvByteArray>(node.u); break;
                }
            }

            if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || stride <= 0) return false;
            if (pixelFormat == null || data.data == IntPtr.Zero) return false;
            long dataLength = checked((long)(ulong)data.size);
            if (stride < checked(width * 3) || dataLength < (long)stride * height) return false;

            // libmpv's native byte order is little-endian on Windows. Normalize the pixel
            // layouts screenshot-raw is known to return into one WPF-friendly Bgr32 buffer.
            int bpp;
            switch (pixelFormat)
            {
                case "bgr0":
                case "bgrx":
                case "rgb0":
                case "rgbx":
                    bpp = 4;
                    break;
                case "bgr24":
                case "rgb24":
                    bpp = 3;
                    break;
                default:
                    Diagnostics.Logger.Debug($"[Browse] unsupported raw frame format {pixelFormat}");
                    return false;
            }

            var pixels = new byte[checked(width * height * 4)];
            var row = new byte[checked(width * bpp)];
            bool sourceIsRgb = pixelFormat.StartsWith("rgb", StringComparison.Ordinal);
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(data.data + y * stride, row, 0, row.Length);
                int dst = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int s = x * bpp;
                    if (sourceIsRgb)
                    {
                        pixels[dst++] = row[s + 2];
                        pixels[dst++] = row[s + 1];
                        pixels[dst++] = row[s];
                        pixels[dst++] = 255;
                    }
                    else
                    {
                        pixels[dst++] = row[s];
                        pixels[dst++] = row[s + 1];
                        pixels[dst++] = row[s + 2];
                        pixels[dst++] = 255;
                    }
                }
            }
            frame = new MpvRawFrame { Pixels = pixels, Width = width, Height = height, Stride = width * 4 };
            return true;
        }
    }
}
