using System;
using System.Runtime.InteropServices;
using System.Windows;
using LibmpvIptvClient.Helpers;

namespace LibmpvIptvClient
{
    public partial class MainWindow
    {
        const int WM_MOVING = 0x0216;
        const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        struct SnapNativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SnapMonitorInfo
        {
            public int cbSize;
            public SnapNativeRect rcMonitor;
            public SnapNativeRect rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromRect(ref SnapNativeRect lprc, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern bool GetMonitorInfo(IntPtr hMonitor, ref SnapMonitorInfo lpmi);

        /// <summary>
        /// Handles WM_MOVING: while the user drags the normal window, a proposed rect near a monitor
        /// work-area edge (excluding the taskbar) is pulled flush to that edge. Only the native move
        /// rect is adjusted, so programmatic moves, maximize/fullscreen and resizing are untouched.
        /// </summary>
        bool TrySnapWindowMove(IntPtr lParam)
        {
            try
            {
                if (lParam == IntPtr.Zero) return false;
                if (_shell.WindowStateActions.IsFullscreen) return false;
                if (WindowState != System.Windows.WindowState.Normal) return false;

                var rect = Marshal.PtrToStructure<SnapNativeRect>(lParam);
                var monitor = MonitorFromRect(ref rect, MONITOR_DEFAULTTONEAREST);
                if (monitor == IntPtr.Zero) return false;

                var info = new SnapMonitorInfo { cbSize = Marshal.SizeOf<SnapMonitorInfo>() };
                if (!GetMonitorInfo(monitor, ref info)) return false;

                var dpiScale = 1.0;
                try
                {
                    var source = PresentationSource.FromVisual(this);
                    if (source?.CompositionTarget != null) dpiScale = source.CompositionTarget.TransformToDevice.M11;
                }
                catch { }

                var threshold = WindowEdgeSnap.ThresholdPixels(dpiScale);
                var proposed = new SnapRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
                var work = new SnapRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
                var snapped = WindowEdgeSnap.Snap(proposed, work, threshold);
                if (snapped == proposed) return false;

                rect.Left = snapped.Left;
                rect.Top = snapped.Top;
                rect.Right = snapped.Right;
                rect.Bottom = snapped.Bottom;
                Marshal.StructureToPtr(rect, lParam, false);
                Diagnostics.Logger.Debug(
                    $"[App] 窗口吸附屏幕边缘 before=({proposed.Left},{proposed.Top},{proposed.Right},{proposed.Bottom}) after=({snapped.Left},{snapped.Top},{snapped.Right},{snapped.Bottom}) work=({work.Left},{work.Top},{work.Right},{work.Bottom}) thresholdPx={threshold}");
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
