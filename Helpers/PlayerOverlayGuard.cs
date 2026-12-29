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

        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private const uint GW_HWNDNEXT = 2;
        private const int DWMWA_CLOAKED = 14;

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

        /// <summary>
        /// True when a window of another process sits above the player and overlaps the given
        /// screen rectangle (device pixels). Windows stacked below the player never count, and
        /// the player's own popups are ignored, so a caption stays visible when an unrelated
        /// window only covers another part of the video.
        /// </summary>
        public static bool IsRectangleCoveredByOtherProcess(Window owner, Rect screenRect)
        {
            if (owner == null) return false;
            if (screenRect.Width <= 0 || screenRect.Height <= 0) return false;
            try
            {
                if (!owner.IsVisible || owner.WindowState == WindowState.Minimized) return false;
                var ownerHwnd = new WindowInteropHelper(owner).Handle;
                if (ownerHwnd == IntPtr.Zero) return false;
                var ownProcessId = (uint)Environment.ProcessId;
                var rectArea = screenRect.Width * screenRect.Height;
                var centerX = screenRect.Left + screenRect.Width / 2;
                var centerY = screenRect.Top + screenRect.Height / 2;
                var hwnd = GetTopWindow(IntPtr.Zero);
                var guard = 0;
                while (hwnd != IntPtr.Zero && guard++ < 512)
                {
                    if (hwnd == ownerHwnd) break;
                    var next = GetWindow(hwnd, GW_HWNDNEXT);
                    if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) { hwnd = next; continue; }
                    GetWindowThreadProcessId(hwnd, out var processId);
                    if (processId == 0 || processId == ownProcessId) { hwnd = next; continue; }
                    if (IsCloaked(hwnd)) { hwnd = next; continue; }
                    if (GetWindowRect(hwnd, out var r))
                    {
                        var left = Math.Max(screenRect.Left, r.Left);
                        var top = Math.Max(screenRect.Top, r.Top);
                        var right = Math.Min(screenRect.Right, r.Right);
                        var bottom = Math.Min(screenRect.Bottom, r.Bottom);
                        if (right > left && bottom > top)
                        {
                            var overlap = (double)(right - left) * (bottom - top);
                            var coversCenter = centerX >= r.Left && centerX < r.Right && centerY >= r.Top && centerY < r.Bottom;
                            if (coversCenter || overlap >= rectArea * 0.15) return true;
                        }
                    }
                    hwnd = next;
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool IsCloaked(IntPtr hwnd)
        {
            try
            {
                return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
