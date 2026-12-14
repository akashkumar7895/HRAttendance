using System.ComponentModel.DataAnnotations;

namespace HRAttendance.DesktopApi.Models;

public sealed class DesktopLoginRequest
{
    [Required]
    public string Identifier { get; set; } = string.Empty; // Email or EmployeeCode

    [Required]
    public string Password { get; set; } = string.Empty;

    public string? Organization { get; set; } // Optional organization name / code / admin email check

    public string? DeviceName { get; set; }

    public string? OsPlatform { get; set; }

    public string? AppVersion { get; set; }
}

public sealed class DesktopLoginResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public DateTime ExpiresUtc { get; set; }
    public int DefaultIdleThresholdSeconds { get; set; } = 300;
    public OrganizationInfoDto Organization { get; set; } = new();
    public EmployeeProfileDto Employee { get; set; } = new();
    public DesktopWorkSummaryDto TodaySummary { get; set; } = new();
}

public sealed class OrganizationInfoDto
{
    public int OrganizationId { get; set; }
    public string OrganizationName { get; set; } = string.Empty;
    public string? OrganizationEmail { get; set; }
}

public sealed class EmployeeProfileDto
{
    public int UserId { get; set; }
    public int EmployeeId { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string Designation { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
}

public sealed class DesktopSyncBatchRequest
{
    public string? DeviceName { get; set; }
    public List<DesktopSyncEventDto> Events { get; set; } = new();
}

public sealed class DesktopSyncEventDto
{
    [Required, MaxLength(64)]
    public string ClientEventId { get; set; } = string.Empty;

    [Required, MaxLength(30)]
    public string EventType { get; set; } = string.Empty; // Login, Working, Heartbeat, BreakStart, BreakEnd, IdleStart, IdleEnd, ClockOut, Logout

    public DateTime EventTimestampLocal { get; set; }

    public int ActiveDeltaSeconds { get; set; }

    public int BreakDeltaSeconds { get; set; }

    public int IdleDeltaSeconds { get; set; }

    [MaxLength(300)]
    public string? Notes { get; set; }
}

public sealed class DesktopSyncBatchResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public int AcceptedCount { get; set; }
    public int DuplicateCount { get; set; }
    public DesktopWorkSummaryDto TodaySummary { get; set; } = new();
}

public sealed class DesktopWorkSummaryDto
{
    public int OrganizationId { get; set; }
    public string OrganizationName { get; set; } = string.Empty;
    public int EmployeeId { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public DateTime WorkDate { get; set; }
    public string CurrentState { get; set; } = "LoggedOut";
    public TimeSpan? FirstLoginTime { get; set; }
    public TimeSpan? LastActivityTime { get; set; }
    public TimeSpan? ClockOutTime { get; set; }
    public int ActiveSeconds { get; set; }
    public int BreakSeconds { get; set; }
    public int IdleSeconds { get; set; }
    public string? LastDeviceName { get; set; }
    public DateTime? LastSyncedUtc { get; set; }
}

public sealed class DesktopLogoutRequest
{
    public string? DeviceName { get; set; }
    public List<DesktopSyncEventDto> PendingEvents { get; set; } = new();
}
