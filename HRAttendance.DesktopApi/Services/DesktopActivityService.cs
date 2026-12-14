using HRAttendance.DesktopApi.Data;
using HRAttendance.DesktopApi.Models;
using Microsoft.EntityFrameworkCore;

namespace HRAttendance.DesktopApi.Services;

public sealed class DesktopActivityService
{
    private readonly DesktopApiDbContext _db;

    public DesktopActivityService(DesktopApiDbContext db)
    {
        _db = db;
    }

    public async Task<DesktopSyncBatchResponse> SyncBatchAsync(
        int organizationId,
        int employeeId,
        int sessionId,
        string? deviceName,
        List<DesktopSyncEventDto> events,
        CancellationToken ct = default)
    {
        var sanitized = (events ?? new List<DesktopSyncEventDto>())
            .Where(e => !string.IsNullOrWhiteSpace(e.ClientEventId) && !string.IsNullOrWhiteSpace(e.EventType))
            .Select(e => new DesktopSyncEventDto
            {
                ClientEventId = e.ClientEventId.Trim(),
                EventType = e.EventType.Trim(),
                EventTimestampLocal = e.EventTimestampLocal == default ? DesktopTimeHelper.NowIst : e.EventTimestampLocal,
                ActiveDeltaSeconds = Math.Max(0, e.ActiveDeltaSeconds),
                BreakDeltaSeconds = Math.Max(0, e.BreakDeltaSeconds),
                IdleDeltaSeconds = Math.Max(0, e.IdleDeltaSeconds),
                Notes = e.Notes?.Trim()
            })
            .OrderBy(e => e.EventTimestampLocal)
            .ToList();

        int acceptedCount = 0;
        int duplicateCount = 0;
        var nowUtc = DateTime.UtcNow;

        if (sanitized.Count > 0)
        {
            var incomingIds = sanitized.Select(e => e.ClientEventId).Distinct().ToList();
            var existingIds = (await _db.DesktopSyncEvents
                .AsNoTracking()
                .Where(x => incomingIds.Contains(x.ClientEventId))
                .Select(x => x.ClientEventId)
                .ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);

            var newEvents = new List<DesktopSyncEvent>();
            foreach (var ev in sanitized)
            {
                if (!existingIds.Add(ev.ClientEventId))
                {
                    duplicateCount++;
                    continue;
                }

                newEvents.Add(new DesktopSyncEvent
                {
                    ClientEventId = ev.ClientEventId,
                    OrganizationId = organizationId,
                    EmployeeId = employeeId,
                    EventType = ev.EventType,
                    EventTimestampLocal = ev.EventTimestampLocal,
                    ActiveDeltaSeconds = ev.ActiveDeltaSeconds,
                    BreakDeltaSeconds = ev.BreakDeltaSeconds,
                    IdleDeltaSeconds = ev.IdleDeltaSeconds,
                    Notes = ev.Notes,
                    SyncedAtUtc = nowUtc
                });
                acceptedCount++;
            }

            if (newEvents.Count > 0)
            {
                _db.DesktopSyncEvents.AddRange(newEvents);

                foreach (var dayGroup in newEvents.GroupBy(e => e.EventTimestampLocal.Date))
                {
                    var workDate = dayGroup.Key;
                    var ordered = dayGroup.OrderBy(e => e.EventTimestampLocal).ToList();

                    var workLog = await _db.DesktopWorkLogs
                        .FirstOrDefaultAsync(w => w.OrganizationId == organizationId
                            && w.EmployeeId == employeeId
                            && w.WorkDate == workDate, ct);

                    if (workLog == null)
                    {
                        workLog = new DesktopWorkLog
                        {
                            OrganizationId = organizationId,
                            EmployeeId = employeeId,
                            WorkDate = workDate,
                            CurrentState = "Working"
                        };
                        _db.DesktopWorkLogs.Add(workLog);
                    }

                    foreach (var ev in ordered)
                    {
                        var evTime = ev.EventTimestampLocal.TimeOfDay;
                        workLog.ActiveSeconds += ev.ActiveDeltaSeconds;
                        workLog.BreakSeconds += ev.BreakDeltaSeconds;
                        workLog.IdleSeconds += ev.IdleDeltaSeconds;
                        workLog.LastActivityTime = evTime;
                        workLog.LastEventUtc = nowUtc;
                        if (!string.IsNullOrWhiteSpace(deviceName))
                            workLog.LastDeviceName = deviceName.Trim();

                        var evTypeLower = ev.EventType.ToLowerInvariant();
                        switch (evTypeLower)
                        {
                            case "login":
                            case "clockin":
                            case "working":
                            case "idleend":
                            case "breakend":
                                workLog.CurrentState = "Working";
                                if (evTypeLower == "clockin" || evTypeLower == "working")
                                    workLog.ClockOutTime = null;
                                if (!workLog.FirstLoginTime.HasValue || evTime < workLog.FirstLoginTime.Value)
                                    workLog.FirstLoginTime = evTime;
                                break;

                            case "breakstart":
                                workLog.CurrentState = "OnBreak";
                                break;

                            case "idlestart":
                                workLog.CurrentState = "Idle";
                                break;

                            case "clockout":
                                workLog.CurrentState = "ClockedOut";
                                workLog.ClockOutTime = evTime;
                                break;

                            case "logout":
                                workLog.CurrentState = "LoggedOut";
                                break;
                        }
                    }
                }
            }
        }

        var session = await _db.DesktopSessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session != null)
        {
            session.LastHeartbeatUtc = nowUtc;
        }

        await _db.SaveChangesAsync(ct);

        var summary = await GetTodaySummaryAsync(organizationId, employeeId, ct);
        return new DesktopSyncBatchResponse
        {
            Success = true,
            Message = $"Synced {acceptedCount} event(s).",
            AcceptedCount = acceptedCount,
            DuplicateCount = duplicateCount,
            TodaySummary = summary
        };
    }

    public async Task<DesktopWorkSummaryDto> GetTodaySummaryAsync(
        int organizationId,
        int employeeId,
        CancellationToken ct = default)
    {
        var today = DesktopTimeHelper.TodayIst;
        var emp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        var orgOwner = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == organizationId, ct);
        var orgName = !string.IsNullOrWhiteSpace(orgOwner?.CompanyName)
            ? orgOwner.CompanyName.Trim()
            : (!string.IsNullOrWhiteSpace(orgOwner?.Name) ? orgOwner.Name.Trim() : $"Organization #{organizationId}");

        var log = await _db.DesktopWorkLogs
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.OrganizationId == organizationId && w.EmployeeId == employeeId && w.WorkDate == today, ct);

        return new DesktopWorkSummaryDto
        {
            OrganizationId = organizationId,
            OrganizationName = orgName,
            EmployeeId = employeeId,
            EmployeeCode = emp?.EmployeeCode ?? string.Empty,
            EmployeeName = emp?.FullName ?? string.Empty,
            Department = emp?.Department ?? string.Empty,
            WorkDate = today,
            CurrentState = log?.CurrentState ?? "LoggedOut",
            FirstLoginTime = log?.FirstLoginTime,
            LastActivityTime = log?.LastActivityTime,
            ClockOutTime = log?.ClockOutTime,
            ActiveSeconds = log?.ActiveSeconds ?? 0,
            BreakSeconds = log?.BreakSeconds ?? 0,
            IdleSeconds = log?.IdleSeconds ?? 0,
            LastDeviceName = log?.LastDeviceName,
            LastSyncedUtc = log?.LastEventUtc
        };
    }

    public async Task<List<DesktopWorkSummaryDto>> GetEmployeeHistoryAsync(
        int organizationId,
        int employeeId,
        DateTime fromDate,
        DateTime toDate,
        CancellationToken ct = default)
    {
        var emp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        var orgOwner = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == organizationId, ct);
        var orgName = !string.IsNullOrWhiteSpace(orgOwner?.CompanyName)
            ? orgOwner.CompanyName.Trim()
            : (!string.IsNullOrWhiteSpace(orgOwner?.Name) ? orgOwner.Name.Trim() : $"Organization #{organizationId}");

        var logs = await _db.DesktopWorkLogs
            .AsNoTracking()
            .Where(w => w.OrganizationId == organizationId
                && w.EmployeeId == employeeId
                && w.WorkDate >= fromDate.Date
                && w.WorkDate <= toDate.Date)
            .OrderByDescending(w => w.WorkDate)
            .ToListAsync(ct);

        return logs.Select(log => new DesktopWorkSummaryDto
        {
            OrganizationId = organizationId,
            OrganizationName = orgName,
            EmployeeId = employeeId,
            EmployeeCode = emp?.EmployeeCode ?? string.Empty,
            EmployeeName = emp?.FullName ?? string.Empty,
            Department = emp?.Department ?? string.Empty,
            WorkDate = log.WorkDate,
            CurrentState = log.CurrentState,
            FirstLoginTime = log.FirstLoginTime,
            LastActivityTime = log.LastActivityTime,
            ClockOutTime = log.ClockOutTime,
            ActiveSeconds = log.ActiveSeconds,
            BreakSeconds = log.BreakSeconds,
            IdleSeconds = log.IdleSeconds,
            LastDeviceName = log.LastDeviceName,
            LastSyncedUtc = log.LastEventUtc
        }).ToList();
    }

    public async Task<List<DesktopWorkSummaryDto>> GetOrganizationActivityAsync(
        int organizationId,
        DateTime date,
        CancellationToken ct = default)
    {
        var targetDate = date.Date;
        var orgOwner = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == organizationId, ct);
        var orgName = !string.IsNullOrWhiteSpace(orgOwner?.CompanyName)
            ? orgOwner.CompanyName.Trim()
            : (!string.IsNullOrWhiteSpace(orgOwner?.Name) ? orgOwner.Name.Trim() : $"Organization #{organizationId}");

        var employees = await _db.Employees
            .AsNoTracking()
            .Where(e => e.HrUserId == organizationId)
            .ToDictionaryAsync(e => e.Id, ct);

        var logs = await _db.DesktopWorkLogs
            .AsNoTracking()
            .Where(w => w.OrganizationId == organizationId && w.WorkDate == targetDate)
            .OrderBy(w => w.EmployeeId)
            .ToListAsync(ct);

        return logs.Select(log =>
        {
            employees.TryGetValue(log.EmployeeId, out var emp);
            return new DesktopWorkSummaryDto
            {
                OrganizationId = organizationId,
                OrganizationName = orgName,
                EmployeeId = log.EmployeeId,
                EmployeeCode = emp?.EmployeeCode ?? string.Empty,
                EmployeeName = emp?.FullName ?? $"Employee #{log.EmployeeId}",
                Department = emp?.Department ?? string.Empty,
                WorkDate = log.WorkDate,
                CurrentState = log.CurrentState,
                FirstLoginTime = log.FirstLoginTime,
                LastActivityTime = log.LastActivityTime,
                ClockOutTime = log.ClockOutTime,
                ActiveSeconds = log.ActiveSeconds,
                BreakSeconds = log.BreakSeconds,
                IdleSeconds = log.IdleSeconds,
                LastDeviceName = log.LastDeviceName,
                LastSyncedUtc = log.LastEventUtc
            };
        }).ToList();
    }
}
