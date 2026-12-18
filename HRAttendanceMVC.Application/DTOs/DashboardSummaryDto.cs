using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.DTOs;

public class DashboardSummaryDto
{
    public int ActiveEmployees { get; set; }
    public int TodayPresent { get; set; }
    public int TodayAbsent { get; set; }
    public int MonthAbsentCount { get; set; }
    public int PendingLeaves { get; set; }
    public int TotalLeaveTypes { get; set; }
    public IReadOnlyList<Attendance> RecentAbsences { get; set; } = new List<Attendance>();
}
