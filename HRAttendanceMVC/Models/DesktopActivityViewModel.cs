using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Models;

public sealed class DesktopActivityRowViewModel
{
    public int EmployeeId { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string Designation { get; set; } = string.Empty;
    public TimeSpan? OfficeCheckIn { get; set; }
    public TimeSpan? OfficeCheckOut { get; set; }
    public string? OfficePunchSource { get; set; }
    public bool HasDesktopLog { get; set; }
    public string DesktopState { get; set; } = "Offline";
    public TimeSpan? FirstLoginTime { get; set; }
    public TimeSpan? LastActivityTime { get; set; }
    public TimeSpan? ClockOutTime { get; set; }
    public int ActiveSeconds { get; set; }
    public int BreakSeconds { get; set; }
    public int IdleSeconds { get; set; }
    public string? DeviceName { get; set; }
    public DateTime? LastEventUtc { get; set; }
}
