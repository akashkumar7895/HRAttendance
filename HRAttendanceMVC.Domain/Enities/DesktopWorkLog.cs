using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace HRAttendanceMVC.Domain.Entities;

[Table("DesktopWorkLogs")]
public class DesktopWorkLog
{
    public int Id { get; set; }

    public int OrganizationId { get; set; }

    public int EmployeeId { get; set; }

    public DateTime WorkDate { get; set; }

    public TimeSpan? FirstLoginTime { get; set; }

    public TimeSpan? LastActivityTime { get; set; }

    public TimeSpan? ClockOutTime { get; set; }

    [Required, MaxLength(30)]
    public string CurrentState { get; set; } = "LoggedOut";

    public int ActiveSeconds { get; set; }

    public int BreakSeconds { get; set; }

    public int IdleSeconds { get; set; }

    public DateTime LastEventUtc { get; set; }

    [MaxLength(150)]
    public string? LastDeviceName { get; set; }
}
