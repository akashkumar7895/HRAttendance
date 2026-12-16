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

[Authorize(Roles = "SuperAdmin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class SuperAdminController : Controller
{
    private readonly IUserRepository _userRepository;
    private readonly IContactService _contactService;
    private readonly ISystemSettingService _systemSettingService;
    private readonly IAuditLogService _auditLogService;
    private readonly IHrInvitationService _invitationService;
    private readonly AppDbContext _db;

    public SuperAdminController(
        IUserRepository userRepository,
        IContactService contactService,
        ISystemSettingService systemSettingService,
        IAuditLogService auditLogService,
        IHrInvitationService invitationService,
        AppDbContext db)
    {
        _userRepository = userRepository;
        _contactService = contactService;
        _systemSettingService = systemSettingService;
        _auditLogService = auditLogService;
        _invitationService = invitationService;
        _db = db;
    }

    private int CurrentUserId =>
        int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

    private string? CurrentEmail => User.FindFirst(ClaimTypes.Email)?.Value;
    private string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

    private static string NormalizeCompanyDisplay(User u) =>
        string.IsNullOrWhiteSpace(u.CompanyName) ? "Default Company" : u.CompanyName.Trim();

    private IActionResult RedirectToReturnTarget(string? returnTo)
    {
        return returnTo switch
        {
            "SuperAdmins" => RedirectToAction(nameof(SuperAdmins)),
            "Admins" => RedirectToAction(nameof(Admins)),
            _ => RedirectToAction(nameof(Admins))
        };
    }

    // =========================================================================
    // 1. SUPER ADMIN (OWNER) CONTROL PANEL
    // =========================================================================
    public async Task<IActionResult> Index(CancellationToken cancellationToken = default)
    {
        var users = await _userRepository.GetAllUsersAsync(cancellationToken);
        var settings = await _systemSettingService.GetSettingsAsync();
        var totalEmployees = await _db.Employees.AsNoTracking().CountAsync(cancellationToken);
        var totalMessages = await _db.ContactMessages.AsNoTracking().CountAsync(cancellationToken);

        var empCountsByOrg = await _db.Employees
            .AsNoTracking()
            .GroupBy(e => e.HrUserId)
            .Select(g => new { OrgId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.OrgId, x => x.Count, cancellationToken);

        var admins = users
            .Where(u => u.Role == DomainStatusNames.RoleAdmin)
            .OrderBy(u => u.Name)
            .ToList();

        var hrCountByOrg = users
            .Where(u => u.Role == DomainStatusNames.RoleHR)
            .GroupBy(u => PermissionConstants.ResolveOrganizationId(u.Role, u.Id, u.OrganizationAdminId, u.CreatedByUserId))
            .ToDictionary(g => g.Key, g => g.Count());

        var adminOverviews = admins
            .Select(u =>
            {
                var orgId = PermissionConstants.ResolveOrganizationId(u.Role, u.Id, u.OrganizationAdminId, u.CreatedByUserId);
                return new HrAccountOverviewDto
                {
                    UserId = u.Id,
                    Name = u.Name,
                    Email = u.Email,
                    Role = u.Role,
                    CompanyName = NormalizeCompanyDisplay(u),
                    IsBlocked = u.IsBlocked,
                    EmployeeCount = empCountsByOrg.GetValueOrDefault(orgId, 0),
                    LeaveTypeCount = hrCountByOrg.GetValueOrDefault(orgId, 0) // Used to display HR count in org overview
                };
            })
            .ToList();

        var companyCount = admins
            .Select(NormalizeCompanyDisplay)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var vm = new SuperAdminDashboardViewModel
        {
            TotalUsers = users.Count,
            TotalSuperAdmins = users.Count(u => u.Role == DomainStatusNames.RoleSuperAdmin),
            TotalAdmins = admins.Count,
            BlockedUsers = users.Count(u => u.IsBlocked && (u.Role == DomainStatusNames.RoleAdmin || u.Role == DomainStatusNames.RoleSuperAdmin)),
            TotalHrUsers = users.Count(u => u.Role == DomainStatusNames.RoleHR),
            TotalEmployeeUsers = users.Count(u => u.Role == DomainStatusNames.RoleEmployee),
            TotalCompanies = companyCount,
            TotalEmployees = totalEmployees,
            TotalContactMessages = totalMessages,
            MaintenanceMode = settings.MaintenanceMode,
            HrOverviews = adminOverviews
        };

        return View(vm);
    }

    // =========================================================================
    // 2. MANAGE SUPER ADMIN (OWNER) ACCOUNTS
    // =========================================================================
    public async Task<IActionResult> SuperAdmins(string? search, string? status, CancellationToken cancellationToken = default)
    {
        var owners = await _userRepository.GetUsersByRoleAsync(DomainStatusNames.RoleSuperAdmin, cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            owners = owners.Where(u =>
                u.Name.ToLower().Contains(term) ||
                u.Email.ToLower().Contains(term)).ToList();
        }

        if (status == "Active")
            owners = owners.Where(u => !u.IsBlocked).ToList();
        else if (status == "Blocked")
            owners = owners.Where(u => u.IsBlocked).ToList();

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = status ?? "All";
        ViewBag.CurrentUserId = CurrentUserId;
        return View(owners);
    }

    [HttpGet]
    public IActionResult CreateSuperAdmin()
    {
        return View(new CreateUserDto
        {
            Role = DomainStatusNames.RoleSuperAdmin,
            CompanyName = "System",
            SelectedPermissions = PermissionConstants.AllModules.Select(m => m.Key).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateSuperAdmin(CreateUserDto dto, CancellationToken cancellationToken = default)
    {
        dto.Role = DomainStatusNames.RoleSuperAdmin;
        ModelState.Remove(nameof(CreateUserDto.Role));

        if (!ModelState.IsValid)
        {
            return View(dto);
        }

        if (!PasswordPolicyHelper.IsStrong(dto.Password, out var policyError))
        {
            ModelState.AddModelError(nameof(CreateUserDto.Password), policyError);
            return View(dto);
        }

        var normalizedEmail = dto.Email.Trim();
        if (await _userRepository.UserExistsAsync(normalizedEmail, cancellationToken))
        {
            ModelState.AddModelError(nameof(CreateUserDto.Email), "This email is already registered.");
            return View(dto);
        }

        var owner = new User
        {
            Name = dto.Name.Trim(),
            Email = normalizedEmail,
            CompanyName = string.IsNullOrWhiteSpace(dto.CompanyName) ? "System" : dto.CompanyName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
            Role = DomainStatusNames.RoleSuperAdmin,
            Permissions = PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleSuperAdmin),
            IsBlocked = false,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = CurrentUserId > 0 ? CurrentUserId : null,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };

        await _userRepository.AddUserAsync(owner, cancellationToken);
        await _auditLogService.LogAsync(
            "SuperAdminCreated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", owner.Id.ToString(),
            $"Created SuperAdmin owner '{owner.Email}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = $"SuperAdmin owner '{owner.Name}' created successfully.";
        return RedirectToAction(nameof(SuperAdmins));
    }

    // =========================================================================
    // 3. MANAGE CLIENT ORGANIZATION ADMIN ACCOUNTS
    // =========================================================================
    public async Task<IActionResult> Admins(string? search, string? status, CancellationToken cancellationToken = default)
    {
        var admins = await _userRepository.GetUsersByRoleAsync(DomainStatusNames.RoleAdmin, cancellationToken);
        var allUsers = await _userRepository.GetAllUsersAsync(cancellationToken);

        var hrCountByOrg = allUsers
            .Where(u => u.Role == DomainStatusNames.RoleHR)
            .GroupBy(u => PermissionConstants.ResolveOrganizationId(u.Role, u.Id, u.OrganizationAdminId, u.CreatedByUserId))
            .ToDictionary(g => g.Key, g => g.Count());

        var empCountByOrg = await _db.Employees.AsNoTracking()
            .GroupBy(e => e.HrUserId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            admins = admins.Where(u =>
                u.Name.ToLower().Contains(term) ||
                u.Email.ToLower().Contains(term) ||
                (u.CompanyName != null && u.CompanyName.ToLower().Contains(term))).ToList();
        }

        if (status == "Active")
            admins = admins.Where(u => !u.IsBlocked).ToList();
        else if (status == "Blocked")
            admins = admins.Where(u => u.IsBlocked).ToList();

        ViewBag.HrCounts = hrCountByOrg;
        ViewBag.EmployeeCounts = empCountByOrg;
        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = status ?? "All";
        ViewBag.CurrentUserId = CurrentUserId;
        return View(admins);
    }

    [HttpGet]
    public IActionResult CreateAdmin()
    {
        return View(new CreateUserDto
        {
            Role = DomainStatusNames.RoleAdmin,
            SelectedPermissions = PermissionConstants.AllModules.Select(m => m.Key).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateAdmin(CreateUserDto dto, CancellationToken cancellationToken = default)
    {
        dto.Role = DomainStatusNames.RoleAdmin;
        ModelState.Remove(nameof(CreateUserDto.Role));

        if (string.IsNullOrWhiteSpace(dto.CompanyName))
        {
            ModelState.AddModelError(nameof(CreateUserDto.CompanyName), "Organization / Company Name is required.");
        }

        if (!ModelState.IsValid)
        {
            return View(dto);
        }

        if (!PasswordPolicyHelper.IsStrong(dto.Password, out var policyError))
        {
            ModelState.AddModelError(nameof(CreateUserDto.Password), policyError);
            return View(dto);
        }

        var normalizedEmail = dto.Email.Trim();
        if (await _userRepository.UserExistsAsync(normalizedEmail, cancellationToken))
        {
            ModelState.AddModelError(nameof(CreateUserDto.Email), "This email is already registered.");
            return View(dto);
        }

        var permissionsCsv = dto.SelectedPermissions.Count > 0
            ? string.Join(",", dto.SelectedPermissions.Distinct(StringComparer.OrdinalIgnoreCase))
            : PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleAdmin);

        var admin = new User
        {
            Name = dto.Name.Trim(),
            Email = normalizedEmail,
            CompanyName = dto.CompanyName!.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
            Role = DomainStatusNames.RoleAdmin,
            Permissions = permissionsCsv,
            IsBlocked = false,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = CurrentUserId > 0 ? CurrentUserId : null,
            OrganizationAdminId = null, // Root Admin of this client organization
            SecurityStamp = Guid.NewGuid().ToString("N")
        };

        await _userRepository.AddUserAsync(admin, cancellationToken);
        await _auditLogService.LogAsync(
            "AdminCreated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", admin.Id.ToString(),
            $"Created Organization Admin '{admin.Email}' for organization '{admin.CompanyName}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = $"Organization Admin '{admin.Name}' created for '{admin.CompanyName}'.";
        return RedirectToAction(nameof(Admins));
    }

    // =========================================================================
    // 4. EDIT / BLOCK / DELETE OWNER & CLIENT ORG ADMIN ACCOUNTS
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> EditUser(int id, string? returnTo = null, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (user == null || (user.Role != DomainStatusNames.RoleAdmin && user.Role != DomainStatusNames.RoleSuperAdmin))
        {
            return NotFound();
        }

        var dto = new EditUserDto
        {
            Id = user.Id,
            Name = user.Name,
            Email = user.Email,
            CompanyName = user.CompanyName,
            Role = user.Role,
            IsBlocked = user.IsBlocked,
            SelectedPermissions = PermissionConstants.ParsePermissions(user.Permissions, user.Role).ToList(),
            ReturnTo = returnTo ?? (user.Role == DomainStatusNames.RoleSuperAdmin ? "SuperAdmins" : "Admins")
        };

        return View(dto);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditUser(int id, EditUserDto dto, CancellationToken cancellationToken = default)
    {
        if (id != dto.Id)
        {
            return BadRequest();
        }

        if (dto.Role != DomainStatusNames.RoleAdmin && dto.Role != DomainStatusNames.RoleSuperAdmin)
        {
            ModelState.AddModelError(nameof(EditUserDto.Role), "SuperAdmin can only manage SuperAdmin and Organization Admin accounts.");
        }

        if (!ModelState.IsValid)
        {
            return View(dto);
        }

        var user = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (user == null || (user.Role != DomainStatusNames.RoleAdmin && user.Role != DomainStatusNames.RoleSuperAdmin))
        {
            return NotFound();
        }

        var normalizedEmail = dto.Email.Trim();
        var existingByEmail = await _userRepository.GetByEmailAsync(normalizedEmail, cancellationToken);
        if (existingByEmail != null && existingByEmail.Id != user.Id)
        {
            ModelState.AddModelError(nameof(EditUserDto.Email), "Another user is already using this email address.");
            return View(dto);
        }

        if (string.Equals(user.Role, DomainStatusNames.RoleSuperAdmin, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(dto.Role, DomainStatusNames.RoleSuperAdmin, StringComparison.OrdinalIgnoreCase))
        {
            var superAdminCount = await _db.Users.CountAsync(u => u.Role == DomainStatusNames.RoleSuperAdmin, cancellationToken);
            if (superAdminCount <= 1)
            {
                ModelState.AddModelError(nameof(EditUserDto.Role), "At least one SuperAdmin account must remain in the system.");
                return View(dto);
            }
        }

        if (id == CurrentUserId && dto.IsBlocked)
        {
            ModelState.AddModelError(nameof(EditUserDto.IsBlocked), "You cannot block your own currently signed-in account.");
            return View(dto);
        }

        if (!string.IsNullOrWhiteSpace(dto.NewPassword) && !PasswordPolicyHelper.IsStrong(dto.NewPassword, out var policyError))
        {
            ModelState.AddModelError(nameof(EditUserDto.NewPassword), policyError);
            return View(dto);
        }

        user.Name = dto.Name.Trim();
        user.Email = normalizedEmail;
        user.CompanyName = string.IsNullOrWhiteSpace(dto.CompanyName) ? null : dto.CompanyName.Trim();
        user.Role = dto.Role;
        user.IsBlocked = dto.IsBlocked;
        user.Permissions = dto.Role == DomainStatusNames.RoleSuperAdmin
            ? PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleSuperAdmin)
            : string.Join(",", dto.SelectedPermissions.Distinct(StringComparer.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(dto.NewPassword))
        {
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
            user.SecurityStamp = Guid.NewGuid().ToString("N");
        }
        else if (user.IsBlocked)
        {
            user.SecurityStamp = Guid.NewGuid().ToString("N");
        }

        await _userRepository.UpdateUserAsync(user, cancellationToken);
        await _auditLogService.LogAsync(
            "UserUpdated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", user.Id.ToString(),
            $"Updated {user.Role} '{user.Email}' (Blocked={user.IsBlocked}).",
            ClientIp, cancellationToken);

        TempData["Success"] = $"Account '{user.Name}' updated successfully.";
        return RedirectToReturnTarget(dto.ReturnTo);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleBlock(int id, string? returnTo = null, CancellationToken cancellationToken = default)
    {
        if (id == CurrentUserId)
        {
            TempData["Error"] = "You cannot block your own currently signed-in SuperAdmin account.";
            return RedirectToReturnTarget(returnTo);
        }

        var user = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (user == null || (user.Role != DomainStatusNames.RoleAdmin && user.Role != DomainStatusNames.RoleSuperAdmin))
        {
            TempData["Error"] = "Account not found.";
            return RedirectToReturnTarget(returnTo);
        }

        if (user.Role == DomainStatusNames.RoleSuperAdmin && !user.IsBlocked)
        {
            var activeSuperAdmins = await _db.Users.CountAsync(u => u.Role == DomainStatusNames.RoleSuperAdmin && !u.IsBlocked, cancellationToken);
            if (activeSuperAdmins <= 1)
            {
                TempData["Error"] = "Cannot block the last active SuperAdmin account.";
                return RedirectToReturnTarget(returnTo);
            }
        }

        user.IsBlocked = !user.IsBlocked;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await _userRepository.UpdateUserAsync(user, cancellationToken);

        await _auditLogService.LogAsync(
            user.IsBlocked ? "UserBlocked" : "UserUnblocked",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", user.Id.ToString(),
            $"{(user.IsBlocked ? "Blocked" : "Unblocked")} {user.Role} '{user.Email}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = user.IsBlocked
            ? $"{user.Role} account '{user.Name}' has been BLOCKED."
            : $"{user.Role} account '{user.Name}' has been UNBLOCKED.";

        return RedirectToReturnTarget(returnTo);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteUser(int id, string? returnTo = null, bool forceCascade = false, CancellationToken cancellationToken = default)
    {
        if (id == CurrentUserId)
        {
            TempData["Error"] = "You cannot delete your own currently signed-in SuperAdmin account.";
            return RedirectToReturnTarget(returnTo);
        }

        var user = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (user == null || (user.Role != DomainStatusNames.RoleAdmin && user.Role != DomainStatusNames.RoleSuperAdmin))
        {
            TempData["Error"] = "Account not found.";
            return RedirectToReturnTarget(returnTo);
        }

        if (string.Equals(user.Role, DomainStatusNames.RoleSuperAdmin, StringComparison.OrdinalIgnoreCase))
        {
            var superAdminCount = await _db.Users.CountAsync(u => u.Role == DomainStatusNames.RoleSuperAdmin, cancellationToken);
            if (superAdminCount <= 1)
            {
                TempData["Error"] = "Cannot delete the last SuperAdmin account.";
                return RedirectToReturnTarget(returnTo);
            }
        }

        bool hasEmployees = await _db.Employees.AnyAsync(e => e.HrUserId == id, cancellationToken);
        bool hasLeaveTypes = await _db.LeaveTypes.AnyAsync(l => l.HrUserId == id, cancellationToken);
        bool hasPayrolls = await _db.Payrolls.AnyAsync(p => p.HrUserId == id, cancellationToken);
        bool hasOrgMembers = await _db.Users.AnyAsync(u => u.OrganizationAdminId == id && u.Id != id, cancellationToken);

        if ((hasEmployees || hasLeaveTypes || hasPayrolls || hasOrgMembers) && !forceCascade)
        {
            TempData["Error"] = $"Cannot delete '{user.Name}' because organization data or HR/employee accounts are linked.";
            return RedirectToReturnTarget(returnTo);
        }

        if (forceCascade)
        {
            await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);

            var orgMemberIds = await _db.Users
                .Where(u => u.OrganizationAdminId == id && u.Id != id)
                .Select(u => u.Id)
                .ToListAsync(cancellationToken);
            var orgOwnerIds = orgMemberIds.Append(id).ToHashSet();

            var empIds = await _db.Employees.Where(e => orgOwnerIds.Contains(e.HrUserId)).Select(e => e.Id).ToListAsync(cancellationToken);
            var leaveTypeIds = await _db.LeaveTypes.Where(l => orgOwnerIds.Contains(l.HrUserId)).Select(l => l.Id).ToListAsync(cancellationToken);

            var payrolls = await _db.Payrolls.Where(p => orgOwnerIds.Contains(p.HrUserId) || empIds.Contains(p.EmployeeId)).ToListAsync(cancellationToken);
            if (payrolls.Count > 0) _db.Payrolls.RemoveRange(payrolls);

            var performanceAppraisals = await _db.PerformanceAppraisals.Where(a => orgOwnerIds.Contains(a.HrUserId) || empIds.Contains(a.EmployeeId)).ToListAsync(cancellationToken);
            if (performanceAppraisals.Count > 0) _db.PerformanceAppraisals.RemoveRange(performanceAppraisals);

            var appraisals = await _db.AppraisalNotifications.Where(a => orgOwnerIds.Contains(a.HrUserId) || empIds.Contains(a.EmployeeId)).ToListAsync(cancellationToken);
            if (appraisals.Count > 0) _db.AppraisalNotifications.RemoveRange(appraisals);

            var leaveRequests = await _db.LeaveRequests.Where(l => empIds.Contains(l.EmployeeId) || leaveTypeIds.Contains(l.LeaveTypeId)).ToListAsync(cancellationToken);
            if (leaveRequests.Count > 0) _db.LeaveRequests.RemoveRange(leaveRequests);

            var attendances = await _db.Attendances.Where(a => empIds.Contains(a.EmployeeId)).ToListAsync(cancellationToken);
            if (attendances.Count > 0) _db.Attendances.RemoveRange(attendances);

            var employees = await _db.Employees.Where(e => orgOwnerIds.Contains(e.HrUserId)).ToListAsync(cancellationToken);
            if (employees.Count > 0) _db.Employees.RemoveRange(employees);

            var leaveTypes = await _db.LeaveTypes.Where(l => orgOwnerIds.Contains(l.HrUserId)).ToListAsync(cancellationToken);
            if (leaveTypes.Count > 0) _db.LeaveTypes.RemoveRange(leaveTypes);

            var announcements = await _db.CompanyAnnouncements.Where(a => a.HrUserId.HasValue && orgOwnerIds.Contains(a.HrUserId.Value)).ToListAsync(cancellationToken);
            if (announcements.Count > 0) _db.CompanyAnnouncements.RemoveRange(announcements);

            var events = await _db.CompanyEvents.Where(e => e.HrUserId.HasValue && orgOwnerIds.Contains(e.HrUserId.Value)).ToListAsync(cancellationToken);
            if (events.Count > 0) _db.CompanyEvents.RemoveRange(events);

            var celebrations = await _db.EmployeeCelebrations.Where(c => c.HrUserId.HasValue && orgOwnerIds.Contains(c.HrUserId.Value)).ToListAsync(cancellationToken);
            if (celebrations.Count > 0) _db.EmployeeCelebrations.RemoveRange(celebrations);

            var posts = await _db.EngagementPosts.Where(p => p.HrUserId.HasValue && orgOwnerIds.Contains(p.HrUserId.Value)).ToListAsync(cancellationToken);
            if (posts.Count > 0) _db.EngagementPosts.RemoveRange(posts);

            var onboarding = await _db.OnboardingRecords.Where(o => o.HrUserId.HasValue && orgOwnerIds.Contains(o.HrUserId.Value)).ToListAsync(cancellationToken);
            if (onboarding.Count > 0) _db.OnboardingRecords.RemoveRange(onboarding);

            var offboarding = await _db.OffboardingRecords.Where(o => o.HrUserId.HasValue && orgOwnerIds.Contains(o.HrUserId.Value)).ToListAsync(cancellationToken);
            if (offboarding.Count > 0) _db.OffboardingRecords.RemoveRange(offboarding);

            var invites = await _db.HrInvitations.Where(i => orgOwnerIds.Contains(i.InvitedByUserId) || i.OrganizationAdminId == id).ToListAsync(cancellationToken);
            if (invites.Count > 0) _db.HrInvitations.RemoveRange(invites);

            var orgMembers = await _db.Users.Where(u => u.OrganizationAdminId == id && u.Id != id).ToListAsync(cancellationToken);
            if (orgMembers.Count > 0) _db.Users.RemoveRange(orgMembers);

            var trackedUser = await _db.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
            if (trackedUser != null) _db.Users.Remove(trackedUser);

            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        else
        {
            await _userRepository.DeleteUserAsync(id, cancellationToken);
        }

        await _auditLogService.LogAsync(
            forceCascade && (hasEmployees || hasLeaveTypes || hasPayrolls || hasOrgMembers) ? "UserCascadeDeleted" : "UserDeleted",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", id.ToString(),
            $"Deleted {user.Role} '{user.Email}' (Cascade={forceCascade}).",
            ClientIp, cancellationToken);

        TempData["Success"] = $"{user.Role} account '{user.Name}' deleted successfully.";
        return RedirectToReturnTarget(returnTo);
    }

    // =========================================================================
    // 5. CLIENT ORGANIZATIONS OVERVIEW (Aggregate Metrics Only - No Private HR Data)
    // =========================================================================
    public async Task<IActionResult> Companies(string? search, CancellationToken cancellationToken = default)
    {
        var companies = await BuildCompanyOverviewsAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            companies = companies.Where(c =>
                c.CompanyName.ToLower().Contains(term) ||
                c.OwnerNames.Any(n => n.ToLower().Contains(term))).ToList();
        }

        ViewBag.Search = search ?? string.Empty;
        return View(companies);
    }

    // =========================================================================
    // 6. SYSTEM SETTINGS MANAGEMENT
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> Settings()
    {
        var settings = await _systemSettingService.GetSettingsAsync();
        return View(settings);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(
        [Bind("Id,PlatformName,SupportEmail,FooterAddress,AllowPublicHrSignup,AllowPublicEmployeeSignup,MaintenanceMode,DefaultShiftStart,DefaultShiftEnd,MaxLeaveDaysPerRequest")]
        SystemSetting model,
        CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        await _systemSettingService.UpdateSettingsAsync(model);
        await _auditLogService.LogAsync(
            "SystemSettingsUpdated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "SystemSetting", model.Id.ToString(),
            $"Updated settings (MaintenanceMode={model.MaintenanceMode}, PublicEmpSignup={model.AllowPublicEmployeeSignup}).",
            ClientIp, cancellationToken);

        TempData["Success"] = "System settings saved successfully.";
        return RedirectToAction(nameof(Settings));
    }

    // =========================================================================
    // 7. CLIENT ORGANIZATION ADMIN INVITATIONS
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> Invitations(CancellationToken cancellationToken = default)
    {
        var allInvites = await _invitationService.GetRecentInvitationsAsync(50, cancellationToken);
        var adminInvites = allInvites.Where(i => i.Role == DomainStatusNames.RoleAdmin).Take(30).ToList();
        return View(adminInvites);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateInvitation(string name, string email, string? companyName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyName))
        {
            TempData["Error"] = "Organization / Company Name is required when inviting a client Admin.";
            return RedirectToAction(nameof(Invitations));
        }

        var result = await _invitationService.CreateInvitationAsync(
            name,
            email,
            companyName,
            DomainStatusNames.RoleAdmin,
            CurrentUserId,
            cancellationToken,
            organizationAdminId: null);

        if (!result.Success)
        {
            TempData["Error"] = result.Message;
            return RedirectToAction(nameof(Invitations));
        }

        var inviteUrl = Url.Action("AcceptInvite", "Account", new { token = result.RawToken }, Request.Scheme);
        TempData["InviteUrl"] = inviteUrl;
        TempData["Success"] = result.Message;

        await _auditLogService.LogAsync(
            "OrgAdminInvited",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "HrInvitation", null,
            $"Invited '{email}' as Organization Admin for '{companyName.Trim()}'.",
            ClientIp, cancellationToken);

        return RedirectToAction(nameof(Invitations));
    }

    // =========================================================================
    // 8. SECURITY AUDIT LOGS
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> AuditLogs(int page = 1, string? actionFilter = null, string? search = null, CancellationToken cancellationToken = default)
    {
        var logs = await _auditLogService.GetPagedLogsAsync(page, 25, actionFilter, search, cancellationToken);
        ViewBag.ActionFilter = actionFilter ?? "All";
        ViewBag.Search = search ?? string.Empty;
        return View(logs);
    }

    // =========================================================================
    // 9. CONTACT INQUIRIES INBOX
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> ContactMessages()
    {
        var messages = await _contactService.GetAllAsync();
        return View(messages);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteContactMessage(int id)
    {
        var deleted = await _contactService.DeleteAsync(id);
        TempData[deleted ? "Success" : "Error"] = deleted
            ? "Contact message deleted."
            : "Contact message not found.";
        return RedirectToAction(nameof(ContactMessages));
    }

    private async Task<List<CompanyOverviewDto>> BuildCompanyOverviewsAsync(CancellationToken cancellationToken = default)
    {
        var users = await _userRepository.GetAllUsersAsync(cancellationToken);
        var admins = users.Where(u => u.Role == DomainStatusNames.RoleAdmin).ToList();
        var hrs = users.Where(u => u.Role == DomainStatusNames.RoleHR).ToList();
        var employees = await _db.Employees.AsNoTracking().Select(e => new { e.Id, e.HrUserId, e.IsActive }).ToListAsync(cancellationToken);

        return admins
            .GroupBy(NormalizeCompanyDisplay, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var orgIds = g.Select(u => PermissionConstants.ResolveOrganizationId(u.Role, u.Id, u.OrganizationAdminId, u.CreatedByUserId)).ToHashSet();
                var orgHrs = hrs.Where(h => orgIds.Contains(PermissionConstants.ResolveOrganizationId(h.Role, h.Id, h.OrganizationAdminId, h.CreatedByUserId))).ToList();
                var compEmps = employees.Where(e => orgIds.Contains(e.HrUserId)).ToList();

                return new CompanyOverviewDto
                {
                    CompanyKey = g.Key,
                    CompanyName = g.Key,
                    AdminCount = g.Count(),
                    HrCount = orgHrs.Count,
                    OwnerNames = g.Select(u => $"{u.Name} ({u.Email})").ToList(),
                    TotalEmployees = compEmps.Count,
                    ActiveEmployees = compEmps.Count(e => e.IsActive)
                };
            })
            .OrderByDescending(c => c.TotalEmployees)
            .ThenBy(c => c.CompanyName)
            .ToList();
    }
}
