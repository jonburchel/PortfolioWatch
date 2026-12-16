using System;
using System.Runtime.InteropServices;

namespace PortfolioWatch.Helpers
{
    /// <summary>
    /// Is somebody at the keyboard? Uses GetLastInputInfo (session-wide last
    /// input tick). Alerts that fire while the machine is unattended are held
    /// and delivered as one digest when input resumes.
    /// </summary>
    public static class UserPresence
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        public static double IdleSeconds()
        {
            try
            {
                var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
                if (!GetLastInputInfo(ref info)) return 0;
                uint now = unchecked((uint)Environment.TickCount);
                return unchecked(now - info.dwTime) / 1000.0;
            }
            catch { return 0; }
        }

        public static bool IsPresent(double maxIdleSeconds = 120) => IdleSeconds() < maxIdleSeconds;
    }
}
