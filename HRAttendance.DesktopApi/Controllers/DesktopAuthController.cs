using System.Security.Claims;
using HRAttendance.DesktopApi.Models;
using HRAttendance.DesktopApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendance.DesktopApi.Controllers;

[ApiController]
[Route("api/desktop/auth")]
public class DesktopAuthController : ControllerBase
{
    private readonly DesktopAuthService _authService;
    private readonly DesktopActivityService _activityService;

    public DesktopAuthController(DesktopAuthService authService, DesktopActivityService activityService)
    {
        _authService = authService;
        _activityService = activityService;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] DesktopLoginRequest request, CancellationToken ct)
    {
        var (ok, error, response) = await _authService.LoginAsync(request, ct);
        if (!ok || response == null)
        {
            return Unauthorized(new { success = false, message = error });
        }
        return Ok(response);
    }

    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout([FromBody] DesktopLogoutRequest? request, CancellationToken ct)
    {
        var orgId = GetIntClaim("OrganizationId");
        var empId = GetIntClaim("EmployeeId");
        var sessionId = GetIntClaim("SessionId");

        if (orgId <= 0 || empId <= 0 || sessionId <= 0)
        {
            return Unauthorized();
        }

        if (request?.PendingEvents != null && request.PendingEvents.Count > 0)
        {
            await _activityService.SyncBatchAsync(orgId, empId, sessionId, request.DeviceName, request.PendingEvents, ct);
        }

        await _authService.RevokeSessionAsync(sessionId, ct);
        return Ok(new { success = true, message = "Logged out successfully." });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var orgId = GetIntClaim("OrganizationId");
        var empId = GetIntClaim("EmployeeId");
        if (orgId <= 0 || empId <= 0) return Unauthorized();

        var summary = await _activityService.GetTodaySummaryAsync(orgId, empId, ct);
        return Ok(new
        {
            userId = GetIntClaim(ClaimTypes.NameIdentifier),
            employeeId = empId,
            employeeCode = User.FindFirstValue("EmployeeCode") ?? string.Empty,
            fullName = User.FindFirstValue(ClaimTypes.Name) ?? string.Empty,
            email = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
            role = User.FindFirstValue(ClaimTypes.Role) ?? string.Empty,
            department = User.FindFirstValue("Department") ?? string.Empty,
            designation = User.FindFirstValue("Designation") ?? string.Empty,
            organizationId = orgId,
            organizationName = User.FindFirstValue("OrganizationName") ?? string.Empty,
            todaySummary = summary
        });
    }

    private int GetIntClaim(string type)
        => int.TryParse(User.FindFirstValue(type), out var val) ? val : 0;
}
