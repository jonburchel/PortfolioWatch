using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PortfolioWatch.Helpers
{
    /// <summary>
    /// Detects when another process owns a full-screen, always-on-top foreground window:
    /// the Snipping Tool overlay (Win+Shift+S), other screen-capture tools, full-screen video
    /// or games. While one is active the app must not re-assert its own Topmost z-order or
    /// react to hover, otherwise it climbs above the overlay and hides the capture box.
    /// </summary>
    public static class ForegroundOverlay
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOPMOST = 0x00000008L;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong32(IntPtr hWnd, int index);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public uint cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        private const uint MONITOR_DEFAULTTONEAREST = 2;

        private static long GetExStyle(IntPtr hWnd)
        {
            return IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, GWL_EXSTYLE).ToInt64() : GetWindowLong32(hWnd, GWL_EXSTYLE);
        }

        /// <summary>
        /// True when the foreground window belongs to another process, is WS_EX_TOPMOST, and
        /// covers (at least) the whole monitor it sits on. Cheap enough to call from a timer.
        /// </summary>
        public static bool IsFullScreenOverlayActive()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                GetWindowThreadProcessId(fg, out uint pid);
                if (pid == 0 || pid == (uint)Environment.ProcessId) return false;

                if ((GetExStyle(fg) & WS_EX_TOPMOST) == 0) return false;

                if (!GetWindowRect(fg, out RECT r)) return false;
                IntPtr mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
                if (mon == IntPtr.Zero) return false;
                var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(mon, ref mi)) return false;

                // Allow a couple of pixels of slack for borderless windows that overhang.
                const int slack = 2;
                bool coversMonitor = r.Left <= mi.rcMonitor.Left + slack && r.Top <= mi.rcMonitor.Top + slack
                                  && r.Right >= mi.rcMonitor.Right - slack && r.Bottom >= mi.rcMonitor.Bottom - slack;
                return coversMonitor;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ForegroundOverlay check failed: {ex.Message}");
                return false;
            }
        }
    }
}
