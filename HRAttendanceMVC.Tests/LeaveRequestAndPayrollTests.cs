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

    [Fact]
    public async Task LeaveRequestController_ExportCsv_FiltersByDateRangeStatusAndTenantIsolation()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr1.csv@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr2.csv@test.local", DomainStatusNames.RoleHR);
        var empUser = TestDbFactory.CreateUser("emp1.csv@test.local", DomainStatusNames.RoleEmployee);
        db.Users.AddRange(hr1, hr2, empUser);
        await db.SaveChangesAsync();

        var emp1 = new Employee { EmployeeCode = "E1", FirstName = "Amit", LastName = "Roy", Email = "emp1.csv@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hr1.Id };
        var emp2 = new Employee { EmployeeCode = "E2", FirstName = "Other", LastName = "Tenant", Email = "other@test.local", Department = "Ops", Designation = "Mgr", JoiningDate = DateTime.Today, HrUserId = hr2.Id };
        var lt1 = new LeaveType { Name = "Casual", HrUserId = hr1.Id };
        var lt2 = new LeaveType { Name = "Sick", HrUserId = hr2.Id };
        db.Employees.AddRange(emp1, emp2);
        db.LeaveTypes.AddRange(lt1, lt2);
        await db.SaveChangesAsync();

        db.LeaveRequests.AddRange(
            new LeaveRequest { EmployeeId = emp1.Id, LeaveTypeId = lt1.Id, FromDate = new DateTime(2026, 11, 10), ToDate = new DateTime(2026, 11, 12), Reason = "=CMD()", Status = DomainStatusNames.LeaveApproved },
            new LeaveRequest { EmployeeId = emp1.Id, LeaveTypeId = lt1.Id, FromDate = new DateTime(2026, 10, 01), ToDate = new DateTime(2026, 10, 02), Reason = "OutOfRange", Status = DomainStatusNames.LeaveApproved },
            new LeaveRequest { EmployeeId = emp2.Id, LeaveTypeId = lt2.Id, FromDate = new DateTime(2026, 11, 11), ToDate = new DateTime(2026, 11, 11), Reason = "CrossTenant", Status = DomainStatusNames.LeaveApproved }
        );
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var controller = new HRAttendanceMVC.Controllers.LeaveRequestController(
            new LeaveRequestService(uow, new SystemSettingRepository(db)),
            new EmployeeService(uow),
            new LeaveTypeService(uow),
            new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow)),
            db);

        var empPrincipal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, empUser.Id.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, empUser.Email),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleEmployee)
        }, "CookieAuth"));
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = empPrincipal }
        };

        var result = await controller.ExportCsv(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), "Approved");
        var file = Assert.IsType<Microsoft.AspNetCore.Mvc.FileContentResult>(result);
        Assert.Equal("text/csv; charset=utf-8", file.ContentType);

        var text = System.Text.Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("\"From Date\"", text);
        Assert.Contains("\"To Date\"", text);
        Assert.Contains(" 10-11-2026", text);
        Assert.Contains(" 12-11-2026", text);
        Assert.Contains("Amit Roy", text);
        Assert.Contains("'=CMD()", text); // Formula injection neutralized
        Assert.DoesNotContain("OutOfRange", text);
        Assert.DoesNotContain("CrossTenant", text);
    }

    [Fact]
    public async Task LeaveTypeController_AdminDelete_ForceDeletesLeaveTypeWithLinkedRequests_WhileHrIsBlocked()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.lt@test.local", DomainStatusNames.RoleAdmin);
        var hr = TestDbFactory.CreateUser("hr.lt@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(admin, hr);
        await db.SaveChangesAsync();

        var adminEmp = new Employee { EmployeeCode = "ALT1", FirstName = "Admin", LastName = "Emp", Email = "ae@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = admin.Id };
        var hrEmp = new Employee { EmployeeCode = "HLT1", FirstName = "Hr", LastName = "Emp", Email = "he@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hr.Id };
        var adminLt = new LeaveType { Name = "Admin Leave", HrUserId = admin.Id };
        var hrLt = new LeaveType { Name = "HR Leave", HrUserId = hr.Id };
        db.Employees.AddRange(adminEmp, hrEmp);
        db.LeaveTypes.AddRange(adminLt, hrLt);
        await db.SaveChangesAsync();

        db.LeaveRequests.AddRange(
            new LeaveRequest { EmployeeId = adminEmp.Id, LeaveTypeId = adminLt.Id, FromDate = DateTime.Today, ToDate = DateTime.Today, Status = DomainStatusNames.LeavePending },
            new LeaveRequest { EmployeeId = hrEmp.Id, LeaveTypeId = hrLt.Id, FromDate = DateTime.Today, ToDate = DateTime.Today, Status = DomainStatusNames.LeavePending }
        );
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var ltController = new HRAttendanceMVC.Controllers.LeaveTypeController(new LeaveTypeService(uow));

        // HR cannot delete leave type that has requests
        var hrHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, hr.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleHR)
            }, "CookieAuth"))
        };
        ltController.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = hrHttp };
        ltController.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(hrHttp, new NoOpTempDataProvider());
        await ltController.Delete(hrLt.Id);
        Assert.NotNull(await db.LeaveTypes.FindAsync(hrLt.Id));

        // Admin CAN delete leave type along with linked requests
        var adminHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleAdmin)
            }, "CookieAuth"))
        };
        ltController.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = adminHttp };
        ltController.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(adminHttp, new NoOpTempDataProvider());
        await ltController.Delete(adminLt.Id);
        Assert.Null(await db.LeaveTypes.FindAsync(adminLt.Id));
        Assert.False(db.LeaveRequests.Any(r => r.LeaveTypeId == adminLt.Id));
    }

    [Fact]
    public async Task PayrollController_AdminDelete_DeletesPayrollOwnedByEmployeeScope()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.pay@test.local", DomainStatusNames.RoleAdmin);
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        var emp = new Employee { EmployeeCode = "AP1", FirstName = "Meera", LastName = "Nair", Email = "meera@test.local", Department = "HR", Designation = "Exec", JoiningDate = DateTime.Today, HrUserId = admin.Id };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        // Simulate a payroll record created under a different HrUserId (e.g. SuperAdmin=1) for Admin's employee
        var payroll = new Payroll { EmployeeId = emp.Id, HrUserId = 9999, Month = 11, Year = 2026, BasicSalary = 40000m };
        db.Payrolls.Add(payroll);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var controller = new HRAttendanceMVC.Controllers.PayrollController(new PayrollService(uow), new EmployeeService(uow), auditService);

        var adminHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, admin.Email),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleAdmin)
            }, "CookieAuth"))
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = adminHttp };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(adminHttp, new NoOpTempDataProvider());

        var result = await controller.Delete(payroll.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(result);
        Assert.Null(await db.Payrolls.FindAsync(payroll.Id));
    }

    [Fact]
    public void Payroll_SlipNo_AutoGeneratesBasedOnEmployeeCodeAndIdFallback()
    {
        var withCode = new Payroll
        {
            Id = 12,
            EmployeeId = 7,
            Month = 11,
            Year = 2026,
            Employee = new Employee { Id = 7, EmployeeCode = "emp007" }
        };
        Assert.Equal("PS-202611-EMP007", withCode.SlipNo);

        var withoutEmployee = new Payroll
        {
            Id = 15,
            EmployeeId = 9,
            Month = 2,
            Year = 2026
        };
        Assert.Equal("PS-202602-ID0009", withoutEmployee.SlipNo);
    }

    [Fact]
    public async Task PayrollController_Details_DisablesAutoDownloadWhenPending_AndAllowsWhenPaid()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.dl@test.local", DomainStatusNames.RoleAdmin);
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        var emp = new Employee { EmployeeCode = "DL01", FirstName = "Riya", LastName = "Das", Email = "riya.dl@test.local", Department = "HR", Designation = "Exec", JoiningDate = DateTime.Today, HrUserId = admin.Id };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        var payroll = new Payroll { EmployeeId = emp.Id, HrUserId = admin.Id, Month = 11, Year = 2026, BasicSalary = 35000m, Status = DomainStatusNames.PayrollPending };
        db.Payrolls.Add(payroll);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var controller = new HRAttendanceMVC.Controllers.PayrollController(new PayrollService(uow), new EmployeeService(uow), auditService);

        var adminHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleAdmin)
            }, "CookieAuth"))
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = adminHttp };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(adminHttp, new NoOpTempDataProvider());

        var pendingResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Details(payroll.Id, download: true));
        Assert.Equal(false, pendingResult.ViewData["AutoDownload"]);

        payroll.Status = DomainStatusNames.PayrollPaid;
        await db.SaveChangesAsync();

        var paidResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Details(payroll.Id, download: true));
        Assert.Equal(true, paidResult.ViewData["AutoDownload"]);
    }

    [Fact]
    public async Task PayrollService_CreateAndUpdate_PersistsCustomFields_AndComputesNetSalary()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.cf@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee { EmployeeCode = "CF01", FirstName = "Arjun", LastName = "Verma", Email = "arjun@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hr.Id };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        var service = new PayrollService(new UnitOfWork(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var created = await service.CreatePayrollAsync(new Payroll
        {
            EmployeeId = emp.Id,
            HrUserId = hr.Id,
            Month = 11,
            Year = 2026,
            BasicSalary = 30000m,
            HRA = 5000m,
            OtherAllowances = 2000m,
            Deductions = 1000m,
            CustomFieldsJson = """[{"name":" Bonus ","type":"Earning","amount":4000},{"name":"PF","type":"Deduction","amount":1500},{"name":"","type":"Earning","amount":500}]"""
        });

        Assert.True(created.Success);
        var saved = await service.GetPayrollByIdAsync(created.Data!.Id);
        Assert.NotNull(saved);
        Assert.Equal(2, saved!.CustomFields.Count);
        Assert.Equal("Bonus", saved.CustomFields[0].Name);
        Assert.Equal(4000m, saved.CustomEarningsTotal);
        Assert.Equal(1500m, saved.CustomDeductionsTotal);
        Assert.Equal(41000m, saved.TotalEarnings);
        Assert.Equal(2500m, saved.TotalDeductions);
        Assert.Equal(38500m, saved.NetSalary);

        saved.CustomFieldsJson = """[{"name":"Overtime","type":"Earning","amount":2500}]""";
        var updated = await service.UpdatePayrollAsync(saved.Id, saved);
        Assert.True(updated.Success);
        Assert.Single(updated.Data!.CustomFields);
        Assert.Equal(38500m, updated.Data.NetSalary); // 30000+5000+2000+2500 - 1000
    }

    [Fact]
    public async Task LeaveRequest_DeductsApprovedClAndPlDays_InCreateViewBag_AndPreventsOverdraw()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.bal@test.local", DomainStatusNames.RoleHR);
        var empUser = TestDbFactory.CreateUser("emp.bal@test.local", DomainStatusNames.RoleEmployee);
        db.Users.AddRange(hr, empUser);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "BAL01",
            FirstName = "Nitin",
            LastName = "Garg",
            Email = "emp.bal@test.local",
            Department = "IT",
            Designation = "Developer",
            JoiningDate = new DateTime(2025, 1, 1),
            HrUserId = hr.Id
        };
        var cl = new LeaveType { Name = "CL", TotalDays = 2, HrUserId = hr.Id };
        var pl = new LeaveType { Name = "PL", TotalDays = 4, HrUserId = hr.Id };
        db.Employees.Add(emp);
        db.LeaveTypes.AddRange(cl, pl);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var leaveService = new LeaveRequestService(uow, new SystemSettingRepository(db));

        // 1 day CL (Pending -> then Approved by HR)
        var clReq = await leaveService.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = cl.Id,
            FromDate = new DateTime(2026, 12, 2),
            ToDate = new DateTime(2026, 12, 2),
            Reason = "Urgent work"
        });
        Assert.True(clReq.Success);

        // 2 days PL (Pending -> then Approved by HR)
        var plReq = await leaveService.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = pl.Id,
            FromDate = new DateTime(2026, 12, 10),
            ToDate = new DateTime(2026, 12, 11),
            Reason = "Family trip"
        });
        Assert.True(plReq.Success);

        // 1 day CL Rejected (must NOT be deducted)
        var rejectedCl = await leaveService.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = cl.Id,
            FromDate = new DateTime(2026, 12, 15),
            ToDate = new DateTime(2026, 12, 15),
            Reason = "Extra day"
        });
        Assert.True(rejectedCl.Success);

        // Before HR approval, approved map has no deductions
        var controller = new HRAttendanceMVC.Controllers.LeaveRequestController(
            leaveService,
            new EmployeeService(uow),
            new LeaveTypeService(uow),
            new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow)),
            db);

        var empPrincipal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, empUser.Id.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, empUser.Email),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleEmployee)
        }, "CookieAuth"));
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = empPrincipal }
        };

        var beforeView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Create());
        var beforeMap = Assert.IsType<Dictionary<int, Dictionary<int, int>>>(beforeView.ViewData["ApprovedLeaveDays"]);
        Assert.False(beforeMap.ContainsKey(emp.Id));

        // HR approves 1 CL and 2 PL, rejects the other CL
        Assert.True((await leaveService.UpdateStatusAsync(clReq.Data!.Id, DomainStatusNames.LeaveApproved)).Success);
        Assert.True((await leaveService.UpdateStatusAsync(plReq.Data!.Id, DomainStatusNames.LeaveApproved)).Success);
        Assert.True((await leaveService.UpdateStatusAsync(rejectedCl.Data!.Id, DomainStatusNames.LeaveRejected)).Success);

        var afterView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Create());
        var afterMap = Assert.IsType<Dictionary<int, Dictionary<int, int>>>(afterView.ViewData["ApprovedLeaveDays"]);
        Assert.Equal(1, afterMap[emp.Id][cl.Id]); // CL remaining = 2 - 1 = 1
        Assert.Equal(2, afterMap[emp.Id][pl.Id]); // PL remaining = 4 - 2 = 2

        // Requesting 2 CL days when only 1 remains must fail
        var overdraw = await leaveService.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = cl.Id,
            FromDate = new DateTime(2026, 12, 20),
            ToDate = new DateTime(2026, 12, 21),
            Reason = "Too many"
        });
        Assert.False(overdraw.Success);
        Assert.Contains("Remaining: 1", overdraw.Message);

        // Requesting remaining 1 CL day succeeds
        var withinBalance = await leaveService.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = emp.Id,
            LeaveTypeId = cl.Id,
            FromDate = new DateTime(2026, 12, 22),
            ToDate = new DateTime(2026, 12, 22),
            Reason = "Valid 1 day"
        });
        Assert.True(withinBalance.Success);
    }

    [Fact]
    public async Task LeaveRequestController_Index_FiltersByStatus_AndSetsSelectedStatus()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.filter@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "LF01",
            FirstName = "Karan",
            LastName = "Mehta",
            Email = "karan.filter@test.local",
            Department = "IT",
            Designation = "Engineer",
            JoiningDate = new DateTime(2026, 1, 1),
            HrUserId = hr.Id
        };
        var lt = new LeaveType { Name = "Casual Leave", TotalDays = 12, HrUserId = hr.Id };
        db.Employees.Add(emp);
        db.LeaveTypes.Add(lt);
        await db.SaveChangesAsync();

        db.LeaveRequests.AddRange(
            new LeaveRequest { EmployeeId = emp.Id, LeaveTypeId = lt.Id, FromDate = new DateTime(2026, 12, 1), ToDate = new DateTime(2026, 12, 1), Status = DomainStatusNames.LeaveApproved, Reason = "App" },
            new LeaveRequest { EmployeeId = emp.Id, LeaveTypeId = lt.Id, FromDate = new DateTime(2026, 12, 2), ToDate = new DateTime(2026, 12, 2), Status = DomainStatusNames.LeaveRejected, Reason = "Rej" },
            new LeaveRequest { EmployeeId = emp.Id, LeaveTypeId = lt.Id, FromDate = new DateTime(2026, 12, 3), ToDate = new DateTime(2026, 12, 3), Status = DomainStatusNames.LeavePending, Reason = "Pen" }
        );
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var controller = new HRAttendanceMVC.Controllers.LeaveRequestController(
            new LeaveRequestService(uow),
            new EmployeeService(uow),
            new LeaveTypeService(uow),
            new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow)),
            db);

        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
                {
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, hr.Id.ToString()),
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, hr.Email),
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleHR)
                }, "CookieAuth"))
            }
        };

        var allView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index(null));
        Assert.Equal("All", allView.ViewData["SelectedStatus"]);
        Assert.Equal(3, Assert.IsAssignableFrom<IEnumerable<LeaveRequest>>(allView.Model).Count());

        var approvedView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index("Approved"));
        Assert.Equal("Approved", approvedView.ViewData["SelectedStatus"]);
        var approvedList = Assert.IsAssignableFrom<IEnumerable<LeaveRequest>>(approvedView.Model).ToList();
        Assert.Single(approvedList);
        Assert.Equal(DomainStatusNames.LeaveApproved, approvedList[0].Status);

        var rejectedView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index("Rejected"));
        Assert.Equal("Rejected", rejectedView.ViewData["SelectedStatus"]);
        var rejectedList = Assert.IsAssignableFrom<IEnumerable<LeaveRequest>>(rejectedView.Model).ToList();
        Assert.Single(rejectedList);
        Assert.Equal(DomainStatusNames.LeaveRejected, rejectedList[0].Status);

        var pendingView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index("pending"));
        Assert.Equal("Pending", pendingView.ViewData["SelectedStatus"]);
        var pendingList = Assert.IsAssignableFrom<IEnumerable<LeaveRequest>>(pendingView.Model).ToList();
        Assert.Single(pendingList);
        Assert.Equal(DomainStatusNames.LeavePending, pendingList[0].Status);
    }

    [Fact]
    public async Task LeaveTypeService_AllowsSamePolicyNameAcrossCategories_AndRejectsDuplicateInSameCategory()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.cat@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var service = new LeaveTypeService(new UnitOfWork(db));

        var perm = await service.CreateLeaveTypeAsync(new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryPermanent,
            Name = "Casual Leave",
            TotalDays = 12,
            HrUserId = hr.Id
        });
        var contract = await service.CreateLeaveTypeAsync(new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryContractual,
            Name = "Casual Leave",
            TotalDays = 6,
            HrUserId = hr.Id
        });
        var training = await service.CreateLeaveTypeAsync(new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryUnderTraining,
            Name = "Casual Leave",
            TotalDays = 3,
            HrUserId = hr.Id
        });

        Assert.True(perm.Success);
        Assert.True(contract.Success);
        Assert.True(training.Success);

        var duplicateSameCategory = await service.CreateLeaveTypeAsync(new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryContractual,
            Name = "Casual Leave",
            TotalDays = 8,
            HrUserId = hr.Id
        });
        Assert.False(duplicateSameCategory.Success);

        var invalidCategory = await service.CreateLeaveTypeAsync(new LeaveType
        {
            EmployeeCategory = "Invalid Category",
            Name = "Sick Leave",
            TotalDays = 5,
            HrUserId = hr.Id
        });
        Assert.False(invalidCategory.Success);
    }

    [Fact]
    public async Task LeaveTypeController_IndexFiltersByCategory_AndCreatePreselectsCategory()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.cat@test.local", DomainStatusNames.RoleAdmin);
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        db.LeaveTypes.AddRange(
            new LeaveType { EmployeeCategory = DomainStatusNames.EmployeeCategoryPermanent, Name = "CL", TotalDays = 12, HrUserId = admin.Id },
            new LeaveType { EmployeeCategory = DomainStatusNames.EmployeeCategoryContractual, Name = "CL", TotalDays = 6, HrUserId = admin.Id },
            new LeaveType { EmployeeCategory = DomainStatusNames.EmployeeCategoryUnderTraining, Name = "CL", TotalDays = 2, HrUserId = admin.Id }
        );
        await db.SaveChangesAsync();

        var controller = new HRAttendanceMVC.Controllers.LeaveTypeController(new LeaveTypeService(new UnitOfWork(db)));
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
                {
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleAdmin)
                }, "CookieAuth"))
            }
        };

        var allResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index(null));
        Assert.Equal("All", allResult.ViewData["SelectedCategory"]);
        Assert.Equal(3, Assert.IsAssignableFrom<IEnumerable<LeaveType>>(allResult.Model).Count());

        var contractResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index(DomainStatusNames.EmployeeCategoryContractual));
        Assert.Equal(DomainStatusNames.EmployeeCategoryContractual, contractResult.ViewData["SelectedCategory"]);
        var contractItems = Assert.IsAssignableFrom<IEnumerable<LeaveType>>(contractResult.Model).ToList();
        Assert.Single(contractItems);
        Assert.Equal(6, contractItems[0].TotalDays);

        var createDefault = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(controller.Create((string?)null));
        Assert.Equal(string.Empty, Assert.IsType<LeaveType>(createDefault.Model).EmployeeCategory);

        var createPreselected = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(controller.Create(DomainStatusNames.EmployeeCategoryUnderTraining));
        Assert.Equal(DomainStatusNames.EmployeeCategoryUnderTraining, Assert.IsType<LeaveType>(createPreselected.Model).EmployeeCategory);
    }

    [Fact]
    public async Task LeaveRequestService_RejectsMismatchedEmployeeCategoryPolicy()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.catreq@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var contractualEmp = new Employee
        {
            EmployeeCode = "CON01",
            FirstName = "Ritu",
            LastName = "Singh",
            Email = "ritu@test.local",
            Department = "IT",
            Designation = "Developer",
            EmployeeCategory = DomainStatusNames.EmployeeCategoryContractual,
            JoiningDate = new DateTime(2026, 1, 1),
            HrUserId = hr.Id
        };
        var permPolicy = new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryPermanent,
            Name = "Earned Leave",
            TotalDays = 15,
            HrUserId = hr.Id
        };
        var contractPolicy = new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryContractual,
            Name = "Casual Leave",
            TotalDays = 6,
            HrUserId = hr.Id
        };
        db.Employees.Add(contractualEmp);
        db.LeaveTypes.AddRange(permPolicy, contractPolicy);
        await db.SaveChangesAsync();

        var service = new LeaveRequestService(new UnitOfWork(db));

        var mismatch = await service.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = contractualEmp.Id,
            LeaveTypeId = permPolicy.Id,
            FromDate = new DateTime(2026, 12, 20),
            ToDate = new DateTime(2026, 12, 20),
            Reason = "Personal"
        });
        Assert.False(mismatch.Success);
        Assert.Contains(DomainStatusNames.EmployeeCategoryContractual, mismatch.Message);

        var matched = await service.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = contractualEmp.Id,
            LeaveTypeId = contractPolicy.Id,
            FromDate = new DateTime(2026, 12, 20),
            ToDate = new DateTime(2026, 12, 20),
            Reason = "Personal"
        });
        Assert.True(matched.Success);
    }

    [Fact]
    public async Task MyPayslipController_Index_ReturnsOnlyCurrentEmployeePayslips_AndFiltersByYear()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.slip@test.local", DomainStatusNames.RoleHR);
        var empUser1 = TestDbFactory.CreateUser("emp1.slip@test.local", DomainStatusNames.RoleEmployee);
        db.Users.AddRange(hr, empUser1);
        await db.SaveChangesAsync();

        var emp1 = new Employee { EmployeeCode = "S01", FirstName = "Asha", LastName = "Rao", Email = "emp1.slip@test.local", Department = "IT", Designation = "Dev", JoiningDate = new DateTime(2024, 1, 1), HrUserId = hr.Id };
        var emp2 = new Employee { EmployeeCode = "S02", FirstName = "Vikram", LastName = "Jain", Email = "emp2.slip@test.local", Department = "HR", Designation = "Exec", JoiningDate = new DateTime(2024, 1, 1), HrUserId = hr.Id };
        db.Employees.AddRange(emp1, emp2);
        await db.SaveChangesAsync();

        db.Payrolls.AddRange(
            new Payroll { EmployeeId = emp1.Id, HrUserId = hr.Id, Month = 11, Year = 2026, BasicSalary = 40000m, Status = DomainStatusNames.PayrollPaid },
            new Payroll { EmployeeId = emp1.Id, HrUserId = hr.Id, Month = 12, Year = 2025, BasicSalary = 38000m, Status = DomainStatusNames.PayrollPaid },
            new Payroll { EmployeeId = emp2.Id, HrUserId = hr.Id, Month = 11, Year = 2026, BasicSalary = 50000m, Status = DomainStatusNames.PayrollPaid }
        );
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var controller = new HRAttendanceMVC.Controllers.MyPayslipController(new PayrollService(uow), new EmployeeService(uow));
        var empHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, empUser1.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, empUser1.Email),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleEmployee)
            }, "CookieAuth"))
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = empHttp };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(empHttp, new NoOpTempDataProvider());

        var allView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index(null));
        var allList = Assert.IsAssignableFrom<IEnumerable<Payroll>>(allView.Model).ToList();
        Assert.Equal(2, allList.Count);
        Assert.All(allList, p => Assert.Equal(emp1.Id, p.EmployeeId));

        var filteredView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index(2026));
        var filteredList = Assert.IsAssignableFrom<IEnumerable<Payroll>>(filteredView.Model).ToList();
        Assert.Single(filteredList);
        Assert.Equal(2026, filteredList[0].Year);
        Assert.Equal(11, filteredList[0].Month);
    }

    [Fact]
    public async Task MyPayslipController_Details_EnforcesOwnership_AndHandlesDownloadAndPrint()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.own@test.local", DomainStatusNames.RoleHR);
        var empUser1 = TestDbFactory.CreateUser("emp1.own@test.local", DomainStatusNames.RoleEmployee);
        db.Users.AddRange(hr, empUser1);
        await db.SaveChangesAsync();

        var emp1 = new Employee { EmployeeCode = "O01", FirstName = "Neha", LastName = "Kapoor", Email = "emp1.own@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hr.Id };
        var emp2 = new Employee { EmployeeCode = "O02", FirstName = "Rahul", LastName = "Sen", Email = "emp2.own@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hr.Id };
        db.Employees.AddRange(emp1, emp2);
        await db.SaveChangesAsync();

        var ownSlip = new Payroll { EmployeeId = emp1.Id, HrUserId = hr.Id, Month = 12, Year = 2026, BasicSalary = 45000m, Status = DomainStatusNames.PayrollPending };
        var otherSlip = new Payroll { EmployeeId = emp2.Id, HrUserId = hr.Id, Month = 12, Year = 2026, BasicSalary = 55000m, Status = DomainStatusNames.PayrollPaid };
        db.Payrolls.AddRange(ownSlip, otherSlip);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var controller = new HRAttendanceMVC.Controllers.MyPayslipController(new PayrollService(uow), new EmployeeService(uow));
        var empHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, empUser1.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, empUser1.Email),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleEmployee)
            }, "CookieAuth"))
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = empHttp };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(empHttp, new NoOpTempDataProvider());

        // Cannot access another employee's payslip (IDOR check)
        var forbiddenResult = await controller.Details(otherSlip.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(forbiddenResult);

        // Pending payslip disables AutoDownload and AutoPrint
        var pendingDownload = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Details(ownSlip.Id, download: true));
        Assert.Equal(false, pendingDownload.ViewData["AutoDownload"]);
        Assert.Equal(false, pendingDownload.ViewData["AutoPrint"]);
        Assert.Equal(true, pendingDownload.ViewData["IsEmployeeSelfService"]);

        var pendingPrint = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Details(ownSlip.Id, print: true));
        Assert.Equal(false, pendingPrint.ViewData["AutoPrint"]);

        // Paid payslip allows AutoDownload and AutoPrint
        ownSlip.Status = DomainStatusNames.PayrollPaid;
        await db.SaveChangesAsync();

        var paidDownload = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Details(ownSlip.Id, download: true));
        Assert.Equal(true, paidDownload.ViewData["AutoDownload"]);
        Assert.Equal(false, paidDownload.ViewData["AutoPrint"]);

        var paidPrint = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Details(ownSlip.Id, print: true));
        Assert.Equal(false, paidPrint.ViewData["AutoDownload"]);
        Assert.Equal(true, paidPrint.ViewData["AutoPrint"]);
    }

    [Fact]
    public async Task DashboardService_GetEmployeeDashboardSummary_PopulatesRecentPayrolls()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.dashpay@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp1 = new Employee { EmployeeCode = "DP1", FirstName = "Kriti", LastName = "Malik", Email = "kriti@test.local", Department = "Finance", Designation = "Analyst", JoiningDate = new DateTime(2025, 1, 1), HrUserId = hr.Id };
        var emp2 = new Employee { EmployeeCode = "DP2", FirstName = "Other", LastName = "User", Email = "other.dp@test.local", Department = "Finance", Designation = "Analyst", JoiningDate = new DateTime(2025, 1, 1), HrUserId = hr.Id };
        db.Employees.AddRange(emp1, emp2);
        await db.SaveChangesAsync();

        db.Payrolls.AddRange(
            new Payroll { EmployeeId = emp1.Id, HrUserId = hr.Id, Month = 10, Year = 2026, BasicSalary = 30000m, Status = DomainStatusNames.PayrollPaid },
            new Payroll { EmployeeId = emp1.Id, HrUserId = hr.Id, Month = 11, Year = 2026, BasicSalary = 32000m, Status = DomainStatusNames.PayrollPaid },
            new Payroll { EmployeeId = emp2.Id, HrUserId = hr.Id, Month = 11, Year = 2026, BasicSalary = 60000m, Status = DomainStatusNames.PayrollPaid }
        );
        await db.SaveChangesAsync();

        var dashService = new DashboardService(new UnitOfWork(db), new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 5, 0, 0, TimeSpan.Zero)));
        var dto = await dashService.GetEmployeeDashboardSummaryAsync("kriti@test.local");

        Assert.True(dto.IsFound);
        Assert.Equal(2, dto.RecentPayrolls.Count);
        Assert.Equal(11, dto.RecentPayrolls[0].Month);
        Assert.Equal(10, dto.RecentPayrolls[1].Month);
        Assert.All(dto.RecentPayrolls, p => Assert.Equal(emp1.Id, p.EmployeeId));
    }

    [Fact]
    public async Task ProbationalEmployee_SupportsSeparatePolicies_MonthlyAccrual_AndDynamicBalanceIncreaseDecrease()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.prob@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var probEmp = new Employee
        {
            EmployeeCode = "PRB01",
            FirstName = "Ananya",
            LastName = "Sen",
            Email = "ananya.prob@test.local",
            Department = "IT",
            Designation = "Associate",
            EmployeeCategory = DomainStatusNames.EmployeeCategoryProbational,
            JoiningDate = new DateTime(2026, 1, 1),
            HrUserId = hr.Id
        };
        var probCl = new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryProbational,
            Name = "Casual Leave",
            Code = "CL",
            TotalDays = 6,
            MonthlyAccrualDays = 0.50m,
            AccrualFrequency = DomainStatusNames.AccrualFrequencyMonthly,
            AccrualStart = DomainStatusNames.AccrualStartFromJoiningDate,
            AutoAccrual = true,
            AdjustOnLeaveTaken = true,
            CarryForward = false,
            IsActive = true,
            HrUserId = hr.Id
        };
        var permCl = new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryPermanent,
            Name = "Casual Leave",
            Code = "CL",
            TotalDays = 12,
            MonthlyAccrualDays = 1.00m,
            HrUserId = hr.Id
        };
        db.Employees.Add(probEmp);
        db.LeaveTypes.AddRange(probCl, permCl);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 5, 0, 0, TimeSpan.Zero));
        var balanceService = new LeaveBalanceService(uow, time);
        var leaveService = new LeaveRequestService(uow, new SystemSettingRepository(db), time, balanceService);

        // 1. Run monthly accrual up to June (6 months * 0.50 = 3.00 days)
        int credited = await balanceService.EnsureMonthlyAccrualAsync(hr.Id, probEmp.Id);
        Assert.Equal(6, credited);

        // Idempotent second call credits 0
        int creditedAgain = await balanceService.EnsureMonthlyAccrualAsync(hr.Id, probEmp.Id);
        Assert.Equal(0, creditedAgain);

        var summary = await balanceService.GetEmployeeLeaveSummaryAsync(probEmp.Id, 2026);
        Assert.NotNull(summary);
        Assert.Single(summary!.Balances);
        Assert.Equal(3.00m, summary.Balances[0].AccruedDays);
        Assert.Equal(3.00m, summary.Balances[0].AvailableDays);

        // 2. Reject mismatched permanent policy for probational employee
        var mismatch = await leaveService.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = probEmp.Id,
            LeaveTypeId = permCl.Id,
            FromDate = new DateTime(2026, 6, 18),
            ToDate = new DateTime(2026, 6, 18)
        });
        Assert.False(mismatch.Success);
        Assert.Contains(DomainStatusNames.EmployeeCategoryProbational, mismatch.Message);

        // 3. Overdrawing beyond 3.00 accrued days fails
        var overdraw = await leaveService.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = probEmp.Id,
            LeaveTypeId = probCl.Id,
            FromDate = new DateTime(2026, 6, 20),
            ToDate = new DateTime(2026, 6, 23) // 4 days > 3.00 accrued
        });
        Assert.False(overdraw.Success);
        Assert.Contains("Remaining: 3", overdraw.Message);

        // 4. Create 2-day leave request and approve -> balance decreases from 3.00 to 1.00
        var validReq = await leaveService.CreateLeaveRequestAsync(new LeaveRequest
        {
            EmployeeId = probEmp.Id,
            LeaveTypeId = probCl.Id,
            FromDate = new DateTime(2026, 6, 20),
            ToDate = new DateTime(2026, 6, 21),
            Reason = "Family visit"
        });
        Assert.True(validReq.Success);

        var approveRes = await leaveService.UpdateStatusAsync(validReq.Data!.Id, DomainStatusNames.LeaveApproved);
        Assert.True(approveRes.Success);

        var afterApprove = await balanceService.GetEmployeeLeaveSummaryAsync(probEmp.Id, 2026);
        Assert.Equal(2.00m, afterApprove!.Balances[0].UsedDays);
        Assert.Equal(1.00m, afterApprove.Balances[0].AvailableDays);

        // 5. Advance clock to July -> monthly accrual adds +0.50 -> available becomes 1.50
        time.Advance(TimeSpan.FromDays(17)); // July 2, 2026
        int julyCredited = await balanceService.EnsureMonthlyAccrualAsync(hr.Id, probEmp.Id);
        Assert.Equal(1, julyCredited);

        var afterJuly = await balanceService.GetEmployeeLeaveSummaryAsync(probEmp.Id, 2026);
        Assert.Equal(3.50m, afterJuly!.Balances[0].AccruedDays);
        Assert.Equal(1.50m, afterJuly.Balances[0].AvailableDays);

        // 6. Reverse approved leave (Reject) -> balance restores (+2.00) to 3.50
        var reverseRes = await leaveService.UpdateStatusAsync(validReq.Data.Id, DomainStatusNames.LeaveRejected);
        Assert.True(reverseRes.Success);

        var afterReverse = await balanceService.GetEmployeeLeaveSummaryAsync(probEmp.Id, 2026);
        Assert.Equal(0.00m, afterReverse!.Balances[0].UsedDays);
        Assert.Equal(3.50m, afterReverse.Balances[0].AvailableDays);

        // 7. Manual HR increase and decrease
        var inc = await balanceService.AdjustBalanceManuallyAsync(probEmp.Id, probCl.Id, 1.50m, "Comp off", "HR Admin", 2026);
        Assert.True(inc.Success);
        Assert.Equal(5.00m, inc.Data!.RemainingDays);

        var dec = await balanceService.AdjustBalanceManuallyAsync(probEmp.Id, probCl.Id, -0.50m, "Correction", "HR Admin", 2026);
        Assert.True(dec.Success);
        Assert.Equal(4.50m, dec.Data!.RemainingDays);

        var ledger = await balanceService.GetTransactionsAsync(null, probEmp.Id, 2026, 50);
        Assert.Contains(ledger, t => t.TransactionType == DomainStatusNames.LeaveTxMonthlyAccrual && t.DaysDelta == 0.50m);
        Assert.Contains(ledger, t => t.TransactionType == DomainStatusNames.LeaveTxLeaveApproved && t.DaysDelta == -2.00m);
        Assert.Contains(ledger, t => t.TransactionType == DomainStatusNames.LeaveTxLeaveReversed && t.DaysDelta == 2.00m);
        Assert.Contains(ledger, t => t.TransactionType == DomainStatusNames.LeaveTxManualIncrease && t.DaysDelta == 1.50m);
        Assert.Contains(ledger, t => t.TransactionType == DomainStatusNames.LeaveTxManualDecrease && t.DaysDelta == -0.50m);
    }

    [Fact]
    public async Task LeaveTypeController_SavePolicySettingsAndToggleStatus_WorkForProbational()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.prob@test.local", DomainStatusNames.RoleAdmin);
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        var policy = new LeaveType
        {
            EmployeeCategory = DomainStatusNames.EmployeeCategoryProbational,
            Name = "Sick Leave",
            TotalDays = 6,
            MonthlyAccrualDays = 0m,
            AutoAccrual = false,
            CarryForward = false,
            IsActive = true,
            HrUserId = admin.Id
        };
        db.LeaveTypes.Add(policy);
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var controller = new HRAttendanceMVC.Controllers.LeaveTypeController(new LeaveTypeService(uow), new EmployeeService(uow));
        var adminHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleAdmin)
            }, "CookieAuth"))
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = adminHttp };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(adminHttp, new NoOpTempDataProvider());

        await controller.SavePolicySettings(
            DomainStatusNames.EmployeeCategoryProbational,
            DomainStatusNames.AccrualFrequencyMonthly,
            DomainStatusNames.AccrualStartFromJoiningDate,
            autoAccrual: true,
            adjustOnLeaveTaken: true,
            carryForward: true,
            returnCategory: DomainStatusNames.EmployeeCategoryProbational);

        var updatedPolicy = await db.LeaveTypes.FindAsync(policy.Id);
        Assert.NotNull(updatedPolicy);
        Assert.True(updatedPolicy!.AutoAccrual);
        Assert.True(updatedPolicy.CarryForward);
        Assert.Equal(0.50m, updatedPolicy.MonthlyAccrualDays);

        await controller.ToggleStatus(policy.Id, DomainStatusNames.EmployeeCategoryProbational);
        var toggled = await db.LeaveTypes.FindAsync(policy.Id);
        Assert.False(toggled!.IsActive);

        // Editing with empty/null Code must succeed cleanly
        var editResult = await controller.Edit(policy.Id, new LeaveType
        {
            Id = policy.Id,
            EmployeeCategory = DomainStatusNames.EmployeeCategoryProbational,
            Name = "Sick Leave",
            Code = null,
            TotalDays = 6,
            MonthlyAccrualDays = 0.50m,
            AutoAccrual = true,
            AdjustOnLeaveTaken = true,
            CarryForward = true,
            IsActive = true
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(editResult);
        var editedPolicy = await db.LeaveTypes.FindAsync(policy.Id);
        Assert.Equal("SL", editedPolicy!.EffectiveCode);
    }

    private sealed class NoOpTempDataProvider : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(Microsoft.AspNetCore.Http.HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(Microsoft.AspNetCore.Http.HttpContext context, IDictionary<string, object> values) { }
    }
}
