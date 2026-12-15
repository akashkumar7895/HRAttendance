using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Controllers;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Infrastructure.Repositories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HRAttendanceMVC.Tests;

public class SecurityAndAuthTests
{
    [Fact]
    public async Task SignupAsync_RejectsWeakPassword_AndCreatesStrongPasswordAccount()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.signup@test.local", DomainStatusNames.RoleHR);
        hr.CompanyName = "Acme Co";
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        db.Employees.Add(new Employee
        {
            EmployeeCode = "EMP-SU1",
            FirstName = "Strong",
            LastName = "User",
            Email = "strong@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id
        });
        await db.SaveChangesAsync();

        var userRepo = new UserRepository(db);
        var empRepo = new EmployeeRepository(db);
        var authService = new AuthService(userRepo, new FakeTimeProvider(DateTimeOffset.UtcNow), empRepo);

        var weakResult = await authService.SignupAsync(new SignupDto
        {
            Name = "Weak User",
            Email = "weak@test.local",
            Password = "password",
            Role = DomainStatusNames.RoleEmployee
        });

        Assert.False(weakResult.IsSuccess);

        var strongResult = await authService.SignupAsync(new SignupDto
        {
            Name = "Strong User",
            Email = "strong@test.local",
            Password = "Password123",
            Role = DomainStatusNames.RoleEmployee
        });

        Assert.True(strongResult.IsSuccess);
        var created = await userRepo.GetByEmailAsync("strong@test.local");
        Assert.NotNull(created);
        Assert.Equal("Acme Co", created!.CompanyName);
        Assert.False(string.IsNullOrWhiteSpace(created.SecurityStamp));
    }

    [Fact]
    public async Task EmployeeAuth_RequiresMatchingHrEmployeeEmailAndName_BlocksUnknownOrMismatched()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.strict@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        db.Employees.Add(new Employee
        {
            EmployeeCode = "EMP-ST1",
            FirstName = "Neha",
            LastName = "Verma",
            Email = "neha.verma@test.local",
            Department = "Finance",
            Designation = "Analyst",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var userRepo = new UserRepository(db);
        var empRepo = new EmployeeRepository(db);
        var authService = new AuthService(userRepo, new FakeTimeProvider(DateTimeOffset.UtcNow), empRepo);

        // 1. Unknown email cannot sign up
        var unknownSignup = await authService.SignupAsync(new SignupDto
        {
            Name = "Random Outsider",
            Email = "outsider@test.local",
            Password = "Password123",
            Role = DomainStatusNames.RoleEmployee
        });
        Assert.False(unknownSignup.IsSuccess);

        // 2. Registered email with mismatched name cannot sign up
        var wrongNameSignup = await authService.SignupAsync(new SignupDto
        {
            Name = "Wrong Name",
            Email = "neha.verma@test.local",
            Password = "Password123",
            Role = DomainStatusNames.RoleEmployee
        });
        Assert.False(wrongNameSignup.IsSuccess);

        // 3. Exact matching name + email (case-insensitive) succeeds
        var validSignup = await authService.SignupAsync(new SignupDto
        {
            Name = "  neha   verma ",
            Email = "NEHA.VERMA@test.local",
            Password = "Password123",
            Role = DomainStatusNames.RoleEmployee
        });
        Assert.True(validSignup.IsSuccess);

        // 4. Unregistered Employee user row cannot log in
        var orphanUser = TestDbFactory.CreateUser("orphan.emp@test.local", DomainStatusNames.RoleEmployee);
        db.Users.Add(orphanUser);
        await db.SaveChangesAsync();

        var orphanLogin = await authService.AuthenticateAsync(new LoginDto
        {
            Email = "orphan.emp@test.local",
            Password = "StrongPass1!"
        });
        Assert.False(orphanLogin.IsSuccess);
    }

    [Fact]
    public async Task AuthenticateAsync_LocksOutAfterFiveFailedAttempts_AndBlocksIsBlockedUsers()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var user = TestDbFactory.CreateUser("lockme@test.local", DomainStatusNames.RoleEmployee);
        var blockedUser = TestDbFactory.CreateUser("blocked@test.local", DomainStatusNames.RoleHR, isBlocked: true);
        db.Users.AddRange(user, blockedUser);
        await db.SaveChangesAsync();

        var time = new FakeTimeProvider(new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero));
        var authService = new AuthService(new UserRepository(db), time);

        for (int i = 1; i <= 4; i++)
        {
            var fail = await authService.AuthenticateAsync(new LoginDto { Email = "lockme@test.local", Password = "Wrong123!" });
            Assert.False(fail.IsSuccess);
            Assert.False(fail.IsLockedOut);
        }

        // 5th failure triggers 15-min lockout
        var fifth = await authService.AuthenticateAsync(new LoginDto { Email = "lockme@test.local", Password = "Wrong123!" });
        Assert.False(fifth.IsSuccess);
        Assert.True(fifth.IsLockedOut);

        // Even the correct password fails while locked out
        var duringLockout = await authService.AuthenticateAsync(new LoginDto { Email = "lockme@test.local", Password = "StrongPass1!" });
        Assert.False(duringLockout.IsSuccess);
        Assert.True(duringLockout.IsLockedOut);

        // After 16 minutes, login succeeds again
        time.Advance(TimeSpan.FromMinutes(16));
        var afterLockout = await authService.AuthenticateAsync(new LoginDto { Email = "lockme@test.local", Password = "StrongPass1!" });
        Assert.True(afterLockout.IsSuccess);

        // Blocked user is always rejected
        var blockedRes = await authService.AuthenticateAsync(new LoginDto { Email = "blocked@test.local", Password = "StrongPass1!" });
        Assert.False(blockedRes.IsSuccess);
        Assert.True(blockedRes.IsBlocked);
    }

    [Fact]
    public async Task HrInvitationService_CreatesValidatesAndAcceptsSingleUseToken()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var invRepo = new HrInvitationRepository(db);
        var userRepo = new UserRepository(db);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero));
        var service = new HrInvitationService(invRepo, userRepo, time);

        // Cannot invite Employee role via HR invitation workflow
        var invalidRole = await service.CreateInvitationAsync("Test", "a@test.local", "Co", DomainStatusNames.RoleEmployee, 1);
        Assert.False(invalidRole.Success);

        var created = await service.CreateInvitationAsync("New HR", "newhr@test.local", "Acme Corp", DomainStatusNames.RoleHR, 1);
        Assert.True(created.Success);
        Assert.False(string.IsNullOrWhiteSpace(created.RawToken));

        var validInvite = await service.ValidateTokenAsync(created.RawToken!);
        Assert.NotNull(validInvite);
        Assert.Equal("newhr@test.local", validInvite!.Email);

        var accepted = await service.AcceptInvitationAsync(created.RawToken!, "InvitePass123");
        Assert.True(accepted.Success);

        // Single-use token cannot be reused
        var reuse = await service.ValidateTokenAsync(created.RawToken!);
        Assert.Null(reuse);

        var createdUser = await userRepo.GetByEmailAsync("newhr@test.local");
        Assert.NotNull(createdUser);
        Assert.Equal(DomainStatusNames.RoleHR, createdUser!.Role);
    }

    [Fact]
    public void PermissionConstants_GrantsSuperAdminEverything_AndRespectsCustomPermissions()
    {
        var superAdmin = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, DomainStatusNames.RoleSuperAdmin)
        }, "CookieAuth"));
        Assert.True(PermissionConstants.HasPermission(superAdmin, PermissionConstants.Payroll));

        var restrictedEmployee = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, DomainStatusNames.RoleEmployee),
            new Claim("Permissions", PermissionConstants.Attendance)
        }, "CookieAuth"));
        Assert.True(PermissionConstants.HasPermission(restrictedEmployee, PermissionConstants.Attendance));
        Assert.False(PermissionConstants.HasPermission(restrictedEmployee, PermissionConstants.Payroll));
    }

    [Fact]
    public async Task BiometricController_RejectsMissingOrInvalidKey_AndBlocksReplayAttack()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.bio@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        db.Employees.Add(new HRAttendanceMVC.Domain.Enities.Employee
        {
            EmployeeCode = "BIO-CODE-10",
            EmployeeSerialNumber = "SN-BIO10",
            FirstName = "Bio",
            LastName = "User",
            Email = "bio10@test.local",
            Department = "Ops",
            Designation = "Tech",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id
        });
        await db.SaveChangesAsync();

        var attendanceService = new AttendanceService(new UnitOfWork(db));
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BiometricAuth:ApiKey"] = "SuperSecretDeviceKey-2026"
            })
            .Build();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = new BiometricController(attendanceService, auditService, config, cache, NullLogger<BiometricController>.Instance);

        var payload = JsonDocument.Parse("""{"serialNumber":"SN-BIO10","employeeName":"Bio User","punchTime":"2026-09-02T09:30:00","deviceId":"DEV-1","type":"in"}""").RootElement;

        // Missing header -> 401
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var noKeyResult = await controller.RecordPunch(payload);
        Assert.IsType<UnauthorizedObjectResult>(noKeyResult);

        // Wrong header -> 401
        var badHttp = new DefaultHttpContext();
        badHttp.Request.Headers["X-Biometric-Key"] = "WrongKey";
        controller.ControllerContext = new ControllerContext { HttpContext = badHttp };
        var badKeyResult = await controller.RecordPunch(payload);
        Assert.IsType<UnauthorizedObjectResult>(badKeyResult);

        // Valid key -> 200 OK
        var goodHttp = new DefaultHttpContext();
        goodHttp.Request.Headers["X-Biometric-Key"] = "SuperSecretDeviceKey-2026";
        controller.ControllerContext = new ControllerContext { HttpContext = goodHttp };
        var okResult = await controller.RecordPunch(payload);
        Assert.IsType<OkObjectResult>(okResult);

        // Replay of identical payload -> 409 Conflict
        var replayResult = await controller.RecordPunch(payload);
        Assert.IsType<ConflictObjectResult>(replayResult);
    }

    [Fact]
    public void SecurityAttributes_MustProtectBiometricSimulationAndFooterMutations()
    {
        var simulateMethod = typeof(BiometricController).GetMethod(nameof(BiometricController.SimulateTestPunch));
        Assert.NotNull(simulateMethod);
        Assert.NotNull(simulateMethod!.GetCustomAttribute<AuthorizeAttribute>());
        Assert.NotNull(simulateMethod.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());

        var addAnnouncement = typeof(FooterController).GetMethod(nameof(FooterController.AddAnnouncement));
        var deleteEvent = typeof(FooterController).GetMethod(nameof(FooterController.DeleteEvent));
        Assert.NotNull(addAnnouncement?.GetCustomAttribute<AuthorizeAttribute>());
        Assert.NotNull(deleteEvent?.GetCustomAttribute<AuthorizeAttribute>());
    }

    private sealed class CapturingAuthService : IAuthenticationService
    {
        public ClaimsPrincipal? SignedInPrincipal { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
            => Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
            => Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
            => Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
        {
            SignedInPrincipal = principal;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task AccountController_Login_UsesEmployeeProfileFullName_WhenMatched()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.sync@test.local", DomainStatusNames.RoleHR);
        var empUser = TestDbFactory.CreateUser("aa12@test.local", DomainStatusNames.RoleEmployee);
        empUser.Name = "aa"; // mismatched signup name
        db.Users.AddRange(hr, empUser);
        await db.SaveChangesAsync();

        db.Employees.Add(new Employee
        {
            EmployeeCode = "002",
            FirstName = "Aarav",
            LastName = "Kumar",
            Email = "aa12@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id
        });
        await db.SaveChangesAsync();

        var userRepo = new UserRepository(db);
        var uow = new UnitOfWork(db);
        var authService = new AuthService(userRepo, new FakeTimeProvider(DateTimeOffset.UtcNow), new EmployeeRepository(db));
        var settingService = new SystemSettingService(new SystemSettingRepository(db));
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var inviteService = new HrInvitationService(new HrInvitationRepository(db), userRepo);
        var empService = new EmployeeService(uow);

        var controller = new AccountController(authService, settingService, auditService, inviteService, empService, userRepo);
        var capturingAuth = new CapturingAuthService();
        var services = new ServiceCollection()
            .AddSingleton<IAuthenticationService>(capturingAuth)
            .AddSingleton<Microsoft.AspNetCore.Mvc.Routing.IUrlHelperFactory, Microsoft.AspNetCore.Mvc.Routing.UrlHelperFactory>()
            .BuildServiceProvider();

        var http = new DefaultHttpContext { RequestServices = services };
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        controller.TempData = new TempDataDictionary(http, new NullTempDataProvider());
        controller.Url = new StubUrlHelper(controller.ControllerContext);

        var result = await controller.Login(new LoginDto { Email = "aa12@test.local", Password = "StrongPass1!" });

        Assert.IsType<RedirectToActionResult>(result);
        Assert.NotNull(capturingAuth.SignedInPrincipal);
        Assert.Equal("Aarav Kumar", capturingAuth.SignedInPrincipal!.FindFirst(ClaimTypes.Name)?.Value);
        Assert.Equal("Aarav Kumar", (await userRepo.GetByEmailAsync("aa12@test.local"))!.Name);
    }

    [Fact]
    public void RoleAuthorization_EnforcesThreeTierSaasBoundary()
    {
        // SuperAdmin must NOT have access to client-org HR controllers
        var empAuth = typeof(EmployeeController).GetCustomAttribute<AuthorizeAttribute>();
        var attAuth = typeof(AttendanceController).GetCustomAttribute<AuthorizeAttribute>();
        var ltAuth = typeof(LeaveTypeController).GetCustomAttribute<AuthorizeAttribute>();
        var lrAuth = typeof(LeaveRequestController).GetCustomAttribute<AuthorizeAttribute>();
        var payAuth = typeof(PayrollController).GetCustomAttribute<AuthorizeAttribute>();
        var adminAuth = typeof(AdminController).GetCustomAttribute<AuthorizeAttribute>();
        var superAuth = typeof(SuperAdminController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.Equal("Admin,HR", empAuth?.Roles);
        Assert.Equal("Admin,HR,Employee", attAuth?.Roles);
        Assert.Equal("Admin,HR", ltAuth?.Roles);
        Assert.Equal("Admin,HR,Employee", lrAuth?.Roles);
        Assert.Equal("Admin,HR", payAuth?.Roles);
        Assert.Equal("Admin", adminAuth?.Roles);
        Assert.Equal("SuperAdmin", superAuth?.Roles);
    }

    [Fact]
    public async Task SuperAdmin_CanCreateCoOwnerAndClientAdmin_AndOrgAdmin_ManagesOwnHrsAndEmployees()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var super1 = TestDbFactory.CreateUser("owner1@platform.local", DomainStatusNames.RoleSuperAdmin);
        db.Users.Add(super1);
        await db.SaveChangesAsync();

        var userRepo = new UserRepository(db);
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var settingService = new SystemSettingService(new SystemSettingRepository(db));
        var inviteService = new HrInvitationService(new HrInvitationRepository(db), userRepo);
        var contactService = new ContactService(new ContactRepository(db));

        var superCtrl = new SuperAdminController(userRepo, contactService, settingService, auditService, inviteService, db);
        var superHttp = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, super1.Id.ToString()),
                new Claim(ClaimTypes.Email, super1.Email),
                new Claim(ClaimTypes.Role, DomainStatusNames.RoleSuperAdmin)
            }, "CookieAuth"))
        };
        superCtrl.ControllerContext = new ControllerContext { HttpContext = superHttp };
        superCtrl.TempData = new TempDataDictionary(superHttp, new NullTempDataProvider());

        // 1. SuperAdmin creates second SuperAdmin owner
        await superCtrl.CreateSuperAdmin(new CreateUserDto
        {
            Name = "Co-Owner",
            Email = "owner2@platform.local",
            CompanyName = "Stamens Software",
            Password = "Password123"
        });
        var owner2 = await userRepo.GetByEmailAsync("owner2@platform.local");
        Assert.NotNull(owner2);
        Assert.Equal(DomainStatusNames.RoleSuperAdmin, owner2!.Role);

        // 2. SuperAdmin creates Admins for two separate client organizations
        await superCtrl.CreateAdmin(new CreateUserDto
        {
            Name = "Acme Admin",
            Email = "admin@acme.local",
            CompanyName = "Acme Corp",
            Password = "Password123"
        });
        await superCtrl.CreateAdmin(new CreateUserDto
        {
            Name = "Beta Admin",
            Email = "admin@beta.local",
            CompanyName = "Beta Ltd",
            Password = "Password123"
        });

        var acmeAdmin = await userRepo.GetByEmailAsync("admin@acme.local");
        var betaAdmin = await userRepo.GetByEmailAsync("admin@beta.local");
        Assert.NotNull(acmeAdmin);
        Assert.NotNull(betaAdmin);

        // 3. Acme Org Admin creates an HR and an Employee + Login, isolated from Beta
        var uow = new UnitOfWork(db);
        var adminCtrl = new AdminController(userRepo, new DashboardService(uow), auditService, inviteService, db);
        var acmeHttp = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, acmeAdmin!.Id.ToString()),
                new Claim(ClaimTypes.Email, acmeAdmin.Email),
                new Claim(ClaimTypes.Role, DomainStatusNames.RoleAdmin),
                new Claim("OrgId", acmeAdmin.Id.ToString())
            }, "CookieAuth"))
        };
        adminCtrl.ControllerContext = new ControllerContext { HttpContext = acmeHttp };
        adminCtrl.TempData = new TempDataDictionary(acmeHttp, new NullTempDataProvider());

        await adminCtrl.CreateHr(new CreateOrgHrDto
        {
            Name = "Acme HR",
            Email = "hr@acme.local",
            Password = "Password123",
            SelectedPermissions = new List<string> { PermissionConstants.Employees, PermissionConstants.Payroll }
        });

        var acmeHr = await userRepo.GetByEmailAsync("hr@acme.local");
        Assert.NotNull(acmeHr);
        Assert.Equal(acmeAdmin.Id, acmeHr!.OrganizationAdminId);
        Assert.Equal("Acme Corp", acmeHr.CompanyName);
        Assert.Equal(acmeAdmin.Id, PermissionConstants.ResolveOrganizationId(acmeHr.Role, acmeHr.Id, acmeHr.OrganizationAdminId, acmeHr.CreatedByUserId));

        // Beta Admin cannot edit Acme HR
        var betaHttp = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, betaAdmin!.Id.ToString()),
                new Claim(ClaimTypes.Email, betaAdmin.Email),
                new Claim(ClaimTypes.Role, DomainStatusNames.RoleAdmin),
                new Claim("OrgId", betaAdmin.Id.ToString())
            }, "CookieAuth"))
        };
        adminCtrl.ControllerContext = new ControllerContext { HttpContext = betaHttp };
        var crossOrgEdit = await adminCtrl.EditHr(acmeHr.Id);
        Assert.IsType<NotFoundResult>(crossOrgEdit);

        // Acme HR and Acme Admin share Acme's Employee scope, isolated from Beta
        var acmeEmp = new Employee
        {
            EmployeeCode = "AC-01",
            FirstName = "Rohan",
            LastName = "Shah",
            Email = "rohan@acme.local",
            Department = "Sales",
            Designation = "Exec",
            JoiningDate = DateTime.Today,
            HrUserId = acmeAdmin.Id
        };
        db.Employees.Add(acmeEmp);
        await db.SaveChangesAsync();

        var empCtrl = new EmployeeController(new EmployeeService(uow), auditService, userRepo);
        empCtrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, acmeHr.Id.ToString()),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR),
                    new Claim("OrgId", acmeAdmin.Id.ToString())
                }, "CookieAuth"))
            }
        };
        var hrView = Assert.IsType<ViewResult>(await empCtrl.Index());
        var hrList = Assert.IsAssignableFrom<IEnumerable<Employee>>(hrView.Model).ToList();
        Assert.Single(hrList);
        Assert.Equal("AC-01", hrList[0].EmployeeCode);

        // Beta Admin sees 0 employees
        empCtrl.ControllerContext = new ControllerContext { HttpContext = betaHttp };
        var betaView = Assert.IsType<ViewResult>(await empCtrl.Index());
        var betaList = Assert.IsAssignableFrom<IEnumerable<Employee>>(betaView.Model).ToList();
        Assert.Empty(betaList);
    }

    [Fact]
    public async Task Employee_Cannot_Access_Customers_Or_Engage_Endpoints()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var controller = new FooterController(null!, db);

        // Employee role must be forbidden from Customers (HrHelp, Videos, OnboardingOffboarding, Customers) and Engage
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "50"),
                    new Claim(ClaimTypes.Email, "emp@test.local"),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleEmployee)
                }, "CookieAuth"))
            }
        };

        Assert.IsType<ForbidResult>(controller.HrHelp());
        Assert.IsType<ForbidResult>(controller.Videos());
        Assert.IsType<ForbidResult>(await controller.Engage());
        Assert.IsType<ForbidResult>(await controller.OnboardingOffboarding());
        Assert.IsType<ForbidResult>(controller.Customers());

        // Engage interactive endpoints must exclude Employee role
        foreach (var methodName in new[] { nameof(FooterController.ToggleEventRsvp), nameof(FooterController.AddPost), nameof(FooterController.LikePost) })
        {
            var method = typeof(FooterController).GetMethod(methodName);
            var authAttr = method!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(authAttr);
            Assert.Equal("SuperAdmin,Admin,HR", authAttr!.Roles);
        }

        // HR role retains access
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "51"),
                    new Claim(ClaimTypes.Email, "hr@test.local"),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR)
                }, "CookieAuth"))
            }
        };

        Assert.IsType<ViewResult>(controller.HrHelp());
        Assert.IsType<ViewResult>(controller.Videos());
        Assert.IsType<ViewResult>(await controller.Engage());
        Assert.IsType<ViewResult>(await controller.OnboardingOffboarding());
        Assert.IsType<ViewResult>(controller.Customers());
    }

    [Fact]
    public void AuthAndUserManagementViews_EnforcePerUserPasswordAutocompleteHints()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string ReadView(params string[] parts) => File.ReadAllText(Path.Combine(new[] { repoRoot, "HRAttendanceMVC", "Views" }.Concat(parts).ToArray()));

        var loginView = ReadView("Account", "Login.cshtml");
        Assert.Contains("autocomplete=\"username\"", loginView);
        Assert.Contains("autocomplete=\"current-password\"", loginView);

        var signupView = ReadView("Account", "Signup.cshtml");
        Assert.Contains("autocomplete=\"username\"", signupView);
        Assert.Contains("autocomplete=\"new-password\"", signupView);

        var inviteView = ReadView("Account", "AcceptInvite.cshtml");
        Assert.Contains("autocomplete=\"username\"", inviteView);
        Assert.Contains("autocomplete=\"new-password\"", inviteView);

        foreach (var adminViewPath in new[]
        {
            new[] { "Admin", "CreateHr.cshtml" },
            new[] { "Admin", "EditHr.cshtml" },
            new[] { "Admin", "EmployeeAccounts.cshtml" },
            new[] { "SuperAdmin", "CreateAdmin.cshtml" },
            new[] { "SuperAdmin", "CreateSuperAdmin.cshtml" },
            new[] { "SuperAdmin", "EditUser.cshtml" }
        })
        {
            var html = ReadView(adminViewPath);
            Assert.Contains("autocomplete=\"off\"", html);
            Assert.Contains("autocomplete=\"new-password\"", html);
            Assert.Contains("onfocus=\"this.removeAttribute('readonly');\"", html);
        }
    }

    [Fact]
    public void PermissionConstants_SupportsSeparateReadAndEdit_AndLegacyCompatibility()
    {
        var readOnlyHr = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR),
            new Claim("Permissions", $"{PermissionConstants.ReadKey(PermissionConstants.Employees)},{PermissionConstants.EditKey(PermissionConstants.Payroll)}")
        }, "CookieAuth"));

        Assert.True(PermissionConstants.HasPermission(readOnlyHr, PermissionConstants.Employees));
        Assert.True(PermissionConstants.HasReadPermission(readOnlyHr, PermissionConstants.Employees));
        Assert.False(PermissionConstants.HasEditPermission(readOnlyHr, PermissionConstants.Employees));

        Assert.True(PermissionConstants.HasPermission(readOnlyHr, PermissionConstants.Payroll));
        Assert.False(PermissionConstants.HasReadPermission(readOnlyHr, PermissionConstants.Payroll));
        Assert.True(PermissionConstants.HasEditPermission(readOnlyHr, PermissionConstants.Payroll));

        var legacyHr = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR),
            new Claim("Permissions", PermissionConstants.Employees)
        }, "CookieAuth"));
        Assert.True(PermissionConstants.HasReadPermission(legacyHr, PermissionConstants.Employees));
        Assert.True(PermissionConstants.HasEditPermission(legacyHr, PermissionConstants.Employees));

        var expanded = PermissionConstants.ExpandForSelection($"{PermissionConstants.Employees},{PermissionConstants.ReadKey(PermissionConstants.Attendance)}", DomainStatusNames.RoleHR);
        Assert.Contains(PermissionConstants.ReadKey(PermissionConstants.Employees), expanded);
        Assert.Contains(PermissionConstants.EditKey(PermissionConstants.Employees), expanded);
        Assert.Contains(PermissionConstants.ReadKey(PermissionConstants.Attendance), expanded);
        Assert.DoesNotContain(PermissionConstants.EditKey(PermissionConstants.Attendance), expanded);
        Assert.Equal(2, PermissionConstants.CountEnabledModules(string.Join(",", expanded), DomainStatusNames.RoleHR));
    }

    [Fact]
    public void RequirePermissionAttribute_EnforcesReadVsEditAccess()
    {
        var readOnlyHr = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR),
            new Claim("Permissions", PermissionConstants.ReadKey(PermissionConstants.Employees))
        }, "CookieAuth"));

        Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext MakeContext(ClaimsPrincipal user)
        {
            var actionContext = new ActionContext(
                new DefaultHttpContext { User = user },
                new Microsoft.AspNetCore.Routing.RouteData(),
                new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
            return new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(
                actionContext,
                new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>());
        }

        var readAttr = new HRAttendanceMVC.Helpers.RequirePermissionAttribute(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Read);
        var readCtx = MakeContext(readOnlyHr);
        readAttr.OnAuthorization(readCtx);
        Assert.Null(readCtx.Result);

        var editAttr = new HRAttendanceMVC.Helpers.RequirePermissionAttribute(PermissionConstants.Employees, PermissionConstants.PermissionAccess.Edit);
        var editCtx = MakeContext(readOnlyHr);
        editAttr.OnAuthorization(editCtx);
        Assert.IsType<ForbidResult>(editCtx.Result);
    }

    [Fact]
    public async Task AdminController_EditHr_ExpandsLegacyPermissions_AndPersistsSeparateReadEdit()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.perm@test.local", DomainStatusNames.RoleAdmin);
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        var hr = TestDbFactory.CreateUser("hr.perm@test.local", DomainStatusNames.RoleHR);
        hr.OrganizationAdminId = admin.Id;
        hr.CreatedByUserId = admin.Id;
        hr.Permissions = PermissionConstants.Employees; // Legacy full permission
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var userRepo = new UserRepository(db);
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var adminCtrl = new AdminController(userRepo, new DashboardService(uow), auditService, new HrInvitationService(new HrInvitationRepository(db), userRepo), db);
        var adminHttp = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, admin.Id.ToString()),
                new Claim(ClaimTypes.Email, admin.Email),
                new Claim(ClaimTypes.Role, DomainStatusNames.RoleAdmin),
                new Claim("OrgId", admin.Id.ToString())
            }, "CookieAuth"))
        };
        adminCtrl.ControllerContext = new ControllerContext { HttpContext = adminHttp };
        adminCtrl.TempData = new TempDataDictionary(adminHttp, new NullTempDataProvider());

        var getRes = Assert.IsType<ViewResult>(await adminCtrl.EditHr(hr.Id));
        var getDto = Assert.IsType<EditOrgHrDto>(getRes.Model);
        Assert.Contains(PermissionConstants.ReadKey(PermissionConstants.Employees), getDto.SelectedPermissions);
        Assert.Contains(PermissionConstants.EditKey(PermissionConstants.Employees), getDto.SelectedPermissions);

        var postRes = await adminCtrl.EditHr(hr.Id, new EditOrgHrDto
        {
            Id = hr.Id,
            Name = hr.Name,
            Email = hr.Email,
            IsBlocked = false,
            SelectedPermissions = new List<string>
            {
                PermissionConstants.ReadKey(PermissionConstants.Employees),
                PermissionConstants.ReadKey(PermissionConstants.Payroll),
                PermissionConstants.EditKey(PermissionConstants.Payroll)
            }
        });
        Assert.IsType<RedirectToActionResult>(postRes);

        var updatedHr = await userRepo.GetByIdAsNoTrackingAsync(hr.Id);
        Assert.NotNull(updatedHr);
        Assert.Contains(PermissionConstants.ReadKey(PermissionConstants.Employees), updatedHr!.Permissions);
        Assert.DoesNotContain(PermissionConstants.EditKey(PermissionConstants.Employees), updatedHr.Permissions);
        Assert.Contains(PermissionConstants.ReadKey(PermissionConstants.Payroll), updatedHr.Permissions);
        Assert.Contains(PermissionConstants.EditKey(PermissionConstants.Payroll), updatedHr.Permissions);
    }

    private sealed class NullTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private sealed class StubUrlHelper(ActionContext actionContext) : IUrlHelper
    {
        public ActionContext ActionContext { get; } = actionContext;
        public string? Action(Microsoft.AspNetCore.Mvc.Routing.UrlActionContext actionContext) => $"/{actionContext.Controller}/{actionContext.Action}";
        public string? Content(string? contentPath) => contentPath;
        public bool IsLocalUrl(string? url) => true;
        public string? Link(string? routeName, object? values) => "/";
        public string? RouteUrl(Microsoft.AspNetCore.Mvc.Routing.UrlRouteContext routeContext) => "/";
    }
}
