namespace HRAttendance.Desktop.Services;

public static class TimeHelper
{
    private static readonly TimeZoneInfo IstTimeZone = ResolveIstTimeZone();

    private static TimeZoneInfo ResolveIstTimeZone()
    {
        foreach (var id in new[] { "India Standard Time", "Asia/Kolkata" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch
            {
                // Try next timezone ID
            }
        }
        return TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "India Standard Time", "India Standard Time");
    }

    public static DateTime NowIst => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, IstTimeZone);
    public static DateTime TodayIst => NowIst.Date;
}
