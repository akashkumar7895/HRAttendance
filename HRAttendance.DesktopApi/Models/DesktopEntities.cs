using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace HRAttendance.DesktopApi.Models;

[Table("DesktopSessions")]
public class DesktopSession
{
    public int Id { get; set; }

    [Required, MaxLength(128)]
    public string SessionTokenHash { get; set; } = string.Empty;

    public int OrganizationId { get; set; }

    public int EmployeeId { get; set; }

    public int UserId { get; set; }

    [MaxLength(150)]
    public string? DeviceName { get; set; }

    [MaxLength(50)]
    public string? OsPlatform { get; set; }

    [MaxLength(30)]
    public string? AppVersion { get; set; }

    public DateTime LoginUtc { get; set; }

    public DateTime LastHeartbeatUtc { get; set; }

    public DateTime ExpiresUtc { get; set; }

    public DateTime? LogoutUtc { get; set; }

    public bool IsActive { get; set; } = true;
}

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

[Table("DesktopSyncEvents")]
public class DesktopSyncEvent
{
    public long Id { get; set; }

    [Required, MaxLength(64)]
    public string ClientEventId { get; set; } = string.Empty;

    public int OrganizationId { get; set; }

    public int EmployeeId { get; set; }

    [Required, MaxLength(30)]
    public string EventType { get; set; } = string.Empty;

    public DateTime EventTimestampLocal { get; set; }

    public int ActiveDeltaSeconds { get; set; }

    public int BreakDeltaSeconds { get; set; }

    public int IdleDeltaSeconds { get; set; }

    [MaxLength(300)]
    public string? Notes { get; set; }

    public DateTime SyncedAtUtc { get; set; }
}
