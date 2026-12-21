using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LibmpvIptvClient.Helpers
{
    /// <summary>
    /// Z-order checks for the windows that float over the WinForms video surface.
    /// Player overlays must stay attached to the player window instead of covering
    /// other applications that happen to sit above the player.
    /// </summary>
    public static class PlayerOverlayGuard
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        /// <summary>
        /// True when another process currently owns the foreground window. Cursor hot zones
        /// and overlays must stay dormant in that case, even when the pointer happens to sit
        /// over the area occupied by the hidden player.
        /// </summary>
        public static bool IsForegroundOwnedByOtherProcess()
        {
            try
            {
                var foreground = GetForegroundWindow();
                if (foreground == IntPtr.Zero) return false;
                GetWindowThreadProcessId(foreground, out var processId);
                return processId != 0 && processId != (uint)Environment.ProcessId;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// True when another process owns the top-most window at any of the supplied screen
        /// points. Points are in device pixels, as returned by <c>Visual.PointToScreen</c>.
        /// A separate process sitting above the player is what makes a WPF Popup - which is
        /// always a top-most window - visually detach from the player.
        /// </summary>
        public static bool IsAnyPointCoveredByOtherProcess(Window owner, params System.Windows.Point[] screenPoints)
        {
            if (owner == null || screenPoints == null || screenPoints.Length == 0) return false;
            try
            {
                if (!owner.IsVisible || owner.WindowState == WindowState.Minimized) return false;
                var ownProcessId = (uint)Environment.ProcessId;
                foreach (var point in screenPoints)
                {
                    var hwnd = WindowFromPoint(new POINT
                    {
                        X = (int)Math.Round(point.X),
                        Y = (int)Math.Round(point.Y),
                    });
                    if (hwnd == IntPtr.Zero) continue;
                    GetWindowThreadProcessId(hwnd, out var processId);
                    if (processId != 0 && processId != ownProcessId) return true;
                }
            }
            catch
            {
            }
            return false;
        }
    }
}
