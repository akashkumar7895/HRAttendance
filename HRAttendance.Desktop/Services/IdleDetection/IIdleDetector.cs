namespace HRAttendance.Desktop.Services.IdleDetection;

public interface IIdleDetector
{
    string PlatformName { get; }
    TimeSpan GetIdleTime();
}
