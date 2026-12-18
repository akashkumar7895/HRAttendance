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

        // Same biometric serial number in two separate HR tenants (EmployeeCode differs)
        var emp1 = new Employee
        {
            EmployeeCode = "EMP-T1",
            EmployeeSerialNumber = "101",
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
            EmployeeCode = "EMP-T2",
            EmployeeSerialNumber = "101",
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

        // Biometric punch must NOT match EmployeeCode when EmployeeSerialNumber and Name do not match
        var codeMismatch = await service.RecordBiometricPunchAsync("EMP-T2", punchTime, "in", "DEV-T2", hrUserId: hr2.Id);
        Assert.False(codeMismatch.Success);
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

    [Fact]
    public async Task EmployeeService_PersistsAndEnforcesUniqueSerialNumberPerTenant()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr.ser1@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr.ser2@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        var service = new EmployeeService(new UnitOfWork(db));

        var created1 = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "E-1001",
            EmployeeSerialNumber = " SR-007 ",
            FirstName = "Rohan",
            LastName = "Verma",
            Email = "rohan@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        });
        Assert.True(created1.Success);
        Assert.Equal("SR-007", created1.Data!.EmployeeSerialNumber);

        // Duplicate serial in same tenant should fail
        var dupSameTenant = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "E-1002",
            EmployeeSerialNumber = "sr-007",
            FirstName = "Sohan",
            LastName = "Verma",
            Email = "sohan@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        });
        Assert.False(dupSameTenant.Success);

        // Same serial in different tenant should succeed
        var otherTenant = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "E-1003",
            EmployeeSerialNumber = "SR-007",
            FirstName = "Aman",
            LastName = "Kumar",
            Email = "aman@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = DateTime.Today,
            HrUserId = hr2.Id
        });
        Assert.True(otherTenant.Success);

        // Update can modify EmployeeSerialNumber
        created1.Data.EmployeeSerialNumber = "SR-008";
        var updated = await service.UpdateEmployeeAsync(created1.Data.Id, created1.Data);
        Assert.True(updated.Success);
        Assert.Equal("SR-008", updated.Data!.EmployeeSerialNumber);
    }

    [Fact]
    public async Task RecordBiometricPunch_MatchesBySerialNumberAndName_IgnoresEmployeeCode_AndLeavesPortalCodeUntouched()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.bioname@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "EMP-777",
            EmployeeSerialNumber = "0042",
            FirstName = "Priya",
            LastName = "Nair",
            Email = "priya@test.local",
            Department = "HR",
            Designation = "Manager",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id,
            IsActive = true
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        var service = new AttendanceService(new UnitOfWork(db));
        var t = new DateTime(2026, 9, 1, 9, 30, 0);

        // 1. EmployeeCode must NOT match biometric punches
        var byEmpCode = await service.RecordBiometricPunchAsync("EMP-777", t, "in", "DEV-1", hr.Id);
        Assert.False(byEmpCode.Success);

        // 2. Leading-zero-stripped SerialNumber matches
        var bySerial = await service.RecordBiometricPunchAsync("42", t, "in", "DEV-1", hr.Id);
        Assert.True(bySerial.Success);
        Assert.Equal(emp.Id, bySerial.Data!.EmployeeId);

        // 3. Employee Name matches biometric punch
        var byName = await service.RecordBiometricPunchAsync("", t.AddHours(9), "out", "DEV-1", hr.Id, employeeName: "Priya Nair");
        Assert.True(byName.Success);
        Assert.Equal(emp.Id, byName.Data!.EmployeeId);
        Assert.Equal(new TimeSpan(18, 30, 0), byName.Data.CheckOut);

        // 4. Mismatched Employee Name with matching SerialNumber must NOT assign punch to wrong employee
        var anju = new Employee
        {
            EmployeeCode = "EMP-ANJU-1",
            EmployeeSerialNumber = "00000002",
            FirstName = "Anju",
            LastName = "Monga",
            Email = "anju.t@test.local",
            Department = "Sales",
            Designation = "Exec",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id,
            IsActive = true
        };
        db.Employees.Add(anju);
        await db.SaveChangesAsync();

        var wrongPersonPunch = await service.RecordBiometricPunchAsync("00000002", t, "in", "DEV-1", hr.Id, employeeName: "Saroj");
        Assert.False(wrongPersonPunch.Success);
        Assert.False(db.Attendances.Any(a => a.EmployeeId == anju.Id));
    }

    [Fact]
    public async Task AttendanceController_ExportCsv_FiltersByDateRangeAndTenantScope()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr1.attcsv@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr2.attcsv@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        var emp1 = new Employee { EmployeeCode = "AC1", FirstName = "Riya", LastName = "Sen", Email = "riya@test.local", Department = "HR", Designation = "Exec", JoiningDate = DateTime.Today, HrUserId = hr1.Id };
        var emp2 = new Employee { EmployeeCode = "AC2", FirstName = "Secret", LastName = "Other", Email = "secret@test.local", Department = "HR", Designation = "Exec", JoiningDate = DateTime.Today, HrUserId = hr2.Id };
        db.Employees.AddRange(emp1, emp2);
        await db.SaveChangesAsync();

        db.Attendances.AddRange(
            new Attendance { EmployeeId = emp1.Id, AttendanceDate = new DateTime(2026, 11, 15), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0), CheckOut = new TimeSpan(18, 0, 0), TotalBreakSeconds = 1800, Remarks = "InRange" },
            new Attendance { EmployeeId = emp1.Id, AttendanceDate = new DateTime(2026, 10, 15), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0), Remarks = "OutOfRange" },
            new Attendance { EmployeeId = emp2.Id, AttendanceDate = new DateTime(2026, 11, 15), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0), Remarks = "OtherTenant" }
        );
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var controller = new HRAttendanceMVC.Controllers.AttendanceController(
            new AttendanceService(uow),
            new EmployeeService(uow),
            db);

        var hrPrincipal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, hr1.Id.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, hr1.Email),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleHR)
        }, "CookieAuth"));
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = hrPrincipal }
        };

        var result = await controller.ExportCsv(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), null, null);
        var file = Assert.IsType<Microsoft.AspNetCore.Mvc.FileContentResult>(result);
        Assert.Equal("text/csv; charset=utf-8", file.ContentType);

        var text = System.Text.Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("Total Work", text);
        Assert.Contains("08h 00m 00s", text);
        Assert.Contains("Riya Sen", text);
        Assert.Contains(" 15-11-2026", text);
        Assert.Contains("InRange", text);
        Assert.DoesNotContain("OutOfRange", text);
        Assert.DoesNotContain("OtherTenant", text);
    }

    [Fact]
    public async Task AttendanceController_Pre2022Dates_AreRestrictedInIndexAndExportCsv()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.min2022@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "MIN22",
            FirstName = "Aarav",
            LastName = "Verma",
            Email = "aarav@test.local",
            Department = "IT",
            Designation = "Eng",
            JoiningDate = new DateTime(2021, 1, 1),
            HrUserId = hr.Id
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        db.Attendances.AddRange(
            new Attendance { EmployeeId = emp.Id, AttendanceDate = new DateTime(2021, 12, 31), Status = DomainStatusNames.AttendancePresent, Remarks = "Pre2022" },
            new Attendance { EmployeeId = emp.Id, AttendanceDate = new DateTime(2022, 1, 1), Status = DomainStatusNames.AttendancePresent, Remarks = "FormationDay" }
        );
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var controller = new HRAttendanceMVC.Controllers.AttendanceController(
            new AttendanceService(uow),
            new EmployeeService(uow),
            db);

        var hrPrincipal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, hr.Id.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, hr.Email),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleHR)
        }, "CookieAuth"));
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = hrPrincipal };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = httpContext };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(
            httpContext,
            new StubTempDataProvider());

        // Pre-2022 exact date in Index must not return records
        var indexPreDate = await controller.Index(new DateTime(2021, 12, 31), null, null, null, null);
        var preDateView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(indexPreDate);
        var preDateModel = Assert.IsAssignableFrom<IEnumerable<Attendance>>(preDateView.Model);
        Assert.Empty(preDateModel);
        Assert.Equal("Attendance records before 01-01-2022 cannot be accessed.", controller.TempData["Error"]);

        // Pre-2022 year in Index must not return records
        controller.TempData.Clear();
        var indexPreYear = await controller.Index(null, 12, 2021, null, null);
        var preYearView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(indexPreYear);
        var preYearModel = Assert.IsAssignableFrom<IEnumerable<Attendance>>(preYearView.Model);
        Assert.Empty(preYearModel);
        Assert.Equal("Attendance records before 01-01-2022 cannot be accessed.", controller.TempData["Error"]);

        // Pre-2022 fromDate in ExportCsv must redirect with error and block download
        controller.TempData.Clear();
        var exportPre = await controller.ExportCsv(new DateTime(2021, 12, 31), new DateTime(2022, 1, 5), null, null);
        var redirect = Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(exportPre);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("Attendance records before 01-01-2022 cannot be accessed.", controller.TempData["Error"]);

        // 01-01-2022 in ExportCsv must succeed and only include >= 2022-01-01
        var exportValid = await controller.ExportCsv(new DateTime(2022, 1, 1), new DateTime(2022, 1, 5), null, null);
        var file = Assert.IsType<Microsoft.AspNetCore.Mvc.FileContentResult>(exportValid);
        var csv = System.Text.Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("FormationDay", csv);
        Assert.DoesNotContain("Pre2022", csv);
    }

    private sealed class StubTempDataProvider : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(Microsoft.AspNetCore.Http.HttpContext context)
            => new Dictionary<string, object>();

        public void SaveTempData(Microsoft.AspNetCore.Http.HttpContext context, IDictionary<string, object> values)
        { }
    }

    [Fact]
    public async Task HrUser_CanPunchInAndOutOnDashboard_AndBothAdminAndHrSeeHistory()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.hrpunch@test.local", DomainStatusNames.RoleAdmin);
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        var hr = TestDbFactory.CreateUser("hr.punch@test.local", DomainStatusNames.RoleHR);
        hr.Name = "Akashdeep Singh";
        hr.OrganizationAdminId = admin.Id;
        hr.CreatedByUserId = admin.Id;
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 4, 0, 0, TimeSpan.Zero));
        var uow = new UnitOfWork(db);
        var empService = new EmployeeService(uow);
        var attService = new AttendanceService(uow, fakeTime);
        var dashService = new DashboardService(uow, fakeTime);

        var hrPrincipal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, hr.Id.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, hr.Name),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, hr.Email),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleHR),
            new System.Security.Claims.Claim("OrgId", admin.Id.ToString())
        }, "CookieAuth"));

        // 1. HR Dashboard loads EmployeeData for Punch Station
        var dashController = new HRAttendanceMVC.Controllers.DashboardController(dashService, empService);
        var dashHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = hrPrincipal };
        dashController.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = dashHttp };

        var dashResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await dashController.Index());
        var empData = Assert.IsType<HRAttendanceMVC.Application.DTOs.EmployeeDashboardDto>(dashController.ViewBag.EmployeeData);
        Assert.True(empData.IsFound);
        Assert.NotNull(empData.Employee);
        Assert.Equal(admin.Id, empData.Employee!.HrUserId);

        // 2. HR Punches In & Out
        var hrAttController = new HRAttendanceMVC.Controllers.AttendanceController(attService, empService, db, timeProvider: fakeTime);
        var hrAttHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = hrPrincipal };
        hrAttHttp.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
        hrAttController.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = hrAttHttp };

        var punchInRes = Assert.IsType<Microsoft.AspNetCore.Mvc.JsonResult>(await hrAttController.PunchIn("Working from Office", null));
        Assert.Contains("true", System.Text.Json.JsonSerializer.Serialize(punchInRes.Value));

        fakeTime.Advance(TimeSpan.FromHours(4));
        var punchOutRes = Assert.IsType<Microsoft.AspNetCore.Mvc.JsonResult>(await hrAttController.PunchOut("Working from Office", null));
        Assert.Contains("true", System.Text.Json.JsonSerializer.Serialize(punchOutRes.Value));

        // 3. HR sees own punching in Attendance History (mine=true and full history)
        var hrMineView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(
            await hrAttController.Index(null, 12, 2026, null, null, false, mine: true));
        var hrMineList = Assert.IsAssignableFrom<IEnumerable<Attendance>>(hrMineView.Model).ToList();
        Assert.Single(hrMineList);
        Assert.Equal(empData.Employee.Id, hrMineList[0].EmployeeId);

        // 4. Admin in same org sees HR's punching in Attendance History
        var adminPrincipal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, admin.Name),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, admin.Email),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleAdmin),
            new System.Security.Claims.Claim("OrgId", admin.Id.ToString())
        }, "CookieAuth"));
        var adminAttController = new HRAttendanceMVC.Controllers.AttendanceController(attService, empService, db, timeProvider: fakeTime);
        adminAttController.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = adminPrincipal }
        };

        var adminView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(
            await adminAttController.Index(null, 12, 2026, null, null));
        var adminList = Assert.IsAssignableFrom<IEnumerable<Attendance>>(adminView.Model).ToList();
        Assert.Contains(adminList, a => a.EmployeeId == empData.Employee.Id && a.CheckIn.HasValue && a.CheckOut.HasValue);
    }

    [Fact]
    public async Task ToggleBreak_PausesAndResumesWorkTimer_WithoutPunchingOut()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.break@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "BRK01",
            FirstName = "Rohan",
            LastName = "Kapoor",
            Email = "rohan.break@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = new DateTime(2025, 1, 1),
            HrUserId = hr.Id
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        // 04:00:00 UTC = 09:30:00 IST
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 4, 0, 0, TimeSpan.Zero));
        var uow = new UnitOfWork(db);
        var attService = new AttendanceService(uow, fakeTime);
        var dashService = new DashboardService(uow, fakeTime);

        var punchIn = await attService.PunchInAsync(emp.Id, "Working from Office", null, DomainStatusNames.SourceWebPortal);
        Assert.True(punchIn.Success);
        Assert.False(punchIn.Data!.IsOnBreak);
        Assert.Null(punchIn.Data.CheckOut);

        // Work for 2 hours, then take break at 11:30 IST
        fakeTime.Advance(TimeSpan.FromHours(2));
        var startBreak = await attService.ToggleBreakAsync(emp.Id);
        Assert.True(startBreak.Success);
        Assert.True(startBreak.Data!.IsOnBreak);
        Assert.Null(startBreak.Data.CheckOut);

        // Advance 1 hour while on break -> WorkedSeconds must stay frozen at 7200s (2h)
        fakeTime.Advance(TimeSpan.FromHours(1));
        var midBreakDash = await dashService.GetEmployeeDashboardSummaryAsync(emp.Email);
        Assert.True(midBreakDash.IsOnBreak);
        Assert.False(midBreakDash.IsPunchedOut);
        Assert.Equal(7200, midBreakDash.WorkedSeconds);
        Assert.Equal("02h 00m 00s", midBreakDash.FormattedWorkingDuration);

        // End break at 12:30 IST -> TotalBreakSeconds = 3600s, still not punched out
        var endBreak = await attService.ToggleBreakAsync(emp.Id);
        Assert.True(endBreak.Success);
        Assert.False(endBreak.Data!.IsOnBreak);
        Assert.Null(endBreak.Data.CheckOut);
        Assert.Equal(3600, endBreak.Data.TotalBreakSeconds);

        // Work 3 more hours (total 5h net work, 1h break), then Punch Out at 15:30 IST
        fakeTime.Advance(TimeSpan.FromHours(3));
        var punchOut = await attService.PunchOutAsync(emp.Id, "Working from Office", null, DomainStatusNames.SourceWebPortal);
        Assert.True(punchOut.Success);
        Assert.False(punchOut.Data!.IsOnBreak);
        Assert.NotNull(punchOut.Data.CheckOut);
        Assert.Contains("05h 00m 00s", punchOut.Message);

        var finalDash = await dashService.GetEmployeeDashboardSummaryAsync(emp.Email);
        Assert.Equal(18000, finalDash.WorkedSeconds);
        Assert.Equal("05h 00m 00s", finalDash.FormattedWorkingDuration);
    }

    [Fact]
    public async Task EmployeeController_AdminDelete_ForceDeletesEmployeeWithRelatedRecords()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.del@test.local", DomainStatusNames.RoleAdmin);
        db.Users.Add(admin);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "DEL01",
            FirstName = "Vikram",
            LastName = "Joshi",
            Email = "vikram@test.local",
            Department = "Ops",
            Designation = "Lead",
            JoiningDate = DateTime.Today,
            HrUserId = admin.Id
        };
        var leaveType = new LeaveType { Name = "Casual", HrUserId = admin.Id };
        db.Employees.Add(emp);
        db.LeaveTypes.Add(leaveType);
        await db.SaveChangesAsync();

        db.Attendances.Add(new Attendance { EmployeeId = emp.Id, AttendanceDate = DateTime.Today, Status = DomainStatusNames.AttendancePresent });
        db.LeaveRequests.Add(new LeaveRequest { EmployeeId = emp.Id, LeaveTypeId = leaveType.Id, FromDate = DateTime.Today, ToDate = DateTime.Today, Status = DomainStatusNames.LeavePending });
        db.Payrolls.Add(new Payroll { EmployeeId = emp.Id, HrUserId = admin.Id, Month = 11, Year = 2026, BasicSalary = 30000m });
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var controller = new HRAttendanceMVC.Controllers.EmployeeController(new EmployeeService(uow), auditService, new UserRepository(db));

        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, admin.Email),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleAdmin)
            }, "CookieAuth"))
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = http };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(http, new NoOpTempDataProvider());

        var result = await controller.Delete(emp.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(result);
        Assert.Null(await db.Employees.FindAsync(emp.Id));
        Assert.False(db.Attendances.Any(a => a.EmployeeId == emp.Id));
        Assert.False(db.LeaveRequests.Any(l => l.EmployeeId == emp.Id));
        Assert.False(db.Payrolls.Any(p => p.EmployeeId == emp.Id));
    }

    [Fact]
    public async Task Employee_Cannot_Edit_Or_Delete_Current_Day_Attendance_Without_HR_Permission()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr1@test.com", "HR");
        var user = TestDbFactory.CreateUser("emp1@test.com", "Employee");
        db.Users.AddRange(hr, user);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "E001",
            FirstName = "Emp",
            LastName = "One",
            Email = "emp1@test.com",
            Department = "IT",
            Designation = "Developer",
            HrUserId = hr.Id
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        // 2026-11-30 08:30:00Z == 14:00:00 IST (before 18:30 office cutoff)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 8, 30, 0, TimeSpan.Zero));
        var att = new Attendance
        {
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 11, 30),
            Status = "Present",
            CheckIn = new TimeSpan(9, 30, 0),
            Remarks = "Original"
        };
        db.Attendances.Add(att);
        await db.SaveChangesAsync();

        var controller = CreateAttendanceController(db, fakeTime, user.Id, "emp1@test.com", "Employee");

        // Edit GET is blocked without HR permission even before office end time
        var editGet = await controller.Edit(att.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(editGet);

        // Edit POST is blocked without HR permission
        var editPost = await controller.Edit(att.Id, new Attendance
        {
            Id = att.Id,
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 11, 30),
            Status = "Present",
            CheckIn = new TimeSpan(9, 30, 0),
            CheckOut = new TimeSpan(17, 45, 0),
            Remarks = "Unauthorized edit"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(editPost);

        // Create upsert POST on existing attendance is also blocked without HR permission
        var createUpsertPost = await controller.Create(new Attendance
        {
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 11, 30),
            Status = "Present",
            CheckIn = new TimeSpan(8, 0, 0),
            Remarks = "Unauthorized create upsert"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(createUpsertPost);
        Assert.False(controller.ModelState.IsValid);

        var saved = await db.Attendances.FindAsync(att.Id);
        Assert.Equal("Original", saved!.Remarks);
        Assert.False(saved.IsEditedByEmployee);
        Assert.Null(saved.EmployeeEditedAt);

        // Delete is blocked for Employee
        var deletePost = await controller.Delete(att.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(deletePost);
        Assert.NotNull(await db.Attendances.FindAsync(att.Id));
    }

    [Fact]
    public async Task Employee_Cannot_Edit_Or_Delete_After_Office_End_Time_Without_HR_Permission()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr2@test.com", "HR");
        var user = TestDbFactory.CreateUser("emp2@test.com", "Employee");
        db.Users.AddRange(hr, user);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "E002",
            FirstName = "Emp",
            LastName = "Two",
            Email = "emp2@test.com",
            Department = "IT",
            Designation = "Developer",
            HrUserId = hr.Id
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        // 2026-11-30 13:30:00Z == 19:00:00 IST (after default 18:30 office cutoff)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 13, 30, 0, TimeSpan.Zero));
        var att = new Attendance
        {
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 11, 30),
            Status = "Present",
            CheckIn = new TimeSpan(9, 30, 0),
            Remarks = "Original"
        };
        db.Attendances.Add(att);
        await db.SaveChangesAsync();

        var controller = CreateAttendanceController(db, fakeTime, user.Id, "emp2@test.com", "Employee");

        var editGet = await controller.Edit(att.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(editGet);

        var editPost = await controller.Edit(att.Id, new Attendance
        {
            Id = att.Id,
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 11, 30),
            Status = "Absent",
            Remarks = "Tampered"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(editPost);
        Assert.Equal("Original", (await db.Attendances.FindAsync(att.Id))!.Remarks);

        var deletePost = await controller.Delete(att.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(deletePost);
        Assert.NotNull(await db.Attendances.FindAsync(att.Id));
    }

    [Fact]
    public async Task HR_Can_Grant_Edit_Permission_After_Office_Hours_While_Delete_Remains_Blocked()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var empUser = TestDbFactory.CreateUser("emp3@test.com", "Employee");
        var hrUser = TestDbFactory.CreateUser("hr3@test.com", "HR");
        db.Users.AddRange(empUser, hrUser);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "E003",
            FirstName = "Emp",
            LastName = "Three",
            Email = "emp3@test.com",
            Department = "HR",
            Designation = "Associate",
            HrUserId = hrUser.Id
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        // Verify ToggleEmployeeEditPermission is restricted to Admin,HR
        var method = typeof(HRAttendanceMVC.Controllers.AttendanceController).GetMethod(nameof(HRAttendanceMVC.Controllers.AttendanceController.ToggleEmployeeEditPermission));
        var authAttr = method!.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), inherit: false)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
            .FirstOrDefault();
        Assert.NotNull(authAttr);
        Assert.Equal("Admin,HR", authAttr!.Roles);

        // 2026-11-30 14:00:00Z == 19:30:00 IST (after 18:30 office cutoff)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 14, 0, 0, TimeSpan.Zero));
        var att = new Attendance
        {
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 11, 30),
            Status = "Present",
            CheckIn = new TimeSpan(9, 30, 0),
            Remarks = "Initial"
        };
        db.Attendances.Add(att);
        await db.SaveChangesAsync();

        var hrController = CreateAttendanceController(db, fakeTime, hrUser.Id, "hr3@test.com", "HR");
        var toggleResult = await hrController.ToggleEmployeeEditPermission(att.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(toggleResult);
        Assert.True((await db.Attendances.FindAsync(att.Id))!.AllowEmployeeEdit);

        var empController = CreateAttendanceController(db, fakeTime, empUser.Id, "emp3@test.com", "Employee");

        var editGet = await empController.Edit(att.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(editGet);

        var editPost = await empController.Edit(att.Id, new Attendance
        {
            Id = att.Id,
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 11, 29), // attempted date change should be ignored for Employee
            Status = "Present",
            CheckIn = new TimeSpan(9, 30, 0),
            CheckOut = new TimeSpan(19, 15, 0),
            Remarks = "HR approved correction"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(editPost);
        var saved = await db.Attendances.FindAsync(att.Id);
        Assert.Equal("HR approved correction", saved!.Remarks);
        Assert.Equal(new DateTime(2026, 11, 30), saved.AttendanceDate.Date);
        Assert.True(saved.IsEditedByEmployee);
        Assert.NotNull(saved.EmployeeEditedAt);

        // HR Index surfaces employee-edited count and editedOnly filter
        var hrIndexAll = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(
            await hrController.Index(null, 11, 2026, null, null));
        Assert.Equal(1, hrController.ViewBag.EmployeeEditedCount);

        var hrIndexEditedOnly = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(
            await hrController.Index(null, 11, 2026, null, null, editedOnly: true));
        var editedRows = Assert.IsAssignableFrom<IEnumerable<Attendance>>(hrIndexEditedOnly.Model).ToList();
        Assert.Single(editedRows);
        Assert.Equal(att.Id, editedRows[0].Id);

        // Delete must remain blocked for Employee even when AllowEmployeeEdit is true
        var deletePost = await empController.Delete(att.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(deletePost);
        Assert.NotNull(await db.Attendances.FindAsync(att.Id));
    }

    [Fact]
    public async Task Employee_CreateUpsert_After_HR_Permission_Sets_IsEditedByEmployee_While_HR_Edit_Does_Not()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hrUser = TestDbFactory.CreateUser("hr.track@test.com", "HR");
        var empUser = TestDbFactory.CreateUser("emp.track@test.com", "Employee");
        db.Users.AddRange(hrUser, empUser);
        await db.SaveChangesAsync();

        var emp = new Employee
        {
            EmployeeCode = "ET01",
            FirstName = "Track",
            LastName = "Worker",
            Email = "emp.track@test.com",
            Department = "IT",
            Designation = "Engineer",
            HrUserId = hrUser.Id
        };
        db.Employees.Add(emp);
        await db.SaveChangesAsync();

        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.Zero));
        var att = new Attendance
        {
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 12, 4),
            Status = "Present",
            CheckIn = new TimeSpan(9, 30, 0),
            Remarks = "Punched in"
        };
        db.Attendances.Add(att);
        await db.SaveChangesAsync();

        var hrController = CreateAttendanceController(db, fakeTime, hrUser.Id, "hr.track@test.com", "HR");
        var empController = CreateAttendanceController(db, fakeTime, empUser.Id, "emp.track@test.com", "Employee");

        // HR edit does not flag IsEditedByEmployee
        var hrEditRes = await hrController.Edit(att.Id, new Attendance
        {
            Id = att.Id,
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 12, 4),
            Status = "Present",
            CheckIn = new TimeSpan(9, 30, 0),
            Remarks = "HR adjusted"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(hrEditRes);
        Assert.False((await db.Attendances.FindAsync(att.Id))!.IsEditedByEmployee);

        // HR grants edit permission -> Employee edits via Create upsert -> IsEditedByEmployee is set
        await hrController.ToggleEmployeeEditPermission(att.Id);
        var empCreateRes = await empController.Create(new Attendance
        {
            EmployeeId = emp.Id,
            AttendanceDate = new DateTime(2026, 12, 4),
            Status = "Present",
            CheckIn = new TimeSpan(9, 45, 0),
            CheckOut = new TimeSpan(18, 0, 0),
            Remarks = "Employee updated after permission"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(empCreateRes);

        var updated = await db.Attendances.FindAsync(att.Id);
        Assert.True(updated!.IsEditedByEmployee);
        Assert.NotNull(updated.EmployeeEditedAt);
        Assert.Equal("Employee updated after permission", updated.Remarks);
    }

    [Theory]
    [InlineData("9876543210", true)]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("123456789", false)]
    [InlineData("12345678901", false)]
    [InlineData("12345678901234567890", false)]
    [InlineData("98765abcde", false)]
    public async Task EmployeeService_And_DomainModels_EnforceTenDigitPhoneNumber(string? phone, bool shouldSucceed)
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.phone@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var service = new EmployeeService(new UnitOfWork(db));
        var createRes = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "PH01",
            FirstName = "Asha",
            LastName = "Verma",
            Email = "asha@test.local",
            Phone = phone,
            Department = "HR",
            Designation = "Exec",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id
        });

        Assert.Equal(shouldSucceed, createRes.Success);

        var contact = new ContactMessage
        {
            Name = "Tester",
            Email = "tester@test.local",
            Phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim(),
            Subject = "Query",
            Message = "Hello"
        };
        var contactValid = System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
            contact,
            new System.ComponentModel.DataAnnotations.ValidationContext(contact),
            new List<System.ComponentModel.DataAnnotations.ValidationResult>(),
            validateAllProperties: true);
        Assert.Equal(shouldSucceed, contactValid);

        var onboarding = new OnboardingRecord
        {
            CandidateName = "New Hire",
            Email = "hire@test.local",
            Phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim(),
            Department = "IT",
            Designation = "Engineer"
        };
        var onboardingValid = System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
            onboarding,
            new System.ComponentModel.DataAnnotations.ValidationContext(onboarding),
            new List<System.ComponentModel.DataAnnotations.ValidationResult>(),
            validateAllProperties: true);
        Assert.Equal(shouldSucceed, onboardingValid);
    }

    [Fact]
    public async Task FooterController_AddOnboarding_And_SubmitContact_RejectNonTenDigitPhone()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.footer@test.local", DomainStatusNames.RoleHR);
        db.Users.Add(hr);
        await db.SaveChangesAsync();

        var contactService = new ContactService(new ContactRepository(db));
        var controller = new HRAttendanceMVC.Controllers.FooterController(contactService, db);

        var claims = new List<System.Security.Claims.Claim>
        {
            new(System.Security.Claims.ClaimTypes.NameIdentifier, hr.Id.ToString()),
            new(System.Security.Claims.ClaimTypes.Email, hr.Email),
            new(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleHR)
        };
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, "TestAuth"))
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = httpContext };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(httpContext, new NoOpTempDataProvider());

        var badOnb = await controller.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "Bad Phone",
            Email = "bad@test.local",
            Phone = "12345678901234567890",
            Department = "IT",
            Designation = "Dev"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(badOnb);
        Assert.Empty(db.OnboardingRecords);

        var goodOnb = await controller.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "Good Phone",
            Email = "good@test.local",
            Phone = "9876543210",
            Department = "IT",
            Designation = "Dev"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(goodOnb);
        Assert.Single(db.OnboardingRecords);

        var badContact = await controller.SubmitContact(new ContactMessage
        {
            Name = "User",
            Email = "user@test.local",
            Phone = "12345",
            Subject = "Help",
            Message = "Need info"
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(badContact);
        Assert.Empty(db.ContactMessages);
    }

    [Fact]
    public async Task FooterController_AddOnboarding_And_CompleteOnboarding_PreventDuplicateEmployeeOnboarding()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr.onb1@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr.onb2@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        HRAttendanceMVC.Controllers.FooterController CreateController(HRAttendanceMVC.Domain.Entities.User actor)
        {
            var contactService = new ContactService(new ContactRepository(db));
            var ctrl = new HRAttendanceMVC.Controllers.FooterController(contactService, db);
            var claims = new List<System.Security.Claims.Claim>
            {
                new(System.Security.Claims.ClaimTypes.NameIdentifier, actor.Id.ToString()),
                new(System.Security.Claims.ClaimTypes.Email, actor.Email),
                new(System.Security.Claims.ClaimTypes.Role, actor.Role)
            };
            var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, "TestAuth"))
            };
            ctrl.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = httpContext };
            ctrl.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(httpContext, new NoOpTempDataProvider());
            return ctrl;
        }

        var controller1 = CreateController(hr1);

        // 1. First onboarding succeeds
        await controller1.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "Aman Gupta",
            Email = "aman@test.local",
            Phone = "9876543210",
            Department = "IT",
            Designation = "Developer"
        });
        Assert.Single(db.OnboardingRecords);
        Assert.NotNull(controller1.TempData["Success"]);

        // 2. Duplicate by email (different casing & spaces) is rejected with TempData["Error"]
        controller1.TempData.Clear();
        await controller1.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "Aman Gupta",
            Email = "  AMAN@TEST.LOCAL ",
            Phone = "9123456789",
            Department = "IT",
            Designation = "Developer"
        });
        Assert.Single(db.OnboardingRecords);
        Assert.NotNull(controller1.TempData["Error"]);

        // 3. Duplicate by phone (different email) is rejected with TempData["Error"]
        controller1.TempData.Clear();
        await controller1.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "Aman Duplicate Phone",
            Email = "aman2@test.local",
            Phone = "9876543210",
            Department = "IT",
            Designation = "Developer"
        });
        Assert.Single(db.OnboardingRecords);
        Assert.NotNull(controller1.TempData["Error"]);

        // 4. Two distinct employees without phones can both be onboarded
        controller1.TempData.Clear();
        await controller1.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "No Phone One",
            Email = "nophone1@test.local",
            Phone = null,
            Department = "HR",
            Designation = "Executive"
        });
        await controller1.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "No Phone Two",
            Email = "nophone2@test.local",
            Phone = "   ",
            Department = "HR",
            Designation = "Executive"
        });
        Assert.Equal(3, db.OnboardingRecords.Count());

        // 5. Existing employee in Employees table cannot be onboarded again (by email or phone)
        db.Employees.Add(new Employee
        {
            EmployeeCode = "EMP100",
            FirstName = "Existing",
            LastName = "Worker",
            Email = "existing.emp@test.local",
            Phone = "9988776655",
            Department = "Sales",
            Designation = "Lead",
            HrUserId = hr1.Id,
            IsActive = true
        });
        await db.SaveChangesAsync();

        controller1.TempData.Clear();
        await controller1.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "Existing Worker",
            Email = "existing.emp@test.local",
            Phone = "9000000001",
            Department = "Sales",
            Designation = "Lead"
        });
        Assert.Equal(3, db.OnboardingRecords.Count());
        Assert.NotNull(controller1.TempData["Error"]);

        controller1.TempData.Clear();
        await controller1.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "Existing Worker Phone",
            Email = "new.email@test.local",
            Phone = "9988776655",
            Department = "Sales",
            Designation = "Lead"
        });
        Assert.Equal(3, db.OnboardingRecords.Count());
        Assert.NotNull(controller1.TempData["Error"]);

        // 6. CompleteOnboarding succeeds once and rejects duplicate completion
        var amanOnb = db.OnboardingRecords.First(o => o.Email == "aman@test.local");
        controller1.TempData.Clear();
        await controller1.CompleteOnboarding(amanOnb.Id, createEmployeeRecord: true);
        Assert.Equal("Completed", amanOnb.Status);
        Assert.Equal(2, db.Employees.Count());
        Assert.NotNull(controller1.TempData["Success"]);

        controller1.TempData.Clear();
        await controller1.CompleteOnboarding(amanOnb.Id, createEmployeeRecord: true);
        Assert.Equal(2, db.Employees.Count());
        Assert.NotNull(controller1.TempData["Error"]);

        // 7. Different organization can still onboard an email used in another org
        var controller2 = CreateController(hr2);
        await controller2.AddOnboarding(new OnboardingRecord
        {
            CandidateName = "Aman Other Org",
            Email = "aman@test.local",
            Phone = "9876543210",
            Department = "IT",
            Designation = "Developer"
        });
        Assert.Equal(4, db.OnboardingRecords.Count());
        Assert.NotNull(controller2.TempData["Success"]);
    }

    [Fact]
    public async Task EmployeeService_And_EmployeeController_EnforceUniqueContactNumber()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr1 = TestDbFactory.CreateUser("hr.contact1@test.local", DomainStatusNames.RoleHR);
        var hr2 = TestDbFactory.CreateUser("hr.contact2@test.local", DomainStatusNames.RoleHR);
        db.Users.AddRange(hr1, hr2);
        await db.SaveChangesAsync();

        var service = new EmployeeService(new UnitOfWork(db));
        var auditService = new AuditLogService(new AuditLogRepository(db));
        var userRepo = new UserRepository(db);

        HRAttendanceMVC.Controllers.EmployeeController CreateEmpController(HRAttendanceMVC.Domain.Entities.User actor)
        {
            var ctrl = new HRAttendanceMVC.Controllers.EmployeeController(service, auditService, userRepo);
            var claims = new List<System.Security.Claims.Claim>
            {
                new(System.Security.Claims.ClaimTypes.NameIdentifier, actor.Id.ToString()),
                new(System.Security.Claims.ClaimTypes.Email, actor.Email),
                new(System.Security.Claims.ClaimTypes.Role, actor.Role)
            };
            var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, "TestAuth"))
            };
            ctrl.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = httpContext };
            ctrl.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(httpContext, new NoOpTempDataProvider());
            return ctrl;
        }

        // 1. Create first employee with a contact number
        var emp1Res = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "CN01",
            FirstName = "Ravi",
            LastName = "Patel",
            Email = "ravi@test.local",
            Phone = "9876543210",
            Department = "IT",
            Designation = "Engineer",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        });
        Assert.True(emp1Res.Success);

        // 2. Duplicate contact number on Create in same org -> rejected with Phone error and not saved
        var ctrl1 = CreateEmpController(hr1);
        var dupCreateView = await ctrl1.Create(new Employee
        {
            EmployeeCode = "CN02",
            FirstName = "Neha",
            LastName = "Sharma",
            Email = "neha@test.local",
            Phone = " 9876543210 ",
            Department = "IT",
            Designation = "Engineer",
            JoiningDate = DateTime.Today
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(dupCreateView);
        Assert.True(ctrl1.ModelState.ContainsKey(nameof(Employee.Phone)));
        Assert.Single(db.Employees);

        // 3. Different contact number on Create succeeds
        var emp2Res = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "CN02",
            FirstName = "Neha",
            LastName = "Sharma",
            Email = "neha@test.local",
            Phone = "9123456789",
            Department = "IT",
            Designation = "Engineer",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        });
        Assert.True(emp2Res.Success);

        // 4. Updating emp2 to emp1's contact number -> rejected with Phone error and original phone preserved
        var emp2Id = emp2Res.Data!.Id;
        var dupEditView = await ctrl1.Edit(emp2Id, new Employee
        {
            Id = emp2Id,
            EmployeeCode = "CN02",
            FirstName = "Neha",
            LastName = "Sharma",
            Email = "neha@test.local",
            Phone = "9876543210",
            Department = "IT",
            Designation = "Engineer",
            JoiningDate = DateTime.Today,
            IsActive = true
        });
        Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(dupEditView);
        Assert.True(ctrl1.ModelState.ContainsKey(nameof(Employee.Phone)));
        Assert.Equal("9123456789", (await db.Employees.FindAsync(emp2Id))!.Phone);

        // 5. Updating emp2 keeping its own contact number -> succeeds
        var selfUpdateRes = await service.UpdateEmployeeAsync(emp2Id, new Employee
        {
            Id = emp2Id,
            EmployeeCode = "CN02",
            FirstName = "Neha",
            LastName = "Verma",
            Email = "neha@test.local",
            Phone = "9123456789",
            Department = "IT",
            Designation = "Senior Engineer",
            JoiningDate = DateTime.Today,
            IsActive = true
        });
        Assert.True(selfUpdateRes.Success);

        // 6. Multiple employees without phone numbers (null / empty) are allowed
        var noPhone1 = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "CN03",
            FirstName = "No",
            LastName = "Phone1",
            Email = "np1@test.local",
            Phone = null,
            Department = "HR",
            Designation = "Exec",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        });
        var noPhone2 = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "CN04",
            FirstName = "No",
            LastName = "Phone2",
            Email = "np2@test.local",
            Phone = "   ",
            Department = "HR",
            Designation = "Exec",
            JoiningDate = DateTime.Today,
            HrUserId = hr1.Id
        });
        Assert.True(noPhone1.Success);
        Assert.True(noPhone2.Success);

        // 7. Same contact number in a different organization -> allowed
        var otherOrgRes = await service.CreateEmployeeAsync(new Employee
        {
            EmployeeCode = "CN01",
            FirstName = "Other",
            LastName = "Org",
            Email = "other@test.local",
            Phone = "9876543210",
            Department = "IT",
            Designation = "Engineer",
            JoiningDate = DateTime.Today,
            HrUserId = hr2.Id
        });
        Assert.True(otherOrgRes.Success);
        Assert.Equal(5, db.Employees.Count());
    }

    [Fact]
    public async Task HR_AttendanceHistory_ShowsAllOrganizationAndLegacyHrEmployees_WhileIsolatingOtherOrgs()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var superAdmin = TestDbFactory.CreateUser("super.att@test.local", DomainStatusNames.RoleSuperAdmin);
        var orgAdmin = TestDbFactory.CreateUser("admin.org1@test.local", DomainStatusNames.RoleAdmin);
        var otherAdmin = TestDbFactory.CreateUser("admin.org2@test.local", DomainStatusNames.RoleAdmin);
        db.Users.AddRange(superAdmin, orgAdmin, otherAdmin);
        await db.SaveChangesAsync();

        var hr1 = TestDbFactory.CreateUser("hr1.org1@test.local", DomainStatusNames.RoleHR);
        hr1.OrganizationAdminId = orgAdmin.Id;
        hr1.CreatedByUserId = orgAdmin.Id;

        var hr2 = TestDbFactory.CreateUser("hr2.org1@test.local", DomainStatusNames.RoleHR);
        hr2.OrganizationAdminId = orgAdmin.Id;
        hr2.CreatedByUserId = orgAdmin.Id;

        var standaloneHr = TestDbFactory.CreateUser("hr.standalone@test.local", DomainStatusNames.RoleHR);
        standaloneHr.OrganizationAdminId = null;
        standaloneHr.CreatedByUserId = superAdmin.Id;

        db.Users.AddRange(hr1, hr2, standaloneHr);
        await db.SaveChangesAsync();

        // Employees split across Admin.Id, HR1.Id (legacy), HR2.Id (sibling HR), and another org
        var empUnderAdmin = new Employee { EmployeeCode = "ORG1-A", FirstName = "Aman", LastName = "Verma", Email = "aman@org1.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = orgAdmin.Id };
        var empUnderHr1 = new Employee { EmployeeCode = "ORG1-H1", FirstName = "Bhavna", LastName = "Shah", Email = "bhavna@org1.local", Department = "HR", Designation = "Exec", JoiningDate = DateTime.Today, HrUserId = hr1.Id };
        var empUnderHr2 = new Employee { EmployeeCode = "ORG1-H2", FirstName = "Chetan", LastName = "Rao", Email = "chetan@org1.local", Department = "Ops", Designation = "Lead", JoiningDate = DateTime.Today, HrUserId = hr2.Id };
        var empOtherOrg = new Employee { EmployeeCode = "ORG2-X", FirstName = "Secret", LastName = "Other", Email = "secret@org2.local", Department = "Sales", Designation = "Rep", JoiningDate = DateTime.Today, HrUserId = otherAdmin.Id };
        db.Employees.AddRange(empUnderAdmin, empUnderHr1, empUnderHr2, empOtherOrg);
        await db.SaveChangesAsync();

        // 2026-12-01 20:00:00Z == 2026-12-02 01:30:00 IST
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero));
        db.Attendances.AddRange(
            new Attendance { EmployeeId = empUnderAdmin.Id, AttendanceDate = new DateTime(2026, 12, 2), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0) },
            new Attendance { EmployeeId = empUnderHr1.Id, AttendanceDate = new DateTime(2026, 12, 2), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 35, 0) },
            new Attendance { EmployeeId = empUnderHr2.Id, AttendanceDate = new DateTime(2026, 11, 28), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 40, 0) },
            new Attendance { EmployeeId = empOtherOrg.Id, AttendanceDate = new DateTime(2026, 12, 2), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 45, 0) }
        );
        await db.SaveChangesAsync();

        // Standalone HR created by SuperAdmin must get its own User.Id, not SuperAdmin.Id
        Assert.Equal(standaloneHr.Id, PermissionConstants.ResolveOrganizationIdForCreator(
            standaloneHr.Role, standaloneHr.Id, standaloneHr.OrganizationAdminId, standaloneHr.CreatedByUserId, superAdmin.Role, superAdmin.OrganizationAdminId));
        Assert.Equal(orgAdmin.Id, PermissionConstants.ResolveOrganizationIdForCreator(
            hr1.Role, hr1.Id, hr1.OrganizationAdminId, hr1.CreatedByUserId, orgAdmin.Role, orgAdmin.OrganizationAdminId));

        var hrController = CreateAttendanceController(db, fakeTime, hr1.Id, hr1.Email, DomainStatusNames.RoleHR, orgAdmin.Id);

        // Current month (Dec 2026) shows both Admin-owned and legacy HR1-owned employees, not other org
        var decResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await hrController.Index(null, null, null, null, null));
        var decList = Assert.IsAssignableFrom<IEnumerable<Attendance>>(decResult.Model).ToList();
        Assert.Equal(2, decList.Count);
        Assert.Contains(decList, a => a.EmployeeId == empUnderAdmin.Id);
        Assert.Contains(decList, a => a.EmployeeId == empUnderHr1.Id);
        Assert.DoesNotContain(decList, a => a.EmployeeId == empOtherOrg.Id);

        // All Months (month = 0) shows Nov + Dec records for all org employees (Admin + HR1 + HR2)
        var allMonthsResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await hrController.Index(null, 0, 2026, null, null));
        var allMonthsList = Assert.IsAssignableFrom<IEnumerable<Attendance>>(allMonthsResult.Model).ToList();
        Assert.Equal(3, allMonthsList.Count);
        Assert.Contains(allMonthsList, a => a.EmployeeId == empUnderHr2.Id);
        Assert.DoesNotContain(allMonthsList, a => a.EmployeeId == empOtherOrg.Id);
    }

    [Fact]
    public async Task EmployeeController_DeactivateAndActivate_HidesInactiveFromActiveList_AndPreservesHistoricalData()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var hr = TestDbFactory.CreateUser("hr.arch@test.local", DomainStatusNames.RoleHR);
        var empUser = TestDbFactory.CreateUser("emp.arch@test.local", DomainStatusNames.RoleEmployee);
        var originalStamp = empUser.SecurityStamp;
        db.Users.AddRange(hr, empUser);
        await db.SaveChangesAsync();

        var empActive = new Employee
        {
            EmployeeCode = "ACT01",
            FirstName = "Active",
            LastName = "Worker",
            Email = "active.arch@test.local",
            Department = "Ops",
            Designation = "Exec",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id,
            IsActive = true
        };
        var empToArchive = new Employee
        {
            EmployeeCode = "ARC01",
            FirstName = "Archive",
            LastName = "Worker",
            Email = "emp.arch@test.local",
            Department = "IT",
            Designation = "Dev",
            JoiningDate = DateTime.Today,
            HrUserId = hr.Id,
            IsActive = true
        };
        var leaveType = new LeaveType { Name = "Casual", HrUserId = hr.Id };
        db.Employees.AddRange(empActive, empToArchive);
        db.LeaveTypes.Add(leaveType);
        await db.SaveChangesAsync();

        db.Attendances.Add(new Attendance { EmployeeId = empToArchive.Id, AttendanceDate = DateTime.Today, Status = DomainStatusNames.AttendancePresent });
        db.LeaveRequests.Add(new LeaveRequest { EmployeeId = empToArchive.Id, LeaveTypeId = leaveType.Id, FromDate = DateTime.Today, ToDate = DateTime.Today, Status = DomainStatusNames.LeavePending });
        db.Payrolls.Add(new Payroll { EmployeeId = empToArchive.Id, HrUserId = hr.Id, Month = 12, Year = 2026, BasicSalary = 25000m });
        await db.SaveChangesAsync();

        var uow = new UnitOfWork(db);
        var auditService = new AuditLogService(new AuditLogRepository(db), new FakeTimeProvider(DateTimeOffset.UtcNow));
        var controller = new HRAttendanceMVC.Controllers.EmployeeController(new EmployeeService(uow), auditService, new UserRepository(db));

        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, hr.Id.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, hr.Email),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleHR)
            }, "CookieAuth"))
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = http };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(http, new NoOpTempDataProvider());

        // 1. Deactivate hides employee from Active List, shows in Archived tab, rotates SecurityStamp, and keeps all history
        var deactivateRes = await controller.Deactivate(empToArchive.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(deactivateRes);
        Assert.False((await db.Employees.FindAsync(empToArchive.Id))!.IsActive);
        Assert.NotEqual(originalStamp, (await db.Users.FindAsync(empUser.Id))!.SecurityStamp);

        var activeListResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index());
        var activeList = Assert.IsAssignableFrom<IEnumerable<Employee>>(activeListResult.Model).ToList();
        Assert.Single(activeList);
        Assert.Equal(empActive.Id, activeList[0].Id);

        var archivedListResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index("archived"));
        var archivedList = Assert.IsAssignableFrom<IEnumerable<Employee>>(archivedListResult.Model).ToList();
        Assert.Single(archivedList);
        Assert.Equal(empToArchive.Id, archivedList[0].Id);

        Assert.True(db.Attendances.Any(a => a.EmployeeId == empToArchive.Id));
        Assert.True(db.LeaveRequests.Any(l => l.EmployeeId == empToArchive.Id));
        Assert.True(db.Payrolls.Any(p => p.EmployeeId == empToArchive.Id));

        // 2. Activate restores employee back into Active List
        var activateRes = await controller.Activate(empToArchive.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(activateRes);
        Assert.True((await db.Employees.FindAsync(empToArchive.Id))!.IsActive);

        var restoredActiveListResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index());
        var restoredActiveList = Assert.IsAssignableFrom<IEnumerable<Employee>>(restoredActiveListResult.Model).ToList();
        Assert.Equal(2, restoredActiveList.Count);

        // 3. HR Delete removes employee and linked records cleanly
        var deleteRes = await controller.Delete(empToArchive.Id);
        Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToActionResult>(deleteRes);
        Assert.Null(await db.Employees.FindAsync(empToArchive.Id));
        Assert.False(db.Attendances.Any(a => a.EmployeeId == empToArchive.Id));
        Assert.False(db.LeaveRequests.Any(l => l.EmployeeId == empToArchive.Id));
        Assert.False(db.Payrolls.Any(p => p.EmployeeId == empToArchive.Id));
    }

    [Fact]
    public async Task AbsenceTracking_ShowsAbsentDateInAttendanceHistoryAndDashboard_ForBothHrAndEmployee_RespectingLeaveHolidayAndSunday()
    {
        using var db = TestDbFactory.CreateInMemoryContext();
        var admin = TestDbFactory.CreateUser("admin.abs@test.local", DomainStatusNames.RoleAdmin);
        var empUser = TestDbFactory.CreateUser("emp.abs@test.local", DomainStatusNames.RoleEmployee);
        db.Users.AddRange(admin, empUser);
        await db.SaveChangesAsync();
        empUser.OrganizationAdminId = admin.Id;
        await db.SaveChangesAsync();

        var empAbsent = new Employee
        {
            EmployeeCode = "ABS01",
            FirstName = "Karan",
            LastName = "Verma",
            Email = "emp.abs@test.local",
            Department = "IT",
            Designation = "Developer",
            JoiningDate = new DateTime(2026, 12, 1),
            HrUserId = admin.Id,
            IsActive = true
        };
        var empPresent = new Employee
        {
            EmployeeCode = "PRS01",
            FirstName = "Meera",
            LastName = "Nair",
            Email = "meera.abs@test.local",
            Department = "HR",
            Designation = "Coordinator",
            JoiningDate = new DateTime(2026, 12, 1),
            HrUserId = admin.Id,
            IsActive = true
        };
        var leaveType = new LeaveType
        {
            Name = "Casual Leave",
            Code = "CL",
            EmployeeCategory = DomainStatusNames.EmployeeCategoryPermanent,
            HrUserId = admin.Id
        };
        db.Employees.AddRange(empAbsent, empPresent);
        db.LeaveTypes.Add(leaveType);
        await db.SaveChangesAsync();

        // Org started tracking on 2026-12-01; Karan was Present on 2026-12-01, missed 2026-12-02 (Wednesday),
        // had Approved Leave on 2026-12-03, Official Holiday on 2026-12-04, Present on 2026-12-05, Sunday 2026-12-06.
        // Present today (2026-12-07 10:30 IST): Meera punched in, Karan has NOT punched in today yet (before cutoff).
        db.Attendances.AddRange(
            new Attendance { EmployeeId = empAbsent.Id, AttendanceDate = new DateTime(2026, 12, 1), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0) },
            new Attendance { EmployeeId = empPresent.Id, AttendanceDate = new DateTime(2026, 12, 1), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0) },
            new Attendance { EmployeeId = empPresent.Id, AttendanceDate = new DateTime(2026, 12, 2), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0) },
            new Attendance { EmployeeId = empPresent.Id, AttendanceDate = new DateTime(2026, 12, 3), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0) },
            new Attendance { EmployeeId = empAbsent.Id, AttendanceDate = new DateTime(2026, 12, 5), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0) },
            new Attendance { EmployeeId = empPresent.Id, AttendanceDate = new DateTime(2026, 12, 5), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0) },
            new Attendance { EmployeeId = empPresent.Id, AttendanceDate = new DateTime(2026, 12, 7), Status = DomainStatusNames.AttendancePresent, CheckIn = new TimeSpan(9, 30, 0) }
        );
        db.LeaveRequests.Add(new LeaveRequest
        {
            EmployeeId = empAbsent.Id,
            LeaveTypeId = leaveType.Id,
            FromDate = new DateTime(2026, 12, 3),
            ToDate = new DateTime(2026, 12, 3),
            Status = DomainStatusNames.LeaveApproved,
            Reason = "Personal"
        });
        db.CompanyEvents.Add(new CompanyEvent
        {
            Title = "Founder Day Holiday",
            EventDate = new DateTime(2026, 12, 4),
            EventType = "Holiday",
            HrUserId = admin.Id
        });
        await db.SaveChangesAsync();

        // 2026-12-07 05:00 UTC == 10:30 IST (before 18:30 cutoff)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 5, 0, 0, TimeSpan.Zero));
        var uow = new UnitOfWork(db);
        var dashService = new DashboardService(uow, fakeTime);
        var empService = new EmployeeService(uow);

        // 1. HR Dashboard reflects Absent count & 02-12-2026 absent date
        var hrDash = new HRAttendanceMVC.Controllers.DashboardController(dashService, empService, db, timeProvider: fakeTime);
        hrDash.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
                {
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, admin.Id.ToString()),
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, admin.Email),
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleAdmin),
                    new System.Security.Claims.Claim("OrgId", admin.Id.ToString())
                }, "TestAuth"))
            }
        };
        Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await hrDash.Index());
        Assert.Equal(1, (int)hrDash.ViewBag.TodayAbsent);
        Assert.Equal(1, (int)hrDash.ViewBag.MonthAbsentCount);
        var hrRecentAbsences = Assert.IsAssignableFrom<IReadOnlyList<Attendance>>(hrDash.ViewBag.HrRecentAbsences);
        Assert.Single(hrRecentAbsences);
        Assert.Equal(new DateTime(2026, 12, 2), hrRecentAbsences[0].AttendanceDate.Date);
        Assert.Equal(empAbsent.Id, hrRecentAbsences[0].EmployeeId);
        Assert.Equal(DomainStatusNames.AttendanceAbsent, hrRecentAbsences[0].Status);

        // 2. Employee Dashboard shows Karan's 02-12-2026 absent record (not 03-12 leave, 04-12 holiday, or 06-12 Sunday)
        var empDash = new HRAttendanceMVC.Controllers.DashboardController(dashService, empService, db, timeProvider: fakeTime);
        empDash.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
                {
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, empUser.Id.ToString()),
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, empUser.Email),
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, DomainStatusNames.RoleEmployee),
                    new System.Security.Claims.Claim("OrgId", admin.Id.ToString())
                }, "TestAuth"))
            }
        };
        Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await empDash.Index());
        var empDto = Assert.IsType<HRAttendanceMVC.Application.DTOs.EmployeeDashboardDto>(empDash.ViewBag.EmployeeData);
        Assert.Equal(1, empDto.MonthAbsentDays);
        Assert.Equal(1, empDto.TotalAbsentDays);
        Assert.Single(empDto.RecentAbsentAttendances);
        Assert.Equal(new DateTime(2026, 12, 2), empDto.RecentAbsentAttendances[0].AttendanceDate.Date);

        // 3. Both HR and Employee see 02-12-2026 Absent in Attendance History (including exact date & status filters),
        // and clicking "Today Absent" on Dashboard (2026-12-07 before cutoff) also shows Karan in Attendance History
        var hrAttCtrl = CreateAttendanceController(db, fakeTime, admin.Id, admin.Email, DomainStatusNames.RoleAdmin, admin.Id);
        var hrTodayAbsentView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(
            await hrAttCtrl.Index(new DateTime(2026, 12, 7), null, null, null, DomainStatusNames.AttendanceAbsent));
        var hrTodayAbsentRows = Assert.IsAssignableFrom<IEnumerable<Attendance>>(hrTodayAbsentView.Model).ToList();
        Assert.Single(hrTodayAbsentRows);
        Assert.Equal(empAbsent.Id, hrTodayAbsentRows[0].EmployeeId);
        Assert.Equal(new DateTime(2026, 12, 7), hrTodayAbsentRows[0].AttendanceDate.Date);
        Assert.Equal(1, (int)hrAttCtrl.ViewBag.AbsentCount);

        var hrHistView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(
            await hrAttCtrl.Index(new DateTime(2026, 12, 2), null, null, null, DomainStatusNames.AttendanceAbsent));
        var hrHistRows = Assert.IsAssignableFrom<IEnumerable<Attendance>>(hrHistView.Model).ToList();
        Assert.Single(hrHistRows);
        Assert.Equal(empAbsent.Id, hrHistRows[0].EmployeeId);
        Assert.Equal(new DateTime(2026, 12, 2), hrHistRows[0].AttendanceDate.Date);
        Assert.Equal(DomainStatusNames.AttendanceAbsent, hrHistRows[0].Status);
        Assert.Equal(1, (int)hrAttCtrl.ViewBag.AbsentCount);

        var empAttCtrl = CreateAttendanceController(db, fakeTime, empUser.Id, empUser.Email, DomainStatusNames.RoleEmployee, admin.Id);
        var empHistView = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(
            await empAttCtrl.Index(null, 12, 2026, null, DomainStatusNames.AttendanceAbsent));
        var empHistRows = Assert.IsAssignableFrom<IEnumerable<Attendance>>(empHistView.Model).ToList();
        Assert.Single(empHistRows);
        Assert.Equal(new DateTime(2026, 12, 2), empHistRows[0].AttendanceDate.Date);
        Assert.Equal(1, (int)empAttCtrl.ViewBag.AbsentCount);

        // 4. After shift cutoff (2026-12-07 19:00 IST == 13:30 UTC), Karan is also marked Absent for today on Dashboard & History
        fakeTime.Advance(TimeSpan.FromHours(8.5));
        Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await empDash.Index());
        var empDtoAfterShift = Assert.IsType<HRAttendanceMVC.Application.DTOs.EmployeeDashboardDto>(empDash.ViewBag.EmployeeData);
        Assert.Equal(DomainStatusNames.AttendanceAbsent, empDtoAfterShift.TodayAttendanceStatus);
        Assert.Equal(1, (int)empDash.ViewBag.TodayAbsent);
        Assert.Equal(2, empDtoAfterShift.MonthAbsentDays);

        // 5. If Karan punches in later on 2026-12-07, the auto-absent record heals to Present cleanly
        var attService = new AttendanceService(uow, fakeTime);
        var latePunch = await attService.PunchInAsync(empAbsent.Id, "Late evening login");
        Assert.True(latePunch.Success);
        Assert.Equal(DomainStatusNames.AttendancePresent, latePunch.Data!.Status);
        Assert.Equal("Late evening login", latePunch.Data.Remarks);
    }

    private static HRAttendanceMVC.Controllers.AttendanceController CreateAttendanceController(
        HRAttendanceMVC.Infrastructure.Data.AppDbContext db,
        FakeTimeProvider fakeTime,
        int userId,
        string email,
        string role,
        int? orgId = null)
    {
        var uow = new UnitOfWork(db);
        var attService = new AttendanceService(uow, fakeTime);
        var empService = new EmployeeService(uow);
        var settingRepo = new SystemSettingRepository(db);
        var settingService = new SystemSettingService(settingRepo);

        var controller = new HRAttendanceMVC.Controllers.AttendanceController(
            attService,
            empService,
            db,
            settingService,
            fakeTime);

        var claims = new List<System.Security.Claims.Claim>
        {
            new(System.Security.Claims.ClaimTypes.NameIdentifier, userId.ToString()),
            new(System.Security.Claims.ClaimTypes.Email, email),
            new(System.Security.Claims.ClaimTypes.Role, role)
        };
        if (orgId.HasValue)
        {
            claims.Add(new System.Security.Claims.Claim("OrgId", orgId.Value.ToString()));
        }
        var identity = new System.Security.Claims.ClaimsIdentity(claims, "TestAuth");
        var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(identity)
        };
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = httpContext
        };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(
            httpContext,
            new NoOpTempDataProvider());

        return controller;
    }

    private sealed class NoOpTempDataProvider : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(Microsoft.AspNetCore.Http.HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(Microsoft.AspNetCore.Http.HttpContext context, IDictionary<string, object> values) { }
    }
}
