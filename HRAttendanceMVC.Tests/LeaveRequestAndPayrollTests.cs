using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Infrastructure.Repositories;
using Xunit;

namespace HRAttendanceMVC.Tests;

public class LeaveRequestAndPayrollTests
{
    [Fact]
    public async Task CreateLeaveRequest_ForcesPendingStatus_EvenWhenCallerSuppliesApproved()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr1@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "EMP001",
            FirstName = "Aarav",
            LastName = "Sharma",
            Email = "aarav@test.local",
            Department = "Engineering",
            Designation = "Developer",
            JoiningDate = new DateTime(2025, 1, 1),
            HrUserId = hr.Id
        };
        var leaveType = new LeaveType { Name = "Casual Leave", HrUserId = hr.Id };
        db.Employees.Add(emp);
        db.LeaveTypes.Add(leaveType);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var settingRepo = new SystemSettingRepository(db);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 6, 10, 5, 0, 0, TimeSpan.Zero));
        var service = new LeaveRequestService(uow, settingRepo, time);

        var request = new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = leaveType.Id,
            FromDate = new DateTime(2026, 6, 15),
            ToDate = new DateTime(2026, 6, 16),
            Reason = "Family function",
            Status = DomainStatusNames.LeaveApproved // Overposting attempt
        };

        var result = await service.CreateLeaveRequestAsync(request);

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(DomainStatusNames.LeavePending, result.Data!.Status);
    }

    [Fact]
    public async Task CreateLeaveRequest_RejectsDurationExceedingMaxSetting()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr2@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        db.SystemSettings.Add(new SystemSetting
        {
            MaxLeaveDaysPerRequest = 5
        });
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "EMP002",
            FirstName = "Neha",
            LastName = "Verma",
            Email = "neha@test.local",
            Department = "HR",
            Designation = "Executive",
            JoiningDate = new DateTime(2025, 2, 1),
            HrUserId = hr.Id
        };
        var leaveType = new LeaveType { Name = "Earned Leave", HrUserId = hr.Id };
        db.Employees.Add(emp);
        db.LeaveTypes.Add(leaveType);
        await db.SaveChangesAsync();

        var service = new LeaveRequestService(new UnitOfWork(db), new SystemSettingRepository(db));
        var result = await service.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = leaveType.Id,
            FromDate = new DateTime(2026, 7, 1),
            ToDate = new DateTime(2026, 7, 10), // 10 days > max 5
            Reason = "Long trip"
        });

        Assert.False(result.Success);
        Assert.Contains("5", result.Message);
    }

    [Fact]
    public async Task CreateLeaveRequest_RejectsToDateBeforeFromDate()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var service = new LeaveRequestService(new UnitOfWork(db));

        var result = await service.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = 1,
            LeaveTypeId = 1,
            FromDate = new DateTime(2026, 7, 10),
            ToDate = new DateTime(2026, 7, 8)
        });

        Assert.False(result.Success);
        Assert.Contains("To Date", result.Message);
    }

    [Fact]
    public async Task CreatePayroll_PreventsDuplicateForSameEmployeeMonthAndYear_AndMarksPaid()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr3@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "EMP003",
            FirstName = "Rohan",
            LastName = "Patel",
            Email = "rohan@test.local",
            Department = "Finance",
            Designation = "Analyst",
            JoiningDate = new DateTime(2025, 3, 1),
            HrUserId = hr.Id
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        var payrollService = new PayrollService(new UnitOfWork(db), new FakeTimeProvider(DateTimeOffset.UtcNow));

        var first = await payrollService.CreatePayrollAsync(new Payroll
        {
            EmployeeId = emp.Id,
            Month = 5,
            Year = 2026,
            BasicSalary = 50000m,
            HRA = 10000m,
            OtherAllowances = 2000m,
            Deductions = 3000m
        });

        Assert.True(first.Success);
        Assert.Equal(DomainStatusNames.PayrollPending, first.Data!.Status);

        var duplicate = await payrollService.CreatePayrollAsync(new Payroll
        {
            EmployeeId = emp.Id,
            Month = 5,
            Year = 2026,
            BasicSalary = 50000m
        });

        Assert.False(duplicate.Success);

        var markPaid = await payrollService.MarkAsPaidAsync(first.Data.Id);
        Assert.True(markPaid.Success);

        var updated = await payrollService.GetPayrollByIdAsync(first.Data.Id);
        Assert.Equal(DomainStatusNames.PayrollPaid, updated!.Status);
    }

    [Fact]
    public async Task LeaveRequest_UpdateAndDelete_WorkCleanly()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.lr@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "EMP004",
            FirstName = "Sana",
            LastName = "Khan",
            Email = "sana@test.local",
            Department = "Sales",
            Designation = "Exec",
            JoiningDate = new DateTime(2025, 4, 1),
            HrUserId = hr.Id
        };
        var leaveType = new LeaveType { Name = "Sick Leave", HrUserId = hr.Id };
        db.Employees.Add(emp);
        db.LeaveTypes.Add(leaveType);
        await db.SaveChangesAsync();

        var service = new LeaveRequestService(new UnitOfWork(db), new SystemSettingRepository(db));
        var created = await service.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = leaveType.Id,
            FromDate = new DateTime(2026, 10, 5),
            ToDate = new DateTime(2026, 10, 6),
            Reason = "Fever"
        });
        Assert.True(created.Success);

        var updated = await service.UpdateLeaveRequestAsync(created.Data!.Id, new LeaveRequest
        {
            Id = created.Data.Id,
            EmployeeId = emp.Id,
            LeaveTypeId = leaveType.Id,
            FromDate = new DateTime(2026, 10, 5),
            ToDate = new DateTime(2026, 10, 7),
            Status = DomainStatusNames.LeaveApproved,
            Reason = "Extended rest"
        });
        Assert.True(updated.Success);
        Assert.Equal(DomainStatusNames.LeaveApproved, updated.Data!.Status);

        var deleted = await service.DeleteLeaveRequestAsync(created.Data.Id);
        Assert.True(deleted.Success);
        Assert.Null(await service.GetLeaveRequestByIdAsync(created.Data.Id));
    }

    [Fact]
    public async Task LeaveRequestController_EmployeeIndex_ShowsOwnApprovedAndRejectedLeaves()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.view@test.local", DomainStatusNames.RoleHR);
        var empUser = TestDbFactory.CreateUser("emp.view@test.local", DomainStatusNames.RoleEmployee);
        db.Users.AddRange(hr, empUser);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "EMP099",
            FirstName = "Kunal",
            LastName = "Mehta",
            Email = "emp.view@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = new DateTime(2025, 1, 1),
            HrUserId = hr.Id
        };
        var leaveType = new LeaveType { Name = "Casual Leave", HrUserId = hr.Id };
        db.Employees.Add(emp);
        db.LeaveTypes.Add(leaveType);
        await db.SaveChangesAsync();

        db.LeaveRequests.AddRange(
            new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                FromDate = new DateTime(2026, 11, 20),
                ToDate = new DateTime(2026, 11, 20),
                Reason = "Wedding",
                Status = DomainStatusNames.LeaveApproved
            },
            new LeaveRequest
            {
                EmployeeId = emp.Id,
                LeaveTypeId = leaveType.Id,
                FromDate = new DateTime(2026, 11, 22),
                ToDate = new DateTime(2026, 11, 22),
                Reason = "Travel",
                Status = DomainStatusNames.LeaveRejected
            });
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var leaveService = new LeaveRequestService(uow, new SystemSettingRepository(db));
        var empService = new EmployeeService(uow);
        var ltService = new LeaveTypeService(uow);
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var controller = new HRAttendanceMVC.Controllers.LeaveRequestController(leaveService, empService, ltService, auditService, db);

        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, empUser.Id.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, empUser.Email),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleEmployee)
        }, "CookieAuth"));
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = principal }
        };

        var result = await controller.Index();
        var view = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(result);
        var model = Assert.IsAssignableFrom<IEnumerable<LeaveRequest>>(view.Model).ToList();

        Assert.Equal(2, model.Count);
        Assert.Contains(model, x => x.Status == DomainStatusNames.LeaveApproved);
        Assert.Contains(model, x => x.Status == DomainStatusNames.LeaveRejected);
    }
}
