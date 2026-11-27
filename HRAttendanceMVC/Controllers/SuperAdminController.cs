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
    private readonly IDashboardService _dashboardService;
    private readonly IContactService _contactService;
    private readonly ISystemSettingService _systemSettingService;
    private readonly IAuditLogService _auditLogService;
    private readonly IHrInvitationService _invitationService;
    private readonly AppDbContext _db;

    public SuperAdminController(
        IUserRepository userRepository,
        IDashboardService dashboardService,
        IContactService contactService,
        ISystemSettingService systemSettingService,
        IAuditLogService auditLogService,
        IHrInvitationService invitationService,
        AppDbContext db)
    {
        _userRepository = userRepository;
        _dashboardService = dashboardService;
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
            "Admins" => RedirectToAction(nameof(Admins)),
            "Hrs" => RedirectToAction(nameof(Hrs)),
            "RolesAndPermissions" => RedirectToAction(nameof(RolesAndPermissions)),
            _ => RedirectToAction(nameof(Users))
        };
    }

    // =========================================================================
    // 1. SUPER ADMIN CONTROL PANEL
    // =========================================================================
    public async Task<IActionResult> Index(CancellationToken cancellationToken = default)
    {
        var users = await _userRepository.GetAllUsersAsync(cancellationToken);
        var summary = await _dashboardService.GetDashboardSummaryAsync(null);
        var settings = await _systemSettingService.GetSettingsAsync();
        var totalEmployees = await _db.Employees.AsNoTracking().CountAsync(cancellationToken);
        var totalPayrolls = await _db.Payrolls.AsNoTracking().CountAsync(cancellationToken);
        var totalMessages = await _db.ContactMessages.AsNoTracking().CountAsync(cancellationToken);

        var empCountsByHr = await _db.Employees
            .AsNoTracking()
            .GroupBy(e => e.HrUserId)
            .Select(g => new { HrUserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.HrUserId, x => x.Count, cancellationToken);

        var leaveTypeCountsByHr = await _db.LeaveTypes
            .AsNoTracking()
            .GroupBy(l => l.HrUserId)
            .Select(g => new { HrUserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.HrUserId, x => x.Count, cancellationToken);

        var payrollCountsByHr = await _db.Payrolls
            .AsNoTracking()
            .GroupBy(p => p.HrUserId)
            .Select(g => new { HrUserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.HrUserId, x => x.Count, cancellationToken);

        var adminAndHrUsers = users
            .Where(u => u.Role == DomainStatusNames.RoleAdmin || u.Role == DomainStatusNames.RoleHR)
            .OrderBy(u => u.Role)
            .ThenBy(u => u.Name)
            .ToList();

        var hrOverviews = adminAndHrUsers
            .Select(u => new HrAccountOverviewDto
            {
                UserId = u.Id,
                Name = u.Name,
                Email = u.Email,
                Role = u.Role,
                CompanyName = NormalizeCompanyDisplay(u),
                IsBlocked = u.IsBlocked,
                EmployeeCount = empCountsByHr.GetValueOrDefault(u.Id, 0),
                LeaveTypeCount = leaveTypeCountsByHr.GetValueOrDefault(u.Id, 0),
                PayrollCount = payrollCountsByHr.GetValueOrDefault(u.Id, 0)
            })
            .ToList();

        var companyCount = adminAndHrUsers
            .Select(NormalizeCompanyDisplay)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var vm = new SuperAdminDashboardViewModel
        {
            TotalUsers = users.Count,
            TotalSuperAdmins = users.Count(u => u.Role == DomainStatusNames.RoleSuperAdmin),
            TotalAdmins = users.Count(u => u.Role == DomainStatusNames.RoleAdmin),
            BlockedUsers = users.Count(u => u.IsBlocked),
            TotalHrUsers = users.Count(u => u.Role == DomainStatusNames.RoleHR),
            TotalEmployeeUsers = users.Count(u => u.Role == DomainStatusNames.RoleEmployee),
            TotalCompanies = Math.Max(companyCount, 1),
            TotalEmployees = totalEmployees,
            ActiveEmployees = summary.ActiveEmployees,
            TodayPresent = summary.TodayPresent,
            PendingLeaves = summary.PendingLeaves,
            TotalLeaveTypes = summary.TotalLeaveTypes,
            TotalPayrolls = totalPayrolls,
            TotalContactMessages = totalMessages,
            MaintenanceMode = settings.MaintenanceMode,
            HrOverviews = hrOverviews
        };

        return View(vm);
    }

    // =========================================================================
    // 2. MANAGE ALL ADMIN ACCOUNTS
    // =========================================================================
    public async Task<IActionResult> Admins(string? search, string? status, CancellationToken cancellationToken = default)
    {
        var admins = await _userRepository.GetUsersByRoleAsync(DomainStatusNames.RoleAdmin, cancellationToken);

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
            CompanyName = string.IsNullOrWhiteSpace(dto.CompanyName) ? null : dto.CompanyName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
            Role = DomainStatusNames.RoleAdmin,
            Permissions = permissionsCsv,
            IsBlocked = false,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = CurrentUserId > 0 ? CurrentUserId : null,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };

        await _userRepository.AddUserAsync(admin, cancellationToken);
        await _auditLogService.LogAsync(
            "AdminCreated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", admin.Id.ToString(),
            $"Created Admin '{admin.Email}' for company '{admin.CompanyName ?? "Default"}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = $"Admin account '{admin.Name}' created successfully.";
        return RedirectToAction(nameof(Admins));
    }

    // =========================================================================
    // 3. MANAGE ALL HR ACCOUNTS
    // =========================================================================
    public async Task<IActionResult> Hrs(string? search, string? status, CancellationToken cancellationToken = default)
    {
        var hrs = await _userRepository.GetUsersByRoleAsync(DomainStatusNames.RoleHR, cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            hrs = hrs.Where(u =>
                u.Name.ToLower().Contains(term) ||
                u.Email.ToLower().Contains(term) ||
                (u.CompanyName != null && u.CompanyName.ToLower().Contains(term))).ToList();
        }

        if (status == "Active")
            hrs = hrs.Where(u => !u.IsBlocked).ToList();
        else if (status == "Blocked")
            hrs = hrs.Where(u => u.IsBlocked).ToList();

        ViewBag.EmployeeCounts = await _db.Employees.AsNoTracking()
            .GroupBy(e => e.HrUserId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        ViewBag.LeaveTypeCounts = await _db.LeaveTypes.AsNoTracking()
            .GroupBy(l => l.HrUserId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        ViewBag.PayrollCounts = await _db.Payrolls.AsNoTracking()
            .GroupBy(p => p.HrUserId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        ViewBag.Search = search ?? string.Empty;
        ViewBag.Status = status ?? "All";
        return View(hrs);
    }

    // =========================================================================
    // 4. GENERAL USER & ACCOUNT MANAGEMENT
    // =========================================================================
    public async Task<IActionResult> Users(string? role, string? search, string? status, int page = 1, CancellationToken cancellationToken = default)
    {
        var users = await _userRepository.GetAllUsersAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(role) && !string.Equals(role, "All", StringComparison.OrdinalIgnoreCase))
        {
            users = users.Where(u => string.Equals(u.Role, role, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (status == "Active")
            users = users.Where(u => !u.IsBlocked).ToList();
        else if (status == "Blocked")
            users = users.Where(u => u.IsBlocked).ToList();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            users = users.Where(u =>
                u.Name.ToLower().Contains(term) ||
                u.Email.ToLower().Contains(term) ||
                (u.CompanyName != null && u.CompanyName.ToLower().Contains(term))).ToList();
        }

        const int pageSize = 25;
        page = Math.Max(1, page);
        var paged = users.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        ViewBag.SelectedRole = role ?? "All";
        ViewBag.Status = status ?? "All";
        ViewBag.Search = search ?? string.Empty;
        ViewBag.CurrentUserId = CurrentUserId;
        ViewBag.PageNumber = page;
        ViewBag.TotalPages = Math.Max(1, (int)Math.Ceiling(users.Count / (double)pageSize));
        ViewBag.TotalCount = users.Count;

        return View(paged);
    }

    [HttpGet]
    public IActionResult CreateUser(string? role = "HR")
    {
        var validRole = PermissionConstants.AllRoles.Contains(role ?? "") ? role! : DomainStatusNames.RoleHR;
        return View(new CreateUserDto
        {
            Role = validRole,
            SelectedPermissions = PermissionConstants.ParsePermissions(null, validRole).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateUser(CreateUserDto dto, CancellationToken cancellationToken = default)
    {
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
            : PermissionConstants.GetDefaultPermissionsForRole(dto.Role);

        var user = new User
        {
            Name = dto.Name.Trim(),
            Email = normalizedEmail,
            CompanyName = string.IsNullOrWhiteSpace(dto.CompanyName) ? null : dto.CompanyName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
            Role = dto.Role,
            Permissions = permissionsCsv,
            IsBlocked = false,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = CurrentUserId > 0 ? CurrentUserId : null,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };

        await _userRepository.AddUserAsync(user, cancellationToken);
        await _auditLogService.LogAsync(
            "UserCreated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", user.Id.ToString(),
            $"Created {user.Role} account '{user.Email}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = $"{user.Role} account created for {user.Name}.";

        if (user.Role == DomainStatusNames.RoleAdmin) return RedirectToAction(nameof(Admins));
        if (user.Role == DomainStatusNames.RoleHR) return RedirectToAction(nameof(Hrs));
        return RedirectToAction(nameof(Users));
    }

    [HttpGet]
    public async Task<IActionResult> EditUser(int id, string? returnTo = null, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (user == null)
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
            ReturnTo = returnTo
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

        if (!ModelState.IsValid)
        {
            return View(dto);
        }

        var user = await _userRepository.GetByIdAsync(id, cancellationToken);
        if (user == null)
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
        user.Permissions = string.Join(",", dto.SelectedPermissions.Distinct(StringComparer.OrdinalIgnoreCase));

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
        if (user == null)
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
        if (user == null)
        {
            TempData["Error"] = "User not found.";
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

        if ((hasEmployees || hasLeaveTypes || hasPayrolls) && !forceCascade)
        {
            TempData["Error"] = $"Cannot delete '{user.Name}' because employees, leave types, or payroll records are linked to this account.";
            return RedirectToReturnTarget(returnTo);
        }

        if (forceCascade)
        {
            await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);

            var empIds = await _db.Employees.Where(e => e.HrUserId == id).Select(e => e.Id).ToListAsync(cancellationToken);
            var leaveTypeIds = await _db.LeaveTypes.Where(l => l.HrUserId == id).Select(l => l.Id).ToListAsync(cancellationToken);

            var payrolls = await _db.Payrolls.Where(p => p.HrUserId == id || empIds.Contains(p.EmployeeId)).ToListAsync(cancellationToken);
            if (payrolls.Count > 0) _db.Payrolls.RemoveRange(payrolls);

            var leaveRequests = await _db.LeaveRequests.Where(l => empIds.Contains(l.EmployeeId) || leaveTypeIds.Contains(l.LeaveTypeId)).ToListAsync(cancellationToken);
            if (leaveRequests.Count > 0) _db.LeaveRequests.RemoveRange(leaveRequests);

            var attendances = await _db.Attendances.Where(a => empIds.Contains(a.EmployeeId)).ToListAsync(cancellationToken);
            if (attendances.Count > 0) _db.Attendances.RemoveRange(attendances);

            var employees = await _db.Employees.Where(e => e.HrUserId == id).ToListAsync(cancellationToken);
            if (employees.Count > 0) _db.Employees.RemoveRange(employees);

            var leaveTypes = await _db.LeaveTypes.Where(l => l.HrUserId == id).ToListAsync(cancellationToken);
            if (leaveTypes.Count > 0) _db.LeaveTypes.RemoveRange(leaveTypes);

            var announcements = await _db.CompanyAnnouncements.Where(a => a.HrUserId == id).ToListAsync(cancellationToken);
            if (announcements.Count > 0) _db.CompanyAnnouncements.RemoveRange(announcements);

            var events = await _db.CompanyEvents.Where(e => e.HrUserId == id).ToListAsync(cancellationToken);
            if (events.Count > 0) _db.CompanyEvents.RemoveRange(events);

            var celebrations = await _db.EmployeeCelebrations.Where(c => c.HrUserId == id).ToListAsync(cancellationToken);
            if (celebrations.Count > 0) _db.EmployeeCelebrations.RemoveRange(celebrations);

            var posts = await _db.EngagementPosts.Where(p => p.HrUserId == id).ToListAsync(cancellationToken);
            if (posts.Count > 0) _db.EngagementPosts.RemoveRange(posts);

            var onboarding = await _db.OnboardingRecords.Where(o => o.HrUserId == id).ToListAsync(cancellationToken);
            if (onboarding.Count > 0) _db.OnboardingRecords.RemoveRange(onboarding);

            var offboarding = await _db.OffboardingRecords.Where(o => o.HrUserId == id).ToListAsync(cancellationToken);
            if (offboarding.Count > 0) _db.OffboardingRecords.RemoveRange(offboarding);

            var invites = await _db.HrInvitations.Where(i => i.InvitedByUserId == id).ToListAsync(cancellationToken);
            if (invites.Count > 0) _db.HrInvitations.RemoveRange(invites);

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
            forceCascade && (hasEmployees || hasLeaveTypes || hasPayrolls) ? "UserCascadeDeleted" : "UserDeleted",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", id.ToString(),
            $"Deleted {user.Role} '{user.Email}' (Cascade={forceCascade}).",
            ClientIp, cancellationToken);

        TempData["Success"] = $"{user.Role} account '{user.Name}' deleted successfully.";
        return RedirectToReturnTarget(returnTo);
    }

    // =========================================================================
    // 5. ALL COMPANIES DATA OVERVIEW & DRILLDOWN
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

    public async Task<IActionResult> CompanyDetails(string? companyKey, CancellationToken cancellationToken = default)
    {
        var normalizedKey = string.IsNullOrWhiteSpace(companyKey) ? "Default Company" : companyKey.Trim();
        var users = await _userRepository.GetAllUsersAsync(cancellationToken);

        var owners = users
            .Where(u => (u.Role == DomainStatusNames.RoleAdmin || u.Role == DomainStatusNames.RoleHR || u.Role == DomainStatusNames.RoleSuperAdmin)
                && string.Equals(NormalizeCompanyDisplay(u), normalizedKey, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var ownerIds = owners.Select(o => o.Id).ToHashSet();

        var employees = await _db.Employees
            .AsNoTracking()
            .Where(e => ownerIds.Contains(e.HrUserId))
            .OrderBy(e => e.FirstName)
            .ToListAsync(cancellationToken);

        var empIds = employees.Select(e => e.Id).ToHashSet();

        var recentAttendances = await _db.Attendances
            .Include(a => a.Employee)
            .AsNoTracking()
            .Where(a => empIds.Contains(a.EmployeeId))
            .OrderByDescending(a => a.AttendanceDate)
            .Take(50)
            .ToListAsync(cancellationToken);

        var leaveRequests = await _db.LeaveRequests
            .Include(l => l.Employee)
            .Include(l => l.LeaveType)
            .AsNoTracking()
            .Where(l => empIds.Contains(l.EmployeeId))
            .OrderByDescending(l => l.FromDate)
            .Take(50)
            .ToListAsync(cancellationToken);

        var payrolls = await _db.Payrolls
            .Include(p => p.Employee)
            .AsNoTracking()
            .Where(p => ownerIds.Contains(p.HrUserId) || empIds.Contains(p.EmployeeId))
            .OrderByDescending(p => p.Year)
            .ThenByDescending(p => p.Month)
            .Take(50)
            .ToListAsync(cancellationToken);

        return View(new CompanyDetailsViewModel
        {
            CompanyName = normalizedKey,
            Owners = owners,
            Employees = employees,
            RecentAttendances = recentAttendances,
            LeaveRequests = leaveRequests,
            Payrolls = payrolls
        });
    }

    // =========================================================================
    // 6. USER ROLES & PERMISSIONS MANAGEMENT
    // =========================================================================
    public async Task<IActionResult> RolesAndPermissions(string? role, string? search, CancellationToken cancellationToken = default)
    {
        var users = await _userRepository.GetAllUsersAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(role) && !string.Equals(role, "All", StringComparison.OrdinalIgnoreCase))
        {
            users = users.Where(u => string.Equals(u.Role, role, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            users = users.Where(u => u.Name.ToLower().Contains(term) || u.Email.ToLower().Contains(term)).ToList();
        }

        ViewBag.SelectedRole = role ?? "All";
        ViewBag.Search = search ?? string.Empty;
        ViewBag.CurrentUserId = CurrentUserId;
        return View(users);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateUserRolePermissions(int userId, string role, List<string>? permissions, CancellationToken cancellationToken = default)
    {
        if (!PermissionConstants.AllRoles.Contains(role))
        {
            TempData["Error"] = "Invalid role selected.";
            return RedirectToAction(nameof(RolesAndPermissions));
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null)
        {
            TempData["Error"] = "User not found.";
            return RedirectToAction(nameof(RolesAndPermissions));
        }

        if (user.Role == DomainStatusNames.RoleSuperAdmin && role != DomainStatusNames.RoleSuperAdmin)
        {
            var superAdminCount = await _db.Users.CountAsync(u => u.Role == DomainStatusNames.RoleSuperAdmin, cancellationToken);
            if (superAdminCount <= 1)
            {
                TempData["Error"] = "At least one SuperAdmin must remain in the system.";
                return RedirectToAction(nameof(RolesAndPermissions));
            }
        }

        user.Role = role;
        user.Permissions = role == DomainStatusNames.RoleSuperAdmin
            ? PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleSuperAdmin)
            : string.Join(",", (permissions ?? new List<string>()).Distinct(StringComparer.OrdinalIgnoreCase));
        user.SecurityStamp = Guid.NewGuid().ToString("N");

        await _userRepository.UpdateUserAsync(user, cancellationToken);
        await _auditLogService.LogAsync(
            "RolePermissionsUpdated",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "User", user.Id.ToString(),
            $"Set Role={user.Role}, Permissions={user.Permissions} for '{user.Email}'.",
            ClientIp, cancellationToken);

        TempData["Success"] = $"Updated role and permissions for '{user.Name}'.";
        return RedirectToAction(nameof(RolesAndPermissions));
    }

    // =========================================================================
    // 7. SYSTEM SETTINGS MANAGEMENT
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
    // 8. COMPLETE SYSTEM REPORTS (DB-Side Aggregations)
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> Reports(DateTime? fromDate, DateTime? toDate, int? hrUserId, CancellationToken cancellationToken = default)
    {
        var start = (fromDate ?? new DateTime(TimeHelper.Today.Year, TimeHelper.Today.Month, 1)).Date;
        var end = (toDate ?? TimeHelper.Today).Date;
        if (end < start) (start, end) = (end, start);
        var endExclusive = end.AddDays(1);

        var allUsers = await _userRepository.GetAllUsersAsync(cancellationToken);
        var hrAndAdmins = allUsers.Where(u => u.Role == DomainStatusNames.RoleAdmin || u.Role == DomainStatusNames.RoleHR).OrderBy(u => u.Name).ToList();

        var empQuery = _db.Employees.AsNoTracking().AsQueryable();
        var attQuery = _db.Attendances.AsNoTracking()
            .Where(a => a.AttendanceDate >= start && a.AttendanceDate < endExclusive);
        var leaveQuery = _db.LeaveRequests.AsNoTracking()
            .Where(l => l.FromDate < endExclusive && l.ToDate >= start);
        var payrollQuery = _db.Payrolls.AsNoTracking().AsQueryable();

        if (hrUserId.HasValue && hrUserId.Value > 0)
        {
            empQuery = empQuery.Where(e => e.HrUserId == hrUserId.Value);
            attQuery = attQuery.Where(a => a.Employee != null && a.Employee.HrUserId == hrUserId.Value);
            leaveQuery = leaveQuery.Where(l => l.Employee != null && l.Employee.HrUserId == hrUserId.Value);
            payrollQuery = payrollQuery.Where(p => p.HrUserId == hrUserId.Value || (p.Employee != null && p.Employee.HrUserId == hrUserId.Value));
        }

        // DB-side scalar aggregations
        var totalEmployees = await empQuery.CountAsync(cancellationToken);
        var activeEmployees = await empQuery.CountAsync(e => e.IsActive, cancellationToken);

        var attCountsByStatus = await attQuery
            .GroupBy(a => a.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);

        var biometricPunches = await attQuery.CountAsync(a => a.PunchSource != null && a.PunchSource.Contains("Biometric"), cancellationToken);
        var totalAttLogs = attCountsByStatus.Values.Sum();

        var leaveCountsByStatus = await leaveQuery
            .GroupBy(l => l.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);

        var payrollTotals = await payrollQuery
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Count = g.Count(),
                PaidCount = g.Count(p => p.Status == DomainStatusNames.PayrollPaid),
                Basic = g.Sum(p => p.BasicSalary),
                Hra = g.Sum(p => p.HRA),
                Other = g.Sum(p => p.OtherAllowances),
                Deductions = g.Sum(p => p.Deductions)
            })
            .FirstOrDefaultAsync(cancellationToken);

        var deptEmployees = await empQuery
            .GroupBy(e => string.IsNullOrWhiteSpace(e.Department) ? "General" : e.Department.Trim())
            .Select(g => new
            {
                Department = g.Key,
                Total = g.Count(),
                Active = g.Count(e => e.IsActive)
            })
            .ToListAsync(cancellationToken);

        var deptPresent = await attQuery
            .Where(a => a.Employee != null && a.Status == DomainStatusNames.AttendancePresent)
            .GroupBy(a => string.IsNullOrWhiteSpace(a.Employee!.Department) ? "General" : a.Employee.Department.Trim())
            .Select(g => new { Department = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Department, x => x.Count, cancellationToken);

        var deptAbsent = await attQuery
            .Where(a => a.Employee != null && a.Status == DomainStatusNames.AttendanceAbsent)
            .GroupBy(a => string.IsNullOrWhiteSpace(a.Employee!.Department) ? "General" : a.Employee.Department.Trim())
            .Select(g => new { Department = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Department, x => x.Count, cancellationToken);

        var deptLeaves = await leaveQuery
            .Where(l => l.Employee != null)
            .GroupBy(l => string.IsNullOrWhiteSpace(l.Employee!.Department) ? "General" : l.Employee.Department.Trim())
            .Select(g => new { Department = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Department, x => x.Count, cancellationToken);

        var deptBreakdown = deptEmployees
            .Select(d => new DepartmentReportRow
            {
                Department = d.Department,
                TotalEmployees = d.Total,
                ActiveEmployees = d.Active,
                PresentLogs = deptPresent.GetValueOrDefault(d.Department, 0),
                AbsentLogs = deptAbsent.GetValueOrDefault(d.Department, 0),
                LeaveRequests = deptLeaves.GetValueOrDefault(d.Department, 0)
            })
            .OrderByDescending(d => d.TotalEmployees)
            .ToList();

        var totalGross = payrollTotals != null ? (payrollTotals.Basic + payrollTotals.Hra + payrollTotals.Other) : 0m;
        var totalDed = payrollTotals?.Deductions ?? 0m;

        var vm = new SystemReportsViewModel
        {
            FromDate = start,
            ToDate = end,
            SelectedHrUserId = hrUserId,
            HrAndAdminUsers = hrAndAdmins,
            TotalUsers = allUsers.Count,
            TotalSuperAdmins = allUsers.Count(u => u.Role == DomainStatusNames.RoleSuperAdmin),
            TotalAdmins = allUsers.Count(u => u.Role == DomainStatusNames.RoleAdmin),
            TotalHrs = allUsers.Count(u => u.Role == DomainStatusNames.RoleHR),
            TotalEmployeeAccounts = allUsers.Count(u => u.Role == DomainStatusNames.RoleEmployee),
            BlockedUsersCount = allUsers.Count(u => u.IsBlocked),
            TotalEmployees = totalEmployees,
            ActiveEmployees = activeEmployees,
            InactiveEmployees = totalEmployees - activeEmployees,
            TotalAttendanceLogs = totalAttLogs,
            PresentLogs = attCountsByStatus.GetValueOrDefault(DomainStatusNames.AttendancePresent, 0),
            AbsentLogs = attCountsByStatus.GetValueOrDefault(DomainStatusNames.AttendanceAbsent, 0),
            HalfDayLogs = attCountsByStatus.GetValueOrDefault(DomainStatusNames.AttendanceHalfDay, 0),
            LeaveLogs = attCountsByStatus.GetValueOrDefault(DomainStatusNames.AttendanceLeave, 0),
            WfhLogs = attCountsByStatus.GetValueOrDefault(DomainStatusNames.AttendanceWfh, 0),
            BiometricPunches = biometricPunches,
            WebPortalPunches = totalAttLogs - biometricPunches,
            TotalLeaveRequests = leaveCountsByStatus.Values.Sum(),
            ApprovedLeaves = leaveCountsByStatus.GetValueOrDefault(DomainStatusNames.LeaveApproved, 0),
            PendingLeaves = leaveCountsByStatus.GetValueOrDefault(DomainStatusNames.LeavePending, 0),
            RejectedLeaves = leaveCountsByStatus.GetValueOrDefault(DomainStatusNames.LeaveRejected, 0),
            TotalPayrollRecords = payrollTotals?.Count ?? 0,
            PaidPayrollCount = payrollTotals?.PaidCount ?? 0,
            PendingPayrollCount = (payrollTotals?.Count ?? 0) - (payrollTotals?.PaidCount ?? 0),
            TotalGrossSalary = totalGross,
            TotalDeductions = totalDed,
            TotalNetPayout = totalGross - totalDed,
            DepartmentBreakdown = deptBreakdown,
            CompanyBreakdown = await BuildCompanyOverviewsAsync(cancellationToken)
        };

        return View(vm);
    }

    // =========================================================================
    // 9. HR / ADMIN INVITATIONS
    // =========================================================================
    [HttpGet]
    public async Task<IActionResult> Invitations(CancellationToken cancellationToken = default)
    {
        var invitations = await _invitationService.GetRecentInvitationsAsync(30, cancellationToken);
        return View(invitations);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateInvitation(string name, string email, string? companyName, string role, CancellationToken cancellationToken = default)
    {
        var result = await _invitationService.CreateInvitationAsync(name, email, companyName, role, CurrentUserId, cancellationToken);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
            return RedirectToAction(nameof(Invitations));
        }

        var inviteUrl = Url.Action("AcceptInvite", "Account", new { token = result.RawToken }, Request.Scheme);
        TempData["InviteUrl"] = inviteUrl;
        TempData["Success"] = result.Message;

        await _auditLogService.LogAsync(
            "HrInvited",
            CurrentUserId, CurrentEmail, DomainStatusNames.RoleSuperAdmin,
            "HrInvitation", null,
            $"Invited '{email}' as {role}.",
            ClientIp, cancellationToken);

        return RedirectToAction(nameof(Invitations));
    }

    // =========================================================================
    // 10. SECURITY AUDIT LOGS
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
    // 11. CONTACT INQUIRIES INBOX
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
        var owners = users.Where(u => u.Role == DomainStatusNames.RoleAdmin || u.Role == DomainStatusNames.RoleHR || u.Role == DomainStatusNames.RoleSuperAdmin).ToList();
        var employees = await _db.Employees.AsNoTracking().Select(e => new { e.Id, e.HrUserId, e.IsActive }).ToListAsync(cancellationToken);

        var todayStart = TimeHelper.Today;
        var todayEnd = todayStart.AddDays(1);
        var todayPresentEmpIds = (await _db.Attendances.AsNoTracking()
            .Where(a => a.AttendanceDate >= todayStart && a.AttendanceDate < todayEnd
                && (a.Status == DomainStatusNames.AttendancePresent || a.Status == DomainStatusNames.AttendanceHalfDay || a.Status == DomainStatusNames.AttendanceWfh))
            .Select(a => a.EmployeeId)
            .ToListAsync(cancellationToken)).ToHashSet();

        var pendingLeaveEmpIds = await _db.LeaveRequests.AsNoTracking()
            .Where(l => l.Status == DomainStatusNames.LeavePending)
            .Select(l => l.EmployeeId)
            .ToListAsync(cancellationToken);

        var payrolls = await _db.Payrolls.AsNoTracking()
            .Select(p => new { p.HrUserId, p.EmployeeId, Net = p.BasicSalary + p.HRA + p.OtherAllowances - p.Deductions })
            .ToListAsync(cancellationToken);

        return owners
            .GroupBy(NormalizeCompanyDisplay, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var ownerIds = g.Select(u => u.Id).ToHashSet();
                var compEmps = employees.Where(e => ownerIds.Contains(e.HrUserId)).ToList();
                var compEmpIds = compEmps.Select(e => e.Id).ToHashSet();
                var compPayrolls = payrolls.Where(p => ownerIds.Contains(p.HrUserId) || compEmpIds.Contains(p.EmployeeId)).ToList();

                return new CompanyOverviewDto
                {
                    CompanyKey = g.Key,
                    CompanyName = g.Key,
                    AdminCount = g.Count(u => u.Role == DomainStatusNames.RoleAdmin),
                    HrCount = g.Count(u => u.Role == DomainStatusNames.RoleHR),
                    OwnerNames = g.Select(u => $"{u.Name} ({u.Role})").ToList(),
                    TotalEmployees = compEmps.Count,
                    ActiveEmployees = compEmps.Count(e => e.IsActive),
                    TodayPresent = compEmps.Count(e => todayPresentEmpIds.Contains(e.Id)),
                    PendingLeaves = pendingLeaveEmpIds.Count(empId => compEmpIds.Contains(empId)),
                    TotalPayrolls = compPayrolls.Count,
                    TotalNetPayroll = compPayrolls.Sum(p => p.Net)
                };
            })
            .OrderByDescending(c => c.TotalEmployees)
            .ThenBy(c => c.CompanyName)
            .ToList();
    }
}
