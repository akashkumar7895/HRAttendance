using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Infrastructure.Repositories;
using Xunit;

namespace HRAttendanceMVC.Tests;

public class AttendanceAndEmployeeTests
{
    [Fact]
    public async Task PunchInAndOut_WebPortal_IgnoresSpoofedBrowserClientTime_UsesAuthoritativeServerTime()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.att@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "ATT01",
            FirstName = "Priya",
            LastName = "Nair",
            Email = "priya@test.local",
            Department = "Ops",
            Designation = "Lead",
            JoiningDate = new DateTime(2025, 1, 10),
            HrUserId = hr.Id
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        // 04:00:00 UTC = 09:30:00 IST
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 12, 4, 0, 0, TimeSpan.Zero));
        var expectedInIst = TimeHelper.NowFrom(fakeTime).TimeOfDay;
        var service = new AttendanceService(new UnitOfWork(db), fakeTime);

        // Browser attempts to spoof 08:00:00 check-in
        var punchIn = await service.PunchInAsync(emp.Id, "Morning", new TimeSpan(8, 0, 0), DomainStatusNames.SourceWebPortal);
        Assert.True(punchIn.Success);
        Assert.Equal(new TimeSpan(expectedInIst.Hours, expectedInIst.Minutes, expectedInIst.Seconds), punchIn.Data!.CheckIn);

        // Duplicate punch-in on same day must fail
        var duplicate = await service.PunchInAsync(emp.Id, null, null, DomainStatusNames.SourceWebPortal);
        Assert.False(duplicate.Success);

        // Advance server time by 8 hours -> PunchOut ignores spoofed clientTime
        fakeTime.Advance(TimeSpan.FromHours(8));
        var expectedOutIst = TimeHelper.NowFrom(fakeTime).TimeOfDay;
        var punchOut = await service.PunchOutAsync(emp.Id, "Evening", new TimeSpan(23, 59, 0), DomainStatusNames.SourceWebPortal);

        Assert.True(punchOut.Success);
        Assert.Equal(new TimeSpan(expectedOutIst.Hours, expectedOutIst.Minutes, expectedOutIst.Seconds), punchOut.Data!.CheckOut);
    }

    [Fact]
    public async Task RecordBiometricPunch_EnforcesTenantScope_NoCrossTenantCollision()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("tenant1@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("tenant2@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        // Same numeric/code identifier in two separate HR tenants
        var emp1 = new Employee
        {
            EmployeeCode = "101",
            FirstName = "TenantOne",
            LastName = "Worker",
            Email = "t1@test.local",
            Department = "Sales",
            Designation = "Rep",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        };
        var emp2 = new Employee
        {
            EmployeeCode = "101",
            FirstName = "TenantTwo",
            LastName = "Worker",
            Email = "t2@test.local",
            Department = "Sales",
            Designation = "Rep",
            JoiningDate = DateTime.Today,
            HrUserId = hr2.Id
        };
        db.Employees.AddRange(emp1, emp2);
        await db.SaveChangesAsync();

        var service = new AttendanceService(new UnitOfWork(db));
        var punchTime = new DateTime(2026, 8, 12, 9, 15, 0);

        var res = await service.RecordBiometricPunchAsync("101", punchTime, "in", "DEV-T2", hrUserId: hr2.Id);

        Assert.True(res.Success);
        Assert.Equal(emp2.Id, res.Data!.EmployeeId);
        Assert.Equal("DEV-T2", res.Data.DeviceId);
        Assert.False(db.Attendances.Any(a => a.EmployeeId == emp1.Id));
    }

    [Fact]
    public async Task EmployeeService_EnforcesPerTenantUniqueCode_AndBlocksDeleteWhenAttendanceExists()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr.emp1@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr.emp2@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        var service = new EmployeeService(new UnitOfWork(db));

        var e1 = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "E-900",
            FirstName = "Kiran",
            LastName = "Rao",
            Email = "kiran1@test.local",
            Department = "IT",
            Designation = "Admin",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        });
        Assert.True(e1.Success);

        // Same code in same tenant -> rejected
        var dupSameTenant = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "E-900",
            FirstName = "Other",
            LastName = "User",
            Email = "other@test.local",
            Department = "IT",
            Designation = "Admin",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        });
        Assert.False(dupSameTenant.Success);

        // Same code in different tenant -> allowed
        var sameCodeOtherTenant = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "E-900",
            FirstName = "Kiran2",
            LastName = "Rao2",
            Email = "kiran2@test.local",
            Department = "IT",
            Designation = "Admin",
            JoiningDate = DateTime.Today,
            HrUserId = hr2.Id
        });
        Assert.True(sameCodeOtherTenant.Success);

        // Add attendance and check delete guard
        db.Attendances.Add(new Attendance
        {
            EmployeeId = e1.Data!.Id,
            AttendanceDate = DateTime.Today,
            Status = DomainStatusNames.AttendancePresent
        });
        await db.SaveChangesAsync();

        var deleteAttempt = await service.DeleteEmployeeAsync(e1.Data.Id);
        Assert.False(deleteAttempt.Success);

        // SuperAdmin force delete removes employee and linked attendance records
        var forceDelete = await service.ForceDeleteEmployeeAsync(e1.Data.Id);
        Assert.True(forceDelete.Success);
        Assert.Null(await service.GetEmployeeByIdAsync(e1.Data.Id));
        Assert.False(db.Attendances.Any(a => a.EmployeeId == e1.Data.Id));
    }
}
