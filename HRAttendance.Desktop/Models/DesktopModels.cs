using System.Text.Json;

namespace HRAttendance.Desktop.Models;

public sealed class AppConfig
{
    public string ApiBaseUrl { get; set; } = "http://localhost:5150";
    public int IdleThresholdSeconds { get; set; } = 300;
    public int SyncIntervalSeconds { get; set; } = 300;

    public static AppConfig Load()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (cfg != null) return cfg;
            }
        }
        catch
        {
            // Fallback to defaults
        }
        return new AppConfig();
    }
}

public sealed class AuthSession
{
    public string Token { get; set; } = string.Empty;
    public DateTime ExpiresUtc { get; set; }
    public int DefaultIdleThresholdSeconds { get; set; } = 300;
    public OrganizationInfoDto Organization { get; set; } = new();
    public EmployeeProfileDto Employee { get; set; } = new();
}

public sealed class DesktopLoginRequest
{
    public string Identifier { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? Organization { get; set; }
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

public sealed class DesktopSyncEventDto
{
    public string ClientEventId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public DateTime EventTimestampLocal { get; set; }
    public int ActiveDeltaSeconds { get; set; }
    public int BreakDeltaSeconds { get; set; }
    public int IdleDeltaSeconds { get; set; }
    public string? Notes { get; set; }
}

public sealed class DesktopSyncBatchRequest
{
    public string? DeviceName { get; set; }
    public List<DesktopSyncEventDto> Events { get; set; } = new();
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

    public string WorkDateDisplay => WorkDate.ToString("dd-MMM-yyyy");
    public string ActiveDisplay => FormatDuration(ActiveSeconds);
    public string BreakDisplay => FormatDuration(BreakSeconds);
    public string IdleDisplay => FormatDuration(IdleSeconds);
    public string TotalDisplay => FormatDuration(ActiveSeconds + BreakSeconds + IdleSeconds);

    public static string FormatDuration(int totalSeconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, totalSeconds));
        return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
    }
}

public sealed class DesktopHistoryResponse
{
    public int OrganizationId { get; set; }
    public int EmployeeId { get; set; }
    public List<DesktopWorkSummaryDto> Items { get; set; } = new();
}

public sealed class DesktopLogoutRequest
{
    public string? DeviceName { get; set; }
    public List<DesktopSyncEventDto> PendingEvents { get; set; } = new();
}

public sealed class QueuedSyncEvent
{
    public long Id { get; set; }
    public string ClientEventId { get; set; } = string.Empty;
    public int OrganizationId { get; set; }
    public int EmployeeId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public DateTime EventTimestampLocal { get; set; }
    public int ActiveDeltaSeconds { get; set; }
    public int BreakDeltaSeconds { get; set; }
    public int IdleDeltaSeconds { get; set; }
    public string? Notes { get; set; }
}
