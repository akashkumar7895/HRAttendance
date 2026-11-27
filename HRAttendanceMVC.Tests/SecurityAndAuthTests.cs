using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Controllers;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Infrastructure.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HRAttendanceMVC.Tests;

public class SecurityAndAuthTests
{
    [Fact]
    public async Task SignupAsync_RejectsWeakPassword_AndCreatesStrongPasswordAccount()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var userRepo = new UserRepository(db);
        var authService = new AuthService(userRepo, new FakeTimeProvider(DateTimeOffset.UtcNow));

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
        Assert.False(string.IsNullOrWhiteSpace(created!.SecurityStamp));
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
            EmployeeCode = "BIO10",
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

        var payload = JsonDocument.Parse("""{"employeeCode":"BIO10","punchTime":"2026-09-02T09:30:00","deviceId":"DEV-1","type":"in"}""").RootElement;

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
}
