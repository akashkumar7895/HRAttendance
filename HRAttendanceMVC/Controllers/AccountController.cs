using System.Security.Claims;
using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HRAttendanceMVC.Controllers
{
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public class AccountController : Controller
    {
        private readonly IAuthService _authService;
        private readonly ISystemSettingService _systemSettingService;
        private readonly IAuditLogService _auditLogService;
        private readonly IHrInvitationService _invitationService;
        private readonly IEmployeeService? _employeeService;
        private readonly IUserRepository? _userRepository;

        public AccountController(
            IAuthService authService,
            ISystemSettingService systemSettingService,
            IAuditLogService auditLogService,
            IHrInvitationService invitationService,
            IEmployeeService? employeeService = null,
            IUserRepository? userRepository = null)
        {
            _authService = authService;
            _systemSettingService = systemSettingService;
            _auditLogService = auditLogService;
            _invitationService = invitationService;
            _employeeService = employeeService;
            _userRepository = userRepository;
        }

        private string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

        // =========================================================
        // LOGIN - GET
        // =========================================================
        [HttpGet]
        public IActionResult Login()
        {
            if (User.Identity != null && User.Identity.IsAuthenticated)
            {
                return RedirectToAction("Index", "Dashboard");
            }

            return View();
        }

        // =========================================================
        // LOGIN - POST
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> Login(LoginDto loginDto, CancellationToken cancellationToken = default)
        {
            if (!ModelState.IsValid)
            {
                return View(loginDto);
            }

            var authResult = await _authService.AuthenticateAsync(loginDto, cancellationToken);
            if (!authResult.IsSuccess || authResult.User == null)
            {
                await _auditLogService.LogAsync(
                    authResult.IsLockedOut ? "AccountLocked" : (authResult.IsBlocked ? "BlockedLoginAttempt" : "LoginFailed"),
                    userId: authResult.User?.Id,
                    actorEmail: loginDto.Email,
                    actorRole: authResult.User?.Role,
                    details: authResult.ErrorMessage,
                    ipAddress: ClientIp,
                    cancellationToken: cancellationToken);

                ModelState.AddModelError(string.Empty, authResult.ErrorMessage);
                return View(loginDto);
            }

            var user = authResult.User;
            var settings = await _systemSettingService.GetSettingsAsync();
            if (settings.MaintenanceMode && !string.Equals(user.Role, DomainStatusNames.RoleSuperAdmin, StringComparison.OrdinalIgnoreCase))
            {
                await _auditLogService.LogAsync(
                    "MaintenanceLoginBlocked",
                    userId: user.Id,
                    actorEmail: user.Email,
                    actorRole: user.Role,
                    details: "Login prevented because Maintenance Mode is enabled.",
                    ipAddress: ClientIp,
                    cancellationToken: cancellationToken);

                ModelState.AddModelError(
                    string.Empty,
                    "The portal is currently in Maintenance Mode. Only Super Admin can log in right now.");

                return View(loginDto);
            }

            var effectiveRole = string.IsNullOrWhiteSpace(user.Role) ? DomainStatusNames.RoleEmployee : user.Role;
            var effectivePermissions = user.Permissions ?? PermissionConstants.GetDefaultPermissionsForRole(effectiveRole);
            var securityStamp = string.IsNullOrWhiteSpace(user.SecurityStamp) ? "default" : user.SecurityStamp;

            string? creatorRole = null;
            int? creatorOrgAdminId = null;
            if (string.Equals(effectiveRole, DomainStatusNames.RoleHR, StringComparison.OrdinalIgnoreCase)
                && !user.OrganizationAdminId.HasValue
                && user.CreatedByUserId.HasValue
                && _userRepository != null)
            {
                var creator = await _userRepository.GetByIdAsNoTrackingAsync(user.CreatedByUserId.Value, cancellationToken);
                creatorRole = creator?.Role;
                creatorOrgAdminId = creator?.OrganizationAdminId;
            }

            var effectiveOrgId = PermissionConstants.ResolveOrganizationIdForCreator(
                effectiveRole,
                user.Id,
                user.OrganizationAdminId,
                user.CreatedByUserId,
                creatorRole,
                creatorOrgAdminId);

            var displayName = user.Name ?? string.Empty;
            if (string.Equals(effectiveRole, DomainStatusNames.RoleEmployee, StringComparison.OrdinalIgnoreCase)
                && _employeeService != null
                && !string.IsNullOrWhiteSpace(user.Email))
            {
                var empProfile = await _employeeService.GetEmployeeByEmailAsync(user.Email);
                if (empProfile != null && !string.IsNullOrWhiteSpace(empProfile.FullName))
                {
                    displayName = empProfile.FullName.Trim();
                    if (!string.Equals(user.Name, displayName, StringComparison.Ordinal) && _userRepository != null)
                    {
                        user.Name = displayName;
                        await _userRepository.UpdateUserAsync(user, cancellationToken);
                    }
                }
            }

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, displayName),
                new Claim(ClaimTypes.Email, user.Email ?? string.Empty),
                new Claim(ClaimTypes.Role, effectiveRole),
                new Claim("Permissions", effectivePermissions),
                new Claim("CompanyName", user.CompanyName ?? string.Empty),
                new Claim("OrgId", effectiveOrgId.ToString()),
                new Claim("SecurityStamp", securityStamp)
            };

            var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(claimsIdentity);

            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties
                {
                    IsPersistent = true,
                    AllowRefresh = true,
                    ExpiresUtc = DateTimeOffset.UtcNow.AddDays(365)
                });

            await _auditLogService.LogAsync(
                "LoginSuccess",
                userId: user.Id,
                actorEmail: user.Email,
                actorRole: effectiveRole,
                details: "User authenticated successfully.",
                ipAddress: ClientIp,
                cancellationToken: cancellationToken);

            TempData["Success"] = $"Welcome back, {displayName}";

            if (string.Equals(effectiveRole, DomainStatusNames.RoleSuperAdmin, StringComparison.OrdinalIgnoreCase))
            {
                return RedirectToAction("Index", "SuperAdmin");
            }

            return RedirectToAction("Index", "Dashboard");
        }

        // =========================================================
        // SIGNUP - GET
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> Signup()
        {
            if (User.Identity != null && User.Identity.IsAuthenticated)
            {
                return RedirectToAction("Index", "Dashboard");
            }

            var settings = await _systemSettingService.GetSettingsAsync();
            ViewBag.AllowPublicEmployeeSignup = settings.AllowPublicEmployeeSignup;
            return View();
        }

        // =========================================================
        // SIGNUP - POST
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> Signup(SignupDto signupDto, CancellationToken cancellationToken = default)
        {
            var settings = await _systemSettingService.GetSettingsAsync();
            ViewBag.AllowPublicEmployeeSignup = settings.AllowPublicEmployeeSignup;

            // Public signup always registers Employee accounts; SuperAdmin, Admin & HR are managed by SuperAdmin
            signupDto.Role = DomainStatusNames.RoleEmployee;
            ModelState.Remove(nameof(SignupDto.Role));

            if (!settings.AllowPublicEmployeeSignup)
            {
                ModelState.AddModelError(string.Empty, "Public registration is currently disabled by the Super Admin.");
                return View(signupDto);
            }

            if (!ModelState.IsValid)
            {
                return View(signupDto);
            }

            var result = await _authService.SignupAsync(signupDto, cancellationToken);
            if (!result.IsSuccess)
            {
                ModelState.AddModelError(string.Empty, result.Message);
                return View(signupDto);
            }

            await _auditLogService.LogAsync(
                "SignupSuccess",
                actorEmail: signupDto.Email,
                actorRole: DomainStatusNames.RoleEmployee,
                details: "Public employee signup completed.",
                ipAddress: ClientIp,
                cancellationToken: cancellationToken);

            TempData["Success"] = $"{signupDto.Role} account has been created successfully. Please login.";
            return RedirectToAction("Login", "Account");
        }

        // =========================================================
        // HR / ADMIN INVITATION ACCEPTANCE
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> AcceptInvite(string token, CancellationToken cancellationToken = default)
        {
            var invite = await _invitationService.ValidateTokenAsync(token, cancellationToken);
            if (invite == null)
            {
                TempData["Error"] = "This invitation link is invalid or has expired.";
                return RedirectToAction(nameof(Login));
            }

            return View(new AcceptInviteDto
            {
                Token = token,
                Name = invite.Name,
                Email = invite.Email,
                Role = invite.Role
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> AcceptInvite(AcceptInviteDto dto, CancellationToken cancellationToken = default)
        {
            if (!ModelState.IsValid)
            {
                return View(dto);
            }

            var result = await _invitationService.AcceptInvitationAsync(dto.Token, dto.Password, cancellationToken);
            if (!result.Success)
            {
                ModelState.AddModelError(string.Empty, result.Message);
                return View(dto);
            }

            await _auditLogService.LogAsync(
                "InviteAccepted",
                actorEmail: dto.Email,
                actorRole: dto.Role,
                details: $"Activated {dto.Role} account via secure invitation.",
                ipAddress: ClientIp,
                cancellationToken: cancellationToken);

            TempData["Success"] = result.Message;
            return RedirectToAction(nameof(Login));
        }

        // =========================================================
        // LOGOUT - POST ONLY (CSRF-safe)
        // =========================================================
        [HttpGet]
        public IActionResult Logout()
        {
            return RedirectToAction("Index", "Dashboard");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [ActionName("Logout")]
        public async Task<IActionResult> LogoutPost(CancellationToken cancellationToken = default)
        {
            var userId = int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : (int?)null;
            var email = User.FindFirst(ClaimTypes.Email)?.Value;
            var role = User.FindFirst(ClaimTypes.Role)?.Value;

            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

            foreach (var cookie in Request.Cookies.Keys)
            {
                Response.Cookies.Delete(cookie);
            }

            if (userId.HasValue)
            {
                await _auditLogService.LogAsync(
                    "Logout",
                    userId: userId,
                    actorEmail: email,
                    actorRole: role,
                    details: "User signed out.",
                    ipAddress: ClientIp,
                    cancellationToken: cancellationToken);
            }

            TempData.Clear();
            TempData["Success"] = "You have been successfully logged out.";

            return RedirectToAction("Index", "Dashboard");
        }

        // =========================================================
        // ACCESS DENIED
        // =========================================================
        [HttpGet]
        public IActionResult AccessDenied()
        {
            return View();
        }
    }
}
