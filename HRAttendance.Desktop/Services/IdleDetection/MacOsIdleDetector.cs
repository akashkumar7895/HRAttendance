using System.Runtime.InteropServices;

namespace HRAttendance.Desktop.Services.IdleDetection;

public sealed class MacOsIdleDetector : IIdleDetector
{
    public string PlatformName => "macOS";

    private const uint KCGEventSourceStateCombinedSessionState = 0;
    private const uint KCGAnyInputEventType = ~0u;

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern double CGEventSourceSecondsSinceLastEventType(uint stateId, uint eventType);

    public TimeSpan GetIdleTime()
    {
        try
        {
            double seconds = CGEventSourceSecondsSinceLastEventType(
                KCGEventSourceStateCombinedSessionState,
                KCGAnyInputEventType);

            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
            {
                return TimeSpan.Zero;
            }

            return TimeSpan.FromSeconds(seconds);
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }
}
