using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace HRAttendanceMVC.Controllers;

[Route("api/[controller]")]
[ApiController]
public class BiometricController : ControllerBase
{
    private readonly IAttendanceService _attendanceService;
    private readonly IAuditLogService _auditLogService;
    private readonly IConfiguration _configuration;
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<BiometricController> _logger;
    private readonly AppDbContext? _db;

    public BiometricController(
        IAttendanceService attendanceService,
        IAuditLogService auditLogService,
        IConfiguration configuration,
        IMemoryCache memoryCache,
        ILogger<BiometricController> logger,
        AppDbContext? db = null)
    {
        _attendanceService = attendanceService;
        _auditLogService = auditLogService;
        _configuration = configuration;
        _memoryCache = memoryCache;
        _logger = logger;
        _db = db;
    }

    /// <summary>
    /// Handshake and Health Check for Realtime Biometric Device.
    /// </summary>
    [HttpGet("realtime")]
    [HttpGet("status")]
    [AllowAnonymous]
    public IActionResult Handshake()
    {
        return Ok(new
        {
            status = "online",
            server = "HR Attendance Cloud Realtime Biometric Server",
            serverTime = TimeHelper.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            deviceSupported = "REALTIME Power of Biometrics (WiFi / LAN)",
            authRequired = true,
            message = "Ready to accept authenticated biometric punch streams."
        });
    }

    /// <summary>
    /// Authenticated Cloud Push Receiver for Realtime Biometric Machine.
    /// Validates device API key (X-Biometric-Key) and replay window before recording punches.
    /// </summary>
    [HttpPost("realtime")]
    [HttpPost("punch")]
    [EnableRateLimiting("biometric")]
    public async Task<IActionResult> RecordPunch([FromBody] JsonElement? jsonBody = null)
    {
        if (!IsValidDeviceApiKey(out var authError))
        {
            await _auditLogService.LogAsync(
                "BiometricAuthRejected",
                details: authError,
                ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());
            return Unauthorized(new { success = false, message = authError });
        }

        try
        {
            string? userId = null;
            string? employeeName = null;
            string? punchTimeStr = null;
            string? punchType = null;
            string? deviceId = "Realtime-WiFi";
            int? tenantHrUserId = null;

            if (jsonBody.HasValue && jsonBody.Value.ValueKind == JsonValueKind.Object)
            {
                var root = jsonBody.Value;
                if (root.TryGetProperty("employeeSerialNumber", out var u) || root.TryGetProperty("serialNumber", out u) || root.TryGetProperty("userId", out u) || root.TryGetProperty("enrollid", out u) || root.TryGetProperty("id", out u))
                    userId = u.ToString();

                if (root.TryGetProperty("employeeName", out var n) || root.TryGetProperty("empName", out n) || root.TryGetProperty("name", out n) || root.TryGetProperty("userName", out n))
                    employeeName = n.ToString();

                if (root.TryGetProperty("time", out var t) || root.TryGetProperty("attTime", out t) || root.TryGetProperty("punchTime", out t) || root.TryGetProperty("datetime", out t))
                    punchTimeStr = t.ToString();

                if (root.TryGetProperty("status", out var s) || root.TryGetProperty("type", out s) || root.TryGetProperty("inout", out s))
                    punchType = s.ToString();

                if (root.TryGetProperty("device", out var d) || root.TryGetProperty("deviceId", out d) || root.TryGetProperty("sn", out d))
                    deviceId = d.ToString();

                if (root.TryGetProperty("hrUserId", out var h) && int.TryParse(h.ToString(), out var parsedHr))
                    tenantHrUserId = parsedHr;
            }

            if (Request.HasFormContentType)
            {
                if (string.IsNullOrEmpty(userId))
                {
                    userId = Request.Form["employeeSerialNumber"].FirstOrDefault()
                          ?? Request.Form["serialNumber"].FirstOrDefault()
                          ?? Request.Form["userId"].FirstOrDefault()
                          ?? Request.Form["enrollid"].FirstOrDefault();
                }

                if (string.IsNullOrEmpty(employeeName))
                {
                    employeeName = Request.Form["employeeName"].FirstOrDefault()
                                ?? Request.Form["name"].FirstOrDefault();
                }

                if (string.IsNullOrEmpty(punchTimeStr))
                {
                    punchTimeStr = Request.Form["time"].FirstOrDefault()
                                ?? Request.Form["attTime"].FirstOrDefault()
                                ?? Request.Form["punchTime"].FirstOrDefault();
                }

                if (string.IsNullOrEmpty(punchType))
                {
                    punchType = Request.Form["type"].FirstOrDefault()
                             ?? Request.Form["status"].FirstOrDefault()
                             ?? Request.Form["inout"].FirstOrDefault();
                }
            }

            if (string.IsNullOrEmpty(userId))
                userId = Request.Query["employeeSerialNumber"].FirstOrDefault()
                      ?? Request.Query["serialNumber"].FirstOrDefault()
                      ?? Request.Query["userId"].FirstOrDefault()
                      ?? Request.Query["enrollid"].FirstOrDefault();
            if (string.IsNullOrEmpty(employeeName))
                employeeName = Request.Query["employeeName"].FirstOrDefault()
                            ?? Request.Query["name"].FirstOrDefault();
            if (string.IsNullOrEmpty(punchTimeStr))
                punchTimeStr = Request.Query["time"].FirstOrDefault();
            if (string.IsNullOrEmpty(punchType))
                punchType = Request.Query["type"].FirstOrDefault();

            if (string.IsNullOrEmpty(userId) && string.IsNullOrEmpty(employeeName))
            {
                return BadRequest(new { success = false, message = "Missing employee serial number or name (serialNumber/userId/employeeName required)." });
            }

            DateTime punchTime = TimeHelper.Now;
            if (!string.IsNullOrWhiteSpace(punchTimeStr) && DateTime.TryParse(punchTimeStr, out var parsed))
            {
                punchTime = parsed;
            }

            var replayToken = (!string.IsNullOrWhiteSpace(userId) ? userId : employeeName)!.Trim().ToLowerInvariant();
            // Replay protection: prevent identical duplicate punch submissions within configured window
            var replaySeconds = _configuration.GetValue<int?>("BiometricAuth:ReplayWindowSeconds") ?? 120;
            var replayKey = $"bio_replay:{deviceId}:{replayToken}:{punchTime:yyyyMMddHHmmss}";
            if (_memoryCache.TryGetValue(replayKey, out _))
            {
                return Conflict(new { success = false, message = "Duplicate biometric punch rejected (replay protection)." });
            }
            _memoryCache.Set(replayKey, true, TimeSpan.FromSeconds(Math.Max(30, replaySeconds)));

            if (_db != null)
            {
                var checkSerial = (userId ?? string.Empty).Trim();
                var strippedSerial = checkSerial.TrimStart('0');
                var checkName = string.IsNullOrWhiteSpace(employeeName) ? null : employeeName.Trim().ToLower();
                var empHrId = await _db.Employees.AsNoTracking()
                    .Where(e => e.IsActive
                        && (!tenantHrUserId.HasValue || e.HrUserId == tenantHrUserId.Value)
                        && ((!string.IsNullOrEmpty(checkSerial) && e.EmployeeSerialNumber != null &&
                                (e.EmployeeSerialNumber == checkSerial || e.EmployeeSerialNumber == strippedSerial))
                            || (checkName != null && (e.FirstName + " " + e.LastName).ToLower() == checkName)))
                    .Select(e => (int?)e.HrUserId)
                    .FirstOrDefaultAsync();

                var policyHrId = empHrId ?? tenantHrUserId;
                if (policyHrId.HasValue && policyHrId.Value > 0)
                {
                    var modes = await OrganizationAttendancePolicyHelper.GetModesForOrgAsync(_db, policyHrId.Value);
                    if (!modes.AllowBiometric)
                    {
                        return StatusCode(403, new { success = false, message = "Biometric attendance is currently disabled by Admin/HR." });
                    }
                }
            }

            var result = await _attendanceService.RecordBiometricPunchAsync(userId ?? string.Empty, punchTime, punchType, deviceId, tenantHrUserId, employeeName);

            if (result.Success)
            {
                _logger.LogInformation("Biometric punch logged successfully for employee {UserId} ({EmployeeName}) at {PunchTime}", userId, employeeName, punchTime);
                await _auditLogService.LogAsync(
                    "BiometricPunch",
                    entityType: "Attendance",
                    entityId: result.Data?.Id.ToString(),
                    details: $"Device={deviceId}, EmployeeSerialNumber={userId}, EmployeeName={employeeName}, Time={punchTime:yyyy-MM-dd HH:mm:ss}",
                    ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

                return Ok(new
                {
                    success = true,
                    message = result.Message,
                    attendanceId = result.Data?.Id,
                    employeeId = result.Data?.EmployeeId,
                    punchTime = punchTime.ToString("hh:mm tt"),
                    source = "Biometric Machine"
                });
            }

            return BadRequest(new { success = false, message = result.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing biometric punch request.");
            return StatusCode(500, new { success = false, message = "Server error processing biometric punch." });
        }
    }

    /// <summary>
    /// Authorized Test Simulator for Admin / HR only.
    /// Anonymous users cannot trigger attendance creation via simulation.
    /// </summary>
    [HttpPost("simulate")]
    [Authorize(Roles = "Admin,HR")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SimulateTestPunch([FromForm] string? employeeSerialNumber, [FromForm] string? employeeName, [FromForm] string? employeeCode, [FromForm] string? punchType)
    {
        string empSerialOrCode = !string.IsNullOrWhiteSpace(employeeSerialNumber)
            ? employeeSerialNumber
            : (employeeCode ?? "1");
        DateTime now = TimeHelper.Now;

        int? hrScope = PermissionConstants.GetOrganizationScopeId(User);

        var result = await _attendanceService.RecordBiometricPunchAsync(empSerialOrCode, now, punchType, "REALTIME Bio-Device (Authorized Sim)", hrScope, employeeName);

        return Ok(new
        {
            success = result.Success,
            message = result.Message,
            simulatedEmployee = !string.IsNullOrWhiteSpace(employeeName) ? $"{empSerialOrCode} ({employeeName})" : empSerialOrCode,
            simulatedTime = now.ToString("hh:mm:ss tt"),
            source = "Biometric Machine"
        });
    }

    private bool IsValidDeviceApiKey(out string error)
    {
        var configuredKey = _configuration["BiometricAuth:ApiKey"];
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            error = "Biometric API authentication is not configured on the server.";
            return false;
        }

        var providedKey = Request.Headers["X-Biometric-Key"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(providedKey))
        {
            error = "Missing X-Biometric-Key device authentication header.";
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(configuredKey);
        var actualBytes = Encoding.UTF8.GetBytes(providedKey);
        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            error = "Invalid biometric device key.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
