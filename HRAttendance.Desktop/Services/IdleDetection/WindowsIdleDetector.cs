using System.Runtime.InteropServices;

namespace HRAttendance.Desktop.Services.IdleDetection;

public sealed class WindowsIdleDetector : IIdleDetector
{
    public string PlatformName => "Windows";

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    public TimeSpan GetIdleTime()
    {
        var lii = new LASTINPUTINFO
        {
            cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>()
        };

        if (!GetLastInputInfo(ref lii))
        {
            return TimeSpan.Zero;
        }

        uint currentTick = unchecked((uint)Environment.TickCount);
        uint idleMs = unchecked(currentTick - lii.dwTime);
        return TimeSpan.FromMilliseconds(idleMs);
    }
}
