using System.Security.Cryptography;
using System.Text;
using HRAttendance.DesktopApi.Data;
using HRAttendance.DesktopApi.Models;
using Microsoft.EntityFrameworkCore;

namespace HRAttendance.DesktopApi.Services;

public sealed class DesktopAuthService
{
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private readonly DesktopApiDbContext _db;
    private readonly IConfiguration _config;

    public DesktopAuthService(DesktopApiDbContext db, IConfiguration config)
    {
        _db = db;
        _config = config;
    }

    public static string HashToken(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public async Task<(bool Ok, string Error, DesktopLoginResponse? Response)> LoginAsync(
        DesktopLoginRequest req,
        CancellationToken ct = default)
    {
        var identifier = (req.Identifier ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(identifier) || string.IsNullOrEmpty(req.Password))
        {
            return (false, "Email/Employee Code and password are required.", null);
        }

        var user = await _db.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == identifier, ct);

        if (user == null)
        {
            var matchedEmpEmails = await _db.Employees
                .AsNoTracking()
                .Where(e => e.IsActive && e.EmployeeCode.ToLower() == identifier)
                .Select(e => e.Email.ToLower())
                .ToListAsync(ct);

            if (matchedEmpEmails.Count > 0)
            {
                user = await _db.Users
                    .FirstOrDefaultAsync(u => u.Role == "Employee" && matchedEmpEmails.Contains(u.Email.ToLower()), ct);
            }
        }

        if (user == null)
        {
            return (false, "Incorrect email/employee code or password.", null);
        }

        if (user.IsBlocked)
        {
            return (false, "Your account is blocked. Please contact your administrator.", null);
        }

        var nowUtc = DateTime.UtcNow;
        if (user.LockoutEndUtc.HasValue && user.LockoutEndUtc.Value > nowUtc)
        {
            var mins = Math.Max(1, (int)Math.Ceiling((user.LockoutEndUtc.Value - nowUtc).TotalMinutes));
            return (false, $"Account temporarily locked. Try again in {mins} minute(s).", null);
        }

        bool validPassword = BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash);
        if (!validPassword)
        {
            user.FailedLoginAttempts += 1;
            if (user.FailedLoginAttempts >= MaxFailedAttempts)
            {
                user.LockoutEndUtc = nowUtc.Add(LockoutDuration);
                user.FailedLoginAttempts = 0;
            }
            await _db.SaveChangesAsync(ct);
            return (false, "Incorrect email/employee code or password.", null);
        }

        if (user.FailedLoginAttempts > 0 || user.LockoutEndUtc.HasValue)
        {
            user.FailedLoginAttempts = 0;
            user.LockoutEndUtc = null;
            await _db.SaveChangesAsync(ct);
        }

        var employee = await _db.Employees
            .AsNoTracking()
            .Where(e => e.Email.ToLower() == user.Email.ToLower())
            .OrderByDescending(e => e.IsActive)
            .ThenBy(e => e.Id)
            .FirstOrDefaultAsync(ct);

        if (employee == null || !employee.IsActive)
        {
            return (false, "No active employee profile found for this account. Please contact HR.", null);
        }

        int orgId = employee.HrUserId > 0
            ? employee.HrUserId
            : (user.OrganizationAdminId ?? user.CreatedByUserId ?? user.Id);

        var orgOwner = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == orgId, ct);

        var orgName = !string.IsNullOrWhiteSpace(orgOwner?.CompanyName)
            ? orgOwner.CompanyName.Trim()
            : (!string.IsNullOrWhiteSpace(orgOwner?.Name) ? orgOwner.Name.Trim() : $"Organization #{orgId}");

        if (!string.IsNullOrWhiteSpace(req.Organization))
        {
            var requestedOrg = req.Organization.Trim();
            bool orgMatches =
                string.Equals(requestedOrg, orgId.ToString(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(requestedOrg, orgName, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(orgOwner?.Email) && string.Equals(requestedOrg, orgOwner.Email.Trim(), StringComparison.OrdinalIgnoreCase));

            if (!orgMatches)
            {
                return (false, "Your account does not belong to the specified organization.", null);
            }
        }

        var expiryDays = _config.GetValue<int?>("DesktopApi:SessionExpiryDays") ?? 30;
        var idleThreshold = _config.GetValue<int?>("DesktopApi:DefaultIdleThresholdSeconds") ?? 300;
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var tokenHash = HashToken(rawToken);
        var expiresUtc = nowUtc.AddDays(Math.Max(1, expiryDays));

        var session = new DesktopSession
        {
            SessionTokenHash = tokenHash,
            OrganizationId = orgId,
            EmployeeId = employee.Id,
            UserId = user.Id,
            DeviceName = string.IsNullOrWhiteSpace(req.DeviceName) ? Environment.MachineName : req.DeviceName.Trim(),
            OsPlatform = string.IsNullOrWhiteSpace(req.OsPlatform) ? "Desktop" : req.OsPlatform.Trim(),
            AppVersion = string.IsNullOrWhiteSpace(req.AppVersion) ? "1.0.0" : req.AppVersion.Trim(),
            LoginUtc = nowUtc,
            LastHeartbeatUtc = nowUtc,
            ExpiresUtc = expiresUtc,
            IsActive = true
        };
        _db.DesktopSessions.Add(session);
        await _db.SaveChangesAsync(ct);

        var todayIst = DesktopTimeHelper.TodayIst;
        var todayLog = await _db.DesktopWorkLogs
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.OrganizationId == orgId && w.EmployeeId == employee.Id && w.WorkDate == todayIst, ct);

        var response = new DesktopLoginResponse
        {
            Success = true,
            Message = "Login successful.",
            Token = rawToken,
            ExpiresUtc = expiresUtc,
            DefaultIdleThresholdSeconds = idleThreshold,
            Organization = new OrganizationInfoDto
            {
                OrganizationId = orgId,
                OrganizationName = orgName,
                OrganizationEmail = orgOwner?.Email
            },
            Employee = new EmployeeProfileDto
            {
                UserId = user.Id,
                EmployeeId = employee.Id,
                EmployeeCode = employee.EmployeeCode,
                FullName = employee.FullName,
                Email = employee.Email,
                Department = employee.Department,
                Designation = employee.Designation,
                Role = user.Role
            },
            TodaySummary = new DesktopWorkSummaryDto
            {
                OrganizationId = orgId,
                OrganizationName = orgName,
                EmployeeId = employee.Id,
                EmployeeCode = employee.EmployeeCode,
                EmployeeName = employee.FullName,
                Department = employee.Department,
                WorkDate = todayIst,
                CurrentState = todayLog?.CurrentState ?? "LoggedOut",
                FirstLoginTime = todayLog?.FirstLoginTime,
                LastActivityTime = todayLog?.LastActivityTime,
                ClockOutTime = todayLog?.ClockOutTime,
                ActiveSeconds = todayLog?.ActiveSeconds ?? 0,
                BreakSeconds = todayLog?.BreakSeconds ?? 0,
                IdleSeconds = todayLog?.IdleSeconds ?? 0,
                LastDeviceName = todayLog?.LastDeviceName,
                LastSyncedUtc = todayLog?.LastEventUtc
            }
        };

        return (true, string.Empty, response);
    }

    public async Task<bool> RevokeSessionAsync(int sessionId, CancellationToken ct = default)
    {
        var session = await _db.DesktopSessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session == null) return false;
        session.IsActive = false;
        session.LogoutUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }
}
