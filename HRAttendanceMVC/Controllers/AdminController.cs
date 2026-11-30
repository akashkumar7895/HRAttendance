using System.Security.Claims;
using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminController : Controller
{
    private readonly IUserRepository _userRepository;
    private readonly IDashboardService _dashboardService;
    private readonly IAuditLogService _auditLogService;
    private readonly IHrInvitationService _invitationService;
    private readonly AppDbContext _db;

    public AdminController(
        IUserRepository userRepository,
        IDashboardService dashboardService,
        IAuditLogService auditLogService,
        IHrInvitationService invitationService,
        AppDbContext db)
    {
        _userRepository = userRepository;
        _dashboardService = dashboardService;
        _auditLogService = auditLogService;
        _invitationService = invitationService;
        _db = db;
    }

    private int CurrentUserId =>
        int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

    private int OrgId => PermissionConstants.GetOrganizationScopeId(User) ?? CurrentUserId;
    private string? CurrentEmail => User.FindFirst(ClaimTypes.Email)?.Value;
    private string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

    private async Task<User?> GetCurrentOrgAdminAsync(CancellationToken cancellationToken = default)
    {
        return await _userRepository.GetByIdAsNoTrackingAsync(OrgId, cancellationToken)
            ?? await _userRepository.GetByIdAsNoTrackingAsync(CurrentUserId, cancellationToken);
    }

    private bool BelongsToOrgHr(User? target) =>
        target != null
        && string.Equals(target.Role, DomainStatusNames.RoleHR, StringComparison.OrdinalIgnoreCase)
        && (target.OrganizationAdminId == OrgId || (target.OrganizationAdminId == null && target.CreatedByUserId == OrgId));

    private async Task<bool> BelongsToOrgEmployeeUserAsync(User? target, CancellationToken cancellationToken = default)
    {
        if (target == null || !string.Equals(target.Role, DomainStatusNames.RoleEmployee, StringComparison.OrdinalIgnoreCase))
            return false;

        if (target.OrganizationAdminId == OrgId)
            return true;

        var email = target.Email.Trim().ToLowerInvariant();
        return await _db.Employees.AsNoTracking()
            .AnyAsync(e => e.HrUserId == OrgId && e.Email.ToLower() == email, cancellationToken);
    }

    // =========================================================================
    // 1. ORGANIZATION ADMIN CONTROL PANEL
    // =========================================================================
    public async Task<IActionResult> Index(CancellationToken cancellationToken = default)
    {
        var adminUser = await GetCurrentOrgAdminAsync(cancellationToken);
        var orgName = string.IsNullOrWhiteSpace(adminUser?.CompanyName) ? "My Organization" : adminUser!.CompanyName!.Trim();

        var hrs = await _db.Users.AsNoTracking()
            .Where(u => u.Role == DomainStatusNames.RoleHR
                && (u.OrganizationAdminId == OrgId || (u.OrganizationAdminId == null && u.CreatedByUserId == OrgId)))
            .OrderByDescending(u => u.CreatedAt)
            .ToListAsync(cancellationToken);

        var totalEmployees = await _db.Employees.AsNoTracking().CountAsync(e => e.HrUserId == OrgId, cancellationToken);
        var orgEmpEmails = await _db.Employees.AsNoTracking()
            .Where(e => e.HrUserId == OrgId)
            .Select(e => e.Email.ToLower())
            .ToListAsync(cancellationToken);

        var empLoginsCount = await _db.Users.AsNoTracking()
            .CountAsync(u => u.Role == DomainStatusNames.RoleEmployee
                && (u.OrganizationAdminId == OrgId || orgEmpEmails.Contains(u.Email.ToLower())), cancellationToken);

        var summary = await _dashboardService.GetDashboardSummaryAsync(OrgId);
        var totalPayrolls = await _db.Payrolls.AsNoTracking()
            .CountAsync(p => p.HrUserId == OrgId || (p.Employee != null && p.Employee.HrUserId == OrgId), cancellationToken);

        var vm = new OrgAdminDashboardViewModel
        {
            OrganizationName = orgName,
            TotalHrs = hrs.Count,
            ActiveHrs = hrs.Count(h => !h.IsBlocked),
            TotalEmployees = totalEmployees,
            ActiveEmployees = summary.ActiveEmployees,
            EmployeeLoginsCount = empLoginsCount,
            TodayPresent = summary.TodayPresent,
            PendingLeaves = summary.PendingLeaves,
            TotalPayrolls = totalPayrolls,
            RecentHrs = hrs.Take(10).ToList()
        };

        return View(vm);
    }

    // =========================================================================
    // 2. MANAGE ORGANIZATION HR ACCOUNTS
    // =========================================================================
    public async Task<IActionResult> Hrs(string? search, string? status, CancellationToken cancellationToken = default)
    {
        var hrs = await _db.Users.AsNoTracking()
            .Where(u => u.Role == DomainStatusNames.RoleHR
                && (u.OrganizationAdminId == OrgId || (u.OrganizationAdminId == null && u.CreatedByUserId == OrgId)))
            .OrderBy(u => u.Name)
            .ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            hrs = hrs.Where(u => u.Name.ToLower().Contains(term) || u.Email.ToLower().Contains(term)).ToList();
        }

        if (status == "Active")
            hrs = hrs.Where(u => !u.IsBlocked).ToList();
        else if (status == "Blocked")
            hrs = hrs.Where(u => u.IsBlocked).ToList();

        var adminUser = await GetCurrentOrgAdminAsync(cancellationToken);
        ViewBag.OrganizationName = string.IsNullOrWhiteSpace(adminUser?.CompanyName) ? "My Organization" : adminUser!.CompanyName!.Trim();
        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = status ?? "All";
        return View(hrs);
    }

    [HttpGet]
    public IActionResult CreateHr()
    {
        return View(new CreateOrgHrDto
        {
            SelectedPermissions = PermissionConstants.ParsePermissions(null, DomainStatusNames.RoleHR).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateHr(CreateOrgHrDto dto, CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid)
        {
            return View(dto);
        }

        if (!PasswordPolicyHelper.IsStrong(dto.Password, out var policyError))
        {
            ModelState.AddModelError(nameof(CreateOrgHrDto.Password), policyError);
            return View(dto);
        }

        var normalizedEmail = dto.Email.Trim();
        if (await _userRepository.UserExistsAsync(normalizedEmail, cancellationToken))
        {
            ModelState.AddModelError(nameof(CreateOrgHrDto.Email), "This email is already registered.");
            return View(dto);
        }

        var adminUser = await GetCurrentOrgAdminAsync(cancellationToken);
        var permissionsCsv = dto.SelectedPermissions.Count > 0
            ? string.Join(",", dto.SelectedPermissions.Distinct(StringComparer.OrdinalIgnoreCase))
            : PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleHR);

        var hr = new User
        {
            Name = dto.Name.Trim(),
            Email = normalizedEmail,
            CompanyName = adminUser?.CompanyName,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
            Role = DomainStatusNames.RoleHR,
            Permissions = permissionsCsv,
            IsBlocked = false,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = CurrentUserId > 0 ? CurrentUserId : null,
            OrganizationAdminId = OrgId,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };

        await _userRepository.AddUserAsync(hr, cancellationToken);
        await _auditLogService.LogAsync(
            "OrgHrCreated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleAdmin,
            "User", hr.Id.ToString(),
            $"Organization Admin created HR '{hr.Email}' for org #{OrgId}.",
            ClientIp, cancellationToken);

        TempData["Success"] = $"HR account '{hr.Name}' created successfully.";
        return RedirectToAction(nameof(Hrs));
    }

    [HttpGet]
    public async Task<IActionResult> EditHr(int id, CancellationToken cancellationToken = default)
    {
        var hr = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (!BelongsToOrgHr(hr))
        {
            return NotFound();
        }

        return View(new EditOrgHrDto
        {
            Id = hr!.Id,
            Name = hr.Name,
            Email = hr.Email,
            IsBlocked = hr.IsBlocked,
            SelectedPermissions = PermissionConstants.ParsePermissions(hr.Permissions, hr.Role).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditHr(int id, EditOrgHrDto dto, CancellationToken cancellationToken = default)
    {
        if (id != dto.Id) return BadRequest();
        if (!ModelState.IsValid) return View(dto);

        var hr = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (!BelongsToOrgHr(hr)) return NotFound();

        var normalizedEmail = dto.Email.Trim();
        var existingByEmail = await _userRepository.GetByEmailAsync(normalizedEmail, cancellationToken);
        if (existingByEmail != null && existingByEmail.Id != hr!.Id)
        {
            ModelState.AddModelError(nameof(EditOrgHrDto.Email), "Another user is already using this email address.");
            return View(dto);
        }

        if (!string.IsNullOrWhiteSpace(dto.NewPassword) && !PasswordPolicyHelper.IsStrong(dto.NewPassword, out var policyError))
        {
            ModelState.AddModelError(nameof(EditOrgHrDto.NewPassword), policyError);
            return View(dto);
        }

        hr!.Name = dto.Name.Trim();
        hr.Email = normalizedEmail;
        hr.IsBlocked = dto.IsBlocked;
        hr.OrganizationAdminId = OrgId;
        hr.Permissions = string.Join(",", dto.SelectedPermissions.Distinct(StringComparer.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(dto.NewPassword))
        {
            hr.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
            hr.SecurityStamp = Guid.NewGuid().ToString("N");
        }
        else if (hr.IsBlocked)
        {
            hr.SecurityStamp = Guid.NewGuid().ToString("N");
        }

        await _userRepository.UpdateUserAsync(hr, cancellationToken);
        await _auditLogService.LogAsync(
            "OrgHrUpdated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleAdmin,
            "User", hr.Id.ToString(),
            $"Organization Admin updated HR '{hr.Email}' (Blocked={hr.IsBlocked}).",
            ClientIp, cancellationToken);

        TempData["Success"] = $"HR account '{hr.Name}' updated successfully.";
        return RedirectToAction(nameof(Hrs));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleBlockHr(int id, CancellationToken cancellationToken = default)
    {
        var hr = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (!BelongsToOrgHr(hr))
        {
            TempData["Error"] = "HR account not found in your organization.";
            return RedirectToAction(nameof(Hrs));
        }

        hr!.IsBlocked = !hr.IsBlocked;
        hr.SecurityStamp = Guid.NewGuid().ToString("N");
        await _userRepository.UpdateUserAsync(hr, cancellationToken);

        await _auditLogService.LogAsync(
            hr.IsBlocked ? "OrgHrBlocked" : "OrgHrUnblocked",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleAdmin,
            "User", hr.Id.ToString(),
            $"{(hr.IsBlocked ? "Blocked" : "Unblocked")} HR '{hr.Email}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = hr.IsBlocked
            ? $"HR account '{hr.Name}' has been BLOCKED."
            : $"HR account '{hr.Name}' has been UNBLOCKED.";
        return RedirectToAction(nameof(Hrs));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteHr(int id, CancellationToken cancellationToken = default)
    {
        var hr = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (!BelongsToOrgHr(hr))
        {
            TempData["Error"] = "HR account not found in your organization.";
            return RedirectToAction(nameof(Hrs));
        }

        // Preserve any company records owned under a legacy HR's Id by assigning them to the Org Admin
        if (hr!.Id != OrgId)
        {
            var emps = await _db.Employees.Where(e => e.HrUserId == hr.Id).ToListAsync(cancellationToken);
            foreach (var e in emps) e.HrUserId = OrgId;

            var lts = await _db.LeaveTypes.Where(l => l.HrUserId == hr.Id).ToListAsync(cancellationToken);
            foreach (var l in lts) l.HrUserId = OrgId;

            var pays = await _db.Payrolls.Where(p => p.HrUserId == hr.Id).ToListAsync(cancellationToken);
            foreach (var p in pays) p.HrUserId = OrgId;

            if (emps.Count > 0 || lts.Count > 0 || pays.Count > 0)
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
        }

        await _userRepository.DeleteUserAsync(id, cancellationToken);
        await _auditLogService.LogAsync(
            "OrgHrDeleted",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleAdmin,
            "User", id.ToString(),
            $"Organization Admin deleted HR '{hr.Email}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = $"HR account '{hr.Name}' deleted successfully.";
        return RedirectToAction(nameof(Hrs));
    }

    // =========================================================================
    // 3. INVITE HR TO ORGANIZATION
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> Invitations(CancellationToken cancellationToken = default)
    {
        var invitations = await _db.HrInvitations.AsNoTracking()
            .Where(i => i.Role == DomainStatusNames.RoleHR
                && (i.OrganizationAdminId == OrgId || i.InvitedByUserId == CurrentUserId))
            .OrderByDescending(i => i.CreatedAtUtc)
            .Take(30)
            .ToListAsync(cancellationToken);

        return View(invitations);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateInvitation(string name, string email, CancellationToken cancellationToken = default)
    {
        var adminUser = await GetCurrentOrgAdminAsync(cancellationToken);
        var result = await _invitationService.CreateInvitationAsync(
            name,
            email,
            adminUser?.CompanyName,
            DomainStatusNames.RoleHR,
            CurrentUserId,
            cancellationToken,
            organizationAdminId: OrgId);

        if (!result.Success)
        {
            TempData["Error"] = result.Message;
            return RedirectToAction(nameof(Invitations));
        }

        var inviteUrl = Url.Action("AcceptInvite", "Account", new { token = result.RawToken }, Request.Scheme);
        TempData["InviteUrl"] = inviteUrl;
        TempData["Success"] = result.Message;

        await _auditLogService.LogAsync(
            "OrgHrInvited",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleAdmin,
            "HrInvitation", null,
            $"Organization Admin invited '{email}' as HR for org #{OrgId}.",
            ClientIp, cancellationToken);

        return RedirectToAction(nameof(Invitations));
    }

    // =========================================================================
    // 4. MANAGE COMPANY EMPLOYEE LOGIN ACCOUNTS
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> EmployeeAccounts(CancellationToken cancellationToken = default)
    {
        var adminUser = await GetCurrentOrgAdminAsync(cancellationToken);
        var orgName = string.IsNullOrWhiteSpace(adminUser?.CompanyName) ? "My Organization" : adminUser!.CompanyName!.Trim();

        var employees = await _db.Employees.AsNoTracking()
            .Where(e => e.HrUserId == OrgId)
            .OrderBy(e => e.FirstName)
            .ToListAsync(cancellationToken);

        var empEmails = employees.Select(e => e.Email.Trim().ToLowerInvariant()).ToHashSet();

        var employeeUsers = await _db.Users.AsNoTracking()
            .Where(u => u.Role == DomainStatusNames.RoleEmployee
                && (u.OrganizationAdminId == OrgId || empEmails.Contains(u.Email.ToLower())))
            .OrderBy(u => u.Name)
            .ToListAsync(cancellationToken);

        var existingLoginEmails = employeeUsers.Select(u => u.Email.Trim().ToLowerInvariant()).ToHashSet();
        var withoutLogin = employees
            .Where(e => e.IsActive && !existingLoginEmails.Contains(e.Email.Trim().ToLowerInvariant()))
            .ToList();

        var empDict = employees
            .GroupBy(e => e.Email.Trim().ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var vm = new OrgEmployeeAccountsViewModel
        {
            OrganizationName = orgName,
            EmployeeUsers = employeeUsers,
            EmployeesWithoutLogin = withoutLogin,
            EmployeesByEmail = empDict
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateEmployeeAccount(CreateOrgEmployeeLoginDto dto, CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Please select an active employee and provide a valid password (min 8 characters).";
            return RedirectToAction(nameof(EmployeeAccounts));
        }

        if (!PasswordPolicyHelper.IsStrong(dto.Password, out var policyError))
        {
            TempData["Error"] = policyError;
            return RedirectToAction(nameof(EmployeeAccounts));
        }

        var employee = await _db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == dto.EmployeeId && e.HrUserId == OrgId, cancellationToken);
        if (employee == null)
        {
            TempData["Error"] = "Employee not found in your organization.";
            return RedirectToAction(nameof(EmployeeAccounts));
        }

        if (await _userRepository.UserExistsAsync(employee.Email, cancellationToken))
        {
            TempData["Error"] = $"A login account already exists for '{employee.Email}'.";
            return RedirectToAction(nameof(EmployeeAccounts));
        }

        var adminUser = await GetCurrentOrgAdminAsync(cancellationToken);
        var perms = dto.SelectedPermissions.Count > 0
            ? string.Join(",", dto.SelectedPermissions.Distinct(StringComparer.OrdinalIgnoreCase))
            : PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleEmployee);

        var empUser = new User
        {
            Name = employee.FullName.Trim(),
            Email = employee.Email.Trim(),
            CompanyName = adminUser?.CompanyName,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
            Role = DomainStatusNames.RoleEmployee,
            Permissions = perms,
            IsBlocked = false,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = CurrentUserId > 0 ? CurrentUserId : null,
            OrganizationAdminId = OrgId,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };

        await _userRepository.AddUserAsync(empUser, cancellationToken);
        await _auditLogService.LogAsync(
            "OrgEmployeeLoginCreated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleAdmin,
            "User", empUser.Id.ToString(),
            $"Created Employee login for '{empUser.Email}' ({employee.EmployeeCode}).",
            ClientIp, cancellationToken);

        TempData["Success"] = $"Login account created for {employee.FullName}.";
        return RedirectToAction(nameof(EmployeeAccounts));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleBlockEmployeeAccount(int id, CancellationToken cancellationToken = default)
    {
        var empUser = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (!await BelongsToOrgEmployeeUserAsync(empUser, cancellationToken))
        {
            TempData["Error"] = "Employee account not found in your organization.";
            return RedirectToAction(nameof(EmployeeAccounts));
        }

        empUser!.IsBlocked = !empUser.IsBlocked;
        empUser.SecurityStamp = Guid.NewGuid().ToString("N");
        await _userRepository.UpdateUserAsync(empUser, cancellationToken);

        await _auditLogService.LogAsync(
            empUser.IsBlocked ? "OrgEmployeeLoginBlocked" : "OrgEmployeeLoginUnblocked",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleAdmin,
            "User", empUser.Id.ToString(),
            $"{(empUser.IsBlocked ? "Blocked" : "Unblocked")} Employee login '{empUser.Email}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = empUser.IsBlocked
            ? $"Employee login '{empUser.Name}' has been BLOCKED."
            : $"Employee login '{empUser.Name}' has been UNBLOCKED.";
        return RedirectToAction(nameof(EmployeeAccounts));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteEmployeeAccount(int id, CancellationToken cancellationToken = default)
    {
        var empUser = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (!await BelongsToOrgEmployeeUserAsync(empUser, cancellationToken))
        {
            TempData["Error"] = "Employee account not found in your organization.";
            return RedirectToAction(nameof(EmployeeAccounts));
        }

        await _userRepository.DeleteUserAsync(id, cancellationToken);
        await _auditLogService.LogAsync(
            "OrgEmployeeLoginDeleted",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleAdmin,
            "User", id.ToString(),
            $"Deleted Employee login '{empUser!.Email}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = $"Employee login '{empUser.Name}' deleted successfully.";
        return RedirectToAction(nameof(EmployeeAccounts));
    }
}
