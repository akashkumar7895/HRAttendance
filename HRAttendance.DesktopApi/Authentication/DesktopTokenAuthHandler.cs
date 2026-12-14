using System.Security.Claims;
using System.Text.Encodings.Web;
using HRAttendance.DesktopApi.Data;
using HRAttendance.DesktopApi.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HRAttendance.DesktopApi.Authentication;

public sealed class DesktopTokenAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "DesktopBearer";

    private readonly DesktopApiDbContext _db;

    public DesktopTokenAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        DesktopApiDbContext db)
        : base(options, logger, encoder)
    {
        _db = db;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authHeader = Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var rawToken = authHeader["Bearer ".Length..].Trim();
        if (string.IsNullOrEmpty(rawToken))
        {
            return AuthenticateResult.Fail("Empty bearer token.");
        }

        var tokenHash = DesktopAuthService.HashToken(rawToken);
        var nowUtc = DateTime.UtcNow;

        var session = await _db.DesktopSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SessionTokenHash == tokenHash && s.IsActive && s.ExpiresUtc > nowUtc);

        if (session == null)
        {
            return AuthenticateResult.Fail("Invalid or expired desktop session.");
        }

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == session.UserId);
        var emp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == session.EmployeeId);

        if (user == null || user.IsBlocked || emp == null || !emp.IsActive)
        {
            return AuthenticateResult.Fail("User or employee account is inactive or blocked.");
        }

        var orgOwner = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == session.OrganizationId);
        var orgName = !string.IsNullOrWhiteSpace(orgOwner?.CompanyName)
            ? orgOwner.CompanyName.Trim()
            : (!string.IsNullOrWhiteSpace(orgOwner?.Name) ? orgOwner.Name.Trim() : $"Organization #{session.OrganizationId}");

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, emp.FullName),
            new(ClaimTypes.Email, emp.Email),
            new(ClaimTypes.Role, user.Role),
            new("SessionId", session.Id.ToString()),
            new("OrganizationId", session.OrganizationId.ToString()),
            new("OrganizationName", orgName),
            new("EmployeeId", emp.Id.ToString()),
            new("EmployeeCode", emp.EmployeeCode),
            new("Department", emp.Department),
            new("Designation", emp.Designation)
        };

        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, SchemeName);
        return AuthenticateResult.Success(ticket);
    }
}
