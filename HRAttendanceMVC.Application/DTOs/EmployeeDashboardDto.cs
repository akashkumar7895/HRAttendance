using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.DTOs;

public class EmployeeDashboardDto
{
    public bool IsFound { get; set; }
    public Employee? Employee { get; set; }
    public string TodayAttendanceStatus { get; set; } = "Not Marked";
    public string? TodayCheckIn { get; set; }
    public string? TodayCheckOut { get; set; }
    public TimeSpan? TodayCheckInTime { get; set; }
    public TimeSpan? TodayCheckOutTime { get; set; }
    public bool IsPunchedIn => TodayCheckInTime.HasValue;
    public bool IsPunchedOut => TodayCheckOutTime.HasValue;
    public bool IsOnBreak { get; set; }
    public TimeSpan? BreakStartTime { get; set; }
    public int TotalBreakSeconds { get; set; }
    public int WorkedSeconds { get; set; }
    public string? FormattedWorkingDuration { get; set; }
    public int? TodayAttendanceId { get; set; }
    public string? Remarks { get; set; }
    public int TotalPresentDays { get; set; }
    public int TotalAbsentDays { get; set; }
    public int MonthAbsentDays { get; set; }
    public int PendingLeavesCount { get; set; }
    public int ApprovedLeavesCount { get; set; }
    public int RejectedLeavesCount { get; set; }
    public IReadOnlyList<Attendance> RecentAttendances { get; set; } = new List<Attendance>();
    public IReadOnlyList<Attendance> RecentAbsentAttendances { get; set; } = new List<Attendance>();
    public IReadOnlyList<LeaveRequest> RecentLeaves { get; set; } = new List<LeaveRequest>();
    public IReadOnlyList<Payroll> RecentPayrolls { get; set; } = new List<Payroll>();

    // Desktop App Monitoring Summary (Today)
    public bool HasDesktopActivity { get; set; }
    public string DesktopState { get; set; } = string.Empty;
    public int DesktopActiveSeconds { get; set; }
    public int DesktopBreakSeconds { get; set; }
    public int DesktopIdleSeconds { get; set; }
    public TimeSpan? DesktopFirstLogin { get; set; }
    public TimeSpan? DesktopLastActivity { get; set; }
    public TimeSpan? DesktopClockOut { get; set; }
    public string? DesktopDeviceName { get; set; }
    public DateTime? DesktopLastEventUtc { get; set; }

    // Organization Attendance Mode Toggles (controlled by Admin/HR)
    public bool AllowEmployeeBiometric { get; set; } = true;
    public bool AllowEmployeeWebPunch { get; set; } = true;
    public bool AllowEmployeeDesktop { get; set; } = true;
}
