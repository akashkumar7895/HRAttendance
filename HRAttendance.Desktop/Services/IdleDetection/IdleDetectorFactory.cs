namespace HRAttendance.Desktop.Services.IdleDetection;

public static class IdleDetectorFactory
{
    private sealed class FallbackIdleDetector : IIdleDetector
    {
        public string PlatformName => OperatingSystem.IsLinux() ? "Linux" : "Desktop";
        public TimeSpan GetIdleTime() => TimeSpan.Zero;
    }

    public static IIdleDetector Create()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsIdleDetector();
        if (OperatingSystem.IsMacOS())
            return new MacOsIdleDetector();
        return new FallbackIdleDetector();
    }
}
