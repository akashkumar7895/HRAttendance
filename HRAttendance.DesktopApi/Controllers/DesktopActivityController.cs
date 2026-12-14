using System.Security.Claims;
using HRAttendance.DesktopApi.Models;
using HRAttendance.DesktopApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendance.DesktopApi.Controllers;

[ApiController]
[Authorize]
[Route("api/desktop")]
public class DesktopActivityController : ControllerBase
{
    private readonly DesktopActivityService _activityService;

    public DesktopActivityController(DesktopActivityService activityService)
    {
        _activityService = activityService;
    }

    private int OrganizationId => int.TryParse(User.FindFirstValue("OrganizationId"), out var v) ? v : 0;
    private int EmployeeId => int.TryParse(User.FindFirstValue("EmployeeId"), out var v) ? v : 0;
    private int SessionId => int.TryParse(User.FindFirstValue("SessionId"), out var v) ? v : 0;

    [HttpPost("activity/sync")]
    public async Task<IActionResult> Sync([FromBody] DesktopSyncBatchRequest request, CancellationToken ct)
    {
        if (OrganizationId <= 0 || EmployeeId <= 0 || SessionId <= 0)
            return Unauthorized();

        var result = await _activityService.SyncBatchAsync(
            OrganizationId,
            EmployeeId,
            SessionId,
            request?.DeviceName,
            request?.Events ?? new List<DesktopSyncEventDto>(),
            ct);

        return Ok(result);
    }

    [HttpGet("activity/today")]
    public async Task<IActionResult> GetToday(CancellationToken ct)
    {
        if (OrganizationId <= 0 || EmployeeId <= 0)
            return Unauthorized();

        var summary = await _activityService.GetTodaySummaryAsync(OrganizationId, EmployeeId, ct);
        return Ok(summary);
    }

    [HttpGet("activity/history")]
    public async Task<IActionResult> GetHistory([FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate, CancellationToken ct)
    {
        if (OrganizationId <= 0 || EmployeeId <= 0)
            return Unauthorized();

        var end = (toDate ?? DesktopTimeHelper.TodayIst).Date;
        var start = (fromDate ?? end.AddDays(-30)).Date;
        if (end < start) (start, end) = (end, start);

        var items = await _activityService.GetEmployeeHistoryAsync(OrganizationId, EmployeeId, start, end, ct);
        return Ok(new { organizationId = OrganizationId, employeeId = EmployeeId, items });
    }

    [HttpGet("organization/activity")]
    [Authorize(Roles = "Admin,HR,SuperAdmin")]
    public async Task<IActionResult> GetOrganizationActivity([FromQuery] DateTime? date, CancellationToken ct)
    {
        if (OrganizationId <= 0)
            return Unauthorized();

        var targetDate = (date ?? DesktopTimeHelper.TodayIst).Date;
        var items = await _activityService.GetOrganizationActivityAsync(OrganizationId, targetDate, ct);
        return Ok(new { organizationId = OrganizationId, date = targetDate, items });
    }
}
