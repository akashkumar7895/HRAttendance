using System.Reflection;
using System.Security.Claims;
using System.Text;
using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Controllers;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Infrastructure.Data;
using HRAttendanceMVC.Infrastructure.Repositories;
using HRAttendanceMVC.Services.Biometric;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HRAttendanceMVC.Tests;

public class BiometricLiveTests : IDisposable
{
    private readonly string _tempRoot;

    public BiometricLiveTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "HRAttBioTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "HRAttendanceMVC";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Development";
    }

    private static ServiceProvider BuildTestServices(string dbName)
    {
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IAttendanceService, AttendanceService>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void BiometricLiveController_RequiresHrOrAdminRole()
    {
        var auth = typeof(BiometricLiveController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(auth);
        Assert.Equal("HR,Admin", auth!.Roles);
    }

    [Fact]
    public void ParseFlexiblePayload_ParsesAdmsLinesAndJsonPayloads()
    {
        var adms = "1\t2026-12-10 09:05:12\t0\r\n1\t2026-12-10 18:10:00\t1\r\n";
        var parsedAdms = BiometricLiveService.ParseFlexiblePayload(adms, "SN-ADMS-1", "10.0.0.5", "Remote ADMS Push");
        Assert.Equal(2, parsedAdms.Count);
        Assert.Equal("00000001", parsedAdms[0].CardNo);
        Assert.Equal("IN", parsedAdms[0].Inout);
        Assert.Equal("OUT", parsedAdms[1].Inout);
        Assert.Equal("SN-ADMS-1", parsedAdms[0].SerialNo);

        var json = """{"sn":"SN-JSON-9","record":[{"enrollid":"12","time":"2026-12-10 10:00:00","inout":"0"}]}""";
        var parsedJson = BiometricLiveService.ParseFlexiblePayload(json, "", "10.0.0.9", "Direct Machine Push");
        Assert.Single(parsedJson);
        Assert.Equal("00000012", parsedJson[0].CardNo);
        Assert.Equal("SN-JSON-9", parsedJson[0].SerialNo);
        Assert.Equal("IN", parsedJson[0].Inout);
    }

    [Fact]
    public async Task BiometricLiveService_SetupGate_StrictMachineAuth_AndSyncsToSqlAttendance()
    {
        var dbName = "BioLive_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int hrId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hr = TestDbFactory.CreateUser("hr.live@test.local", DomainStatusNames.RoleHR);
            db.Users.Add(hr);
            await db.SaveChangesAsync();
            hrId = hr.Id;

            db.Employees.Add(new Employee
            {
                EmployeeCode = "EMP-101",
                EmployeeSerialNumber = "101",
                FirstName = "Aarav",
                LastName = "Sharma",
                Email = "aarav.sharma@test.local",
                Department = "Engineering",
                Designation = "Developer",
                JoiningDate = DateTime.Today,
                HrUserId = hrId,
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        // 23:05 IST on 2026-12-10 (17:35 UTC) -> after 11:00 PM IST cutoff, so end-of-day punch-out reconciliation applies
        var eodTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 17, 35, 0, TimeSpan.Zero));
        var service = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, eodTime);

        // 1. Before setup: requireSetup = true, and unregistered machine push is blocked
        var initial = await service.BuildDashboardPayloadAsync(hrId, false, 5000, sp);
        Assert.True(initial.RequireSetup);
        Assert.Empty(initial.Punches);

        var blockedPush = await service.SaveIncomingPunchesAsync(
            hrId,
            BiometricLiveService.ParseFlexiblePayload("101\t2026-12-10 09:30:00\t0", "UNREG-999", "192.168.1.50", "Remote ADMS Push"),
            "UNREG-999",
            "",
            "192.168.1.50",
            sp);
        Assert.Equal(0, blockedPush.Added);
        Assert.Equal(1, blockedPush.Blocked);

        // 2. Register machine (without IP -> Waiting for Machine Data)
        var saveRes = await service.SaveOrUpdateMachineAsync(hrId, new BiometricMachineRequest
        {
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "RSS20240373728",
            Location = "Main Office"
        }, sp);
        Assert.True(saveRes.Ok);
        Assert.True(saveRes.Waiting);

        // 3. Push IN & OUT punches for registered serial
        var pushItems = BiometricLiveService.ParseFlexiblePayload(
            "101\t2026-12-10 09:15:00\t0\r\n101\t2026-12-10 18:20:00\t1\r\n205\t2026-12-10 09:45:00\t0",
            "RSS20240373728",
            "192.168.29.158",
            "Remote ADMS Push");

        var accepted = await service.SaveIncomingPunchesAsync(hrId, pushItems, "RSS20240373728", "", "192.168.29.158", sp);
        Assert.Equal(3, accepted.Added);
        Assert.Equal(0, accepted.Blocked);

        // 4. Dashboard payload shows requireSetup=false, HR Employee name + Department, and raw punches
        var dash = await service.BuildDashboardPayloadAsync(hrId, false, 5000, sp);
        Assert.False(dash.RequireSetup);
        Assert.Equal(3, dash.Punches.Count);
        var aaravPunch = dash.Punches.First(p => p.ShortId == "101");
        Assert.Equal("Aarav Sharma", aaravPunch.EmpName);
        Assert.Equal("Engineering", aaravPunch.Department);

        var unknownPunch = dash.Punches.First(p => p.ShortId == "205");
        Assert.Equal("User 205", unknownPunch.EmpName);

        // 5. HR Employee punch synced into SQL Attendances table
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var att = await db.Attendances.FirstOrDefaultAsync(a => a.AttendanceDate == new DateTime(2026, 12, 10));
            Assert.NotNull(att);
            Assert.Equal(new TimeSpan(9, 15, 0), att!.CheckIn);
            Assert.Equal(new TimeSpan(18, 20, 0), att.CheckOut);
            Assert.Equal(DomainStatusNames.SourceBiometric, att.PunchSource);
        }

        // 6. Another tenant org does NOT see hrId's machines or punches
        var otherOrgDash = await service.BuildDashboardPayloadAsync(hrId + 99, false, 5000, sp);
        Assert.True(otherOrgDash.RequireSetup);
        Assert.Empty(otherOrgDash.Punches);
    }

    [Fact]
    public async Task BiometricPushController_RoutesRegisteredDeviceAndRejectsUnknownDevice()
    {
        var dbName = "BioPush_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        // 23:05 IST on 2026-12-10 (17:35 UTC) -> after 11:00 PM IST cutoff, so end-of-day punch-out reconciliation applies
        var eodTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 17, 35, 0, TimeSpan.Zero));
        var service = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, eodTime);

        await service.SaveOrUpdateMachineAsync(10, new BiometricMachineRequest
        {
            Brand = "eSSL",
            Model = "X990",
            SerialNo = "ESSL-777",
            Location = "Gate 1"
        }, sp);

        var ctrl = new BiometricPushController(service, sp);

        // Unknown SN -> 403
        ctrl.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var unknownHandshake = await ctrl.AdmsHandshake("UNKNOWN-SN");
        var forbidden = Assert.IsType<ObjectResult>(unknownHandshake);
        Assert.Equal(403, forbidden.StatusCode);

        // Known SN handshake -> 200 GET OPTION FROM
        var validHandshake = await ctrl.AdmsHandshake("ESSL-777");
        var okContent = Assert.IsType<ContentResult>(validHandshake);
        Assert.Contains("GET OPTION FROM: ESSL-777", okContent.Content);

        // Known SN ATTLOG upload -> 200 OK: 1
        var postCtx = new DefaultHttpContext();
        postCtx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("55\t2026-12-10 10:15:00\t0\n"));
        ctrl.ControllerContext = new ControllerContext { HttpContext = postCtx };
        var uploadRes = await ctrl.AdmsUpload("ESSL-777", "ATTLOG");
        var uploadOk = Assert.IsType<ContentResult>(uploadRes);
        Assert.Equal("OK: 1", uploadOk.Content);

        var dash = await service.BuildDashboardPayloadAsync(10, false, 5000, sp);
        Assert.Single(dash.Punches);
        Assert.Equal("55", dash.Punches[0].ShortId);
    }

    [Fact]
    public async Task BiometricPunch_StartsCheckInContinuouslyDuringDay_AndReconcilesGreaterOrLastOutAtEndOfDay()
    {
        var dbName = "BioEod_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int hrId;
        int empAId, empBId, empCId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hr = TestDbFactory.CreateUser("hr.eod@test.local", DomainStatusNames.RoleHR);
            db.Users.Add(hr);
            await db.SaveChangesAsync();
            hrId = hr.Id;

            var empA = new Employee { EmployeeCode = "EMP-10", EmployeeSerialNumber = "10", FirstName = "Alpha", LastName = "One", Email = "a@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hrId, IsActive = true };
            var empB = new Employee { EmployeeCode = "EMP-11", EmployeeSerialNumber = "11", FirstName = "Beta", LastName = "Two", Email = "b@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hrId, IsActive = true };
            var empC = new Employee { EmployeeCode = "EMP-12", EmployeeSerialNumber = "12", FirstName = "Gamma", LastName = "Three", Email = "c@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hrId, IsActive = true };
            db.Employees.AddRange(empA, empB, empC);
            await db.SaveChangesAsync();
            empAId = empA.Id; empBId = empB.Id; empCId = empC.Id;

            // Employee B punched out on app at 18:00 (earlier than biometric 18:20)
            db.Attendances.Add(new Attendance
            {
                EmployeeId = empBId,
                AttendanceDate = new DateTime(2026, 12, 10),
                Status = DomainStatusNames.AttendancePresent,
                CheckIn = new TimeSpan(9, 30, 0),
                CheckOut = new TimeSpan(18, 0, 0),
                CheckInSource = DomainStatusNames.SourceWebPortal,
                CheckOutSource = DomainStatusNames.SourceWebPortal,
                PunchSource = DomainStatusNames.SourceWebPortal
            });
            // Employee C punched out on app at 18:45 (greater than biometric 18:15)
            db.Attendances.Add(new Attendance
            {
                EmployeeId = empCId,
                AttendanceDate = new DateTime(2026, 12, 10),
                Status = DomainStatusNames.AttendancePresent,
                CheckIn = new TimeSpan(9, 30, 0),
                CheckOut = new TimeSpan(18, 45, 0),
                CheckInSource = DomainStatusNames.SourceWebPortal,
                CheckOutSource = DomainStatusNames.SourceWebPortal,
                PunchSource = DomainStatusNames.SourceWebPortal
            });
            await db.SaveChangesAsync();
        }

        // 1. Mid-day at 14:00 IST (08:30 UTC): Employee A punches at 09:15 and 12:30 -> CheckIn starts at 09:15, CheckOut stays null so timer keeps running!
        var midDayTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 8, 30, 0, TimeSpan.Zero));
        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        var midDayService = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, midDayTime);

        await midDayService.SaveOrUpdateMachineAsync(hrId, new BiometricMachineRequest
        {
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "SN-EOD",
            Location = "Office"
        }, sp);

        await midDayService.SaveIncomingPunchesAsync(hrId, new List<BiometricIncomingPunch>
        {
            new() { UserId = "10", PunchTime = "2026-12-10 09:15:00", Inout = "IN", SerialNo = "SN-EOD" },
            new() { UserId = "10", PunchTime = "2026-12-10 12:30:00", Inout = "OUT", SerialNo = "SN-EOD" },
            new() { UserId = "11", PunchTime = "2026-12-10 18:20:00", Inout = "IN", SerialNo = "SN-EOD" },
            new() { UserId = "12", PunchTime = "2026-12-10 18:15:00", Inout = "IN", SerialNo = "SN-EOD" }
        }, "SN-EOD", "", "192.168.1.20", sp);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var attA = await db.Attendances.FirstOrDefaultAsync(a => a.EmployeeId == empAId && a.AttendanceDate == new DateTime(2026, 12, 10));
            Assert.NotNull(attA);
            Assert.Equal(new TimeSpan(9, 15, 0), attA!.CheckIn);
            Assert.Null(attA.CheckOut); // Live Work Timer continues running during workday!
        }

        // 2. At 19:00 IST (13:30 UTC) still before 11:00 PM IST cutoff -> Employee A CheckOut stays null
        var eveningTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 13, 30, 0, TimeSpan.Zero));
        var eveningService = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, eveningTime);
        await eveningService.BuildDashboardPayloadAsync(hrId, false, 5000, sp);
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var attA = await db.Attendances.FirstAsync(a => a.EmployeeId == empAId && a.AttendanceDate == new DateTime(2026, 12, 10));
            Assert.Null(attA.CheckOut);
        }

        // 3. End of day at 23:05 IST (17:35 UTC, after 11:00 PM IST cutoff):
        var eodTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 17, 35, 0, TimeSpan.Zero));
        var eodService = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, eodTime);
        await eodService.BuildDashboardPayloadAsync(hrId, false, 5000, sp);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var attA = await db.Attendances.FirstAsync(a => a.EmployeeId == empAId && a.AttendanceDate == new DateTime(2026, 12, 10));
            var attB = await db.Attendances.FirstAsync(a => a.EmployeeId == empBId && a.AttendanceDate == new DateTime(2026, 12, 10));
            var attC = await db.Attendances.FirstAsync(a => a.EmployeeId == empCId && a.AttendanceDate == new DateTime(2026, 12, 10));

            Assert.Equal(new TimeSpan(12, 30, 0), attA.CheckOut); // Took last biometric punch at EOD
            Assert.Equal(new TimeSpan(18, 20, 0), attB.CheckOut); // Biometric 18:20 > App 18:00 -> took greater
            Assert.Equal(new TimeSpan(18, 45, 0), attC.CheckOut); // App 18:45 > Biometric 18:15 -> kept greater
        }
    }

    [Fact]
    public async Task AttendanceHistory_IncludesSyncedAndMachineBiometricRecords_WithCheckInCheckOutAndNames()
    {
        var dbName = "BioHistory_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int adminId;
        int sqlEmpId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = TestDbFactory.CreateUser("admin.biohist@test.local", DomainStatusNames.RoleAdmin);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
            adminId = admin.Id;

            var sqlEmp = new Employee
            {
                EmployeeCode = "EMP-001",
                EmployeeSerialNumber = "001",
                FirstName = "Alok",
                LastName = "Kumar",
                Email = "alok@test.local",
                Department = "IT",
                Designation = "Developer",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            db.Employees.Add(sqlEmp);
            await db.SaveChangesAsync();
            sqlEmpId = sqlEmp.Id;
        }

        // Fixed time: 2026-12-11 13:10 IST (07:40 UTC)
        var nowTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 7, 40, 0, TimeSpan.Zero));
        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        var bioService = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, nowTime);

        await bioService.SaveOrUpdateMachineAsync(adminId, new BiometricMachineRequest
        {
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "SN-HIST-1",
            Location = "Noida"
        }, sp);

        // Seed device_users.json for machine-only user 46 -> "Harsh" and 47 -> "Vishal Kumar"
        var orgDir = Path.Combine(_tempRoot, "App_Data", "Biometric", $"org_{adminId}");
        Directory.CreateDirectory(orgDir);
        await File.WriteAllTextAsync(
            Path.Combine(orgDir, "device_users.json"),
            """
            [
              { "userId": "46", "cardNo": "00000046", "name": "Harsh" },
              { "userId": "47", "cardNo": "00000047", "name": "Vishal Kumar" }
            ]
            """);

        // Push punches for:
        // - SQL-matched employee "1" ("001" Alok Kumar) on 2026-12-10
        // - Unmatched machine user "46" (Harsh) on 2026-12-10 (09:30 -> 18:15)
        // - Unmatched machine user "47" (Vishal Kumar) on 2026-12-11 (10:00 -> 13:05 OUT)
        await bioService.SaveIncomingPunchesAsync(adminId, new List<BiometricIncomingPunch>
        {
            new() { UserId = "1", PunchTime = "2026-12-10 09:15:00", Inout = "IN", SerialNo = "SN-HIST-1" },
            new() { UserId = "1", PunchTime = "2026-12-10 18:05:00", Inout = "OUT", SerialNo = "SN-HIST-1" },
            new() { UserId = "46", PunchTime = "2026-12-10 09:30:00", Inout = "IN", SerialNo = "SN-HIST-1" },
            new() { UserId = "46", PunchTime = "2026-12-10 18:15:00", Inout = "IN", SerialNo = "SN-HIST-1" },
            new() { UserId = "47", PunchTime = "2026-12-11 10:00:00", Inout = "IN", SerialNo = "SN-HIST-1" },
            new() { UserId = "47", PunchTime = "2026-12-11 13:05:00", Inout = "OUT", SerialNo = "SN-HIST-1" }
        }, "SN-HIST-1", "", "192.168.29.158", sp);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var uow = new UnitOfWork(db);
            var attSvc = new AttendanceService(uow, nowTime);
            var empSvc = new EmployeeService(uow);

            // Add a second Present day for Alok so TotalCount (4 logs) != PresentCount (3 distinct employees)
            db.Attendances.Add(new Attendance
            {
                EmployeeId = sqlEmpId,
                AttendanceDate = new DateTime(2026, 12, 11),
                Status = DomainStatusNames.AttendancePresent,
                CheckIn = new TimeSpan(9, 20, 0),
                CheckInSource = DomainStatusNames.SourceBiometric,
                PunchSource = DomainStatusNames.SourceBiometric
            });
            await db.SaveChangesAsync();

            var ctrl = new AttendanceController(attSvc, empSvc, db, null, nowTime, null, bioService, sp);
            ctrl.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, adminId.ToString()),
                        new Claim(ClaimTypes.Email, "admin.biohist@test.local"),
                        new Claim(ClaimTypes.Role, DomainStatusNames.RoleAdmin),
                        new Claim("OrgId", adminId.ToString())
                    }, "TestAuth"))
                }
            };

            var viewRes = Assert.IsType<ViewResult>(await ctrl.Index(date: null, month: 12, year: 2026, search: null, status: null));
            var rows = Assert.IsAssignableFrom<IEnumerable<Attendance>>(viewRes.Model).ToList();

            Assert.Equal(4, rows.Count);
            Assert.Equal(4, (int)ctrl.ViewBag.TotalCount);
            Assert.Equal(3, (int)ctrl.ViewBag.PresentCount); // 3 distinct present employees across 4 logs
            Assert.All(rows, r => Assert.Equal(DomainStatusNames.SourceBiometric, r.PunchSource));

            var alok = rows.First(r => r.Employee?.EmployeeSerialNumber == "001" && r.AttendanceDate == new DateTime(2026, 12, 10));
            Assert.True(alok.Id > 0);
            Assert.Equal("Alok Kumar", alok.Employee!.FullName);
            Assert.Equal(new TimeSpan(9, 15, 0), alok.CheckIn);
            Assert.Equal(new TimeSpan(18, 5, 0), alok.CheckOut);

            var harsh = rows.First(r => r.Employee?.EmployeeSerialNumber == "46");
            Assert.Equal("Harsh", harsh.Employee!.FullName.Trim());
            Assert.Equal(new DateTime(2026, 12, 10), harsh.AttendanceDate);
            Assert.Equal(new TimeSpan(9, 30, 0), harsh.CheckIn);
            Assert.Equal(new TimeSpan(18, 15, 0), harsh.CheckOut);

            var vishal = rows.First(r => r.Employee?.EmployeeSerialNumber == "47");
            Assert.Equal("Vishal Kumar", vishal.Employee!.FullName);
            Assert.Equal(new DateTime(2026, 12, 11), vishal.AttendanceDate);
            Assert.Equal(new TimeSpan(10, 0, 0), vishal.CheckIn);
            Assert.Equal(new TimeSpan(13, 5, 0), vishal.CheckOut);

            // Search filter works on biometric records by Name and EmployeeSerialNumber instead of EmployeeCode
            var searchRes = Assert.IsType<ViewResult>(await ctrl.Index(date: null, month: 12, year: 2026, search: "Harsh", status: null));
            var filtered = Assert.IsAssignableFrom<IEnumerable<Attendance>>(searchRes.Model).ToList();
            Assert.Single(filtered);
            Assert.Equal("46", filtered[0].Employee!.EmployeeSerialNumber);

            var searchBySerial = Assert.IsType<ViewResult>(await ctrl.Index(date: null, month: 12, year: 2026, search: "001", status: null));
            var bySerialRows = Assert.IsAssignableFrom<IEnumerable<Attendance>>(searchBySerial.Model).ToList();
            Assert.Equal(2, bySerialRows.Count);
            Assert.All(bySerialRows, r => Assert.Equal("001", r.Employee!.EmployeeSerialNumber));

            var searchByEmpCode = Assert.IsType<ViewResult>(await ctrl.Index(date: null, month: 12, year: 2026, search: "EMP-001", status: null));
            var byEmpCodeRows = Assert.IsAssignableFrom<IEnumerable<Attendance>>(searchByEmpCode.Model).ToList();
            Assert.Empty(byEmpCodeRows);

            // Employee role only sees their own attendance, never unmatched machine logs
            ctrl.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "999"),
                new Claim(ClaimTypes.Email, "alok@test.local"),
                new Claim(ClaimTypes.Role, DomainStatusNames.RoleEmployee),
                new Claim("OrgId", adminId.ToString())
            }, "TestAuth"));
            var empViewRes = Assert.IsType<ViewResult>(await ctrl.Index(date: null, month: 12, year: 2026, search: null, status: null));
            var empRows = Assert.IsAssignableFrom<IEnumerable<Attendance>>(empViewRes.Model).ToList();
            Assert.Equal(2, empRows.Count);
            Assert.All(empRows, r => Assert.Equal(sqlEmpId, r.EmployeeId));
            Assert.Equal(2, (int)ctrl.ViewBag.PresentCount);
        }
    }

    [Fact]
    public async Task BiometricPunch_StartsWebTimer_And_AutoChecksOutAt11PmIst_FromLastUpdatedOutTime()
    {
        var dbName = "BioWebAutoOut_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int adminId, bioEmpId, webEmpId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = TestDbFactory.CreateUser("admin.autoout@test.local", DomainStatusNames.RoleAdmin);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
            adminId = admin.Id;

            var bioEmp = new Employee
            {
                EmployeeCode = "EMP-201",
                EmployeeSerialNumber = "201",
                FirstName = "Karan",
                LastName = "Mehta",
                Email = "karan@test.local",
                Department = "Engineering",
                Designation = "Dev",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            var webEmp = new Employee
            {
                EmployeeCode = "EMP-202",
                EmployeeSerialNumber = "202",
                FirstName = "Pooja",
                LastName = "Rao",
                Email = "pooja@test.local",
                Department = "HR",
                Designation = "Exec",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            db.Employees.AddRange(bioEmp, webEmp);
            await db.SaveChangesAsync();
            bioEmpId = bioEmp.Id;
            webEmpId = webEmp.Id;

            // Web-punched employee forgot to punch out, but worked on Desktop App until 20:42:15
            db.Attendances.Add(new Attendance
            {
                EmployeeId = webEmpId,
                AttendanceDate = new DateTime(2026, 12, 11),
                Status = DomainStatusNames.AttendancePresent,
                CheckIn = new TimeSpan(10, 0, 0),
                CheckInSource = DomainStatusNames.SourceWebPortal,
                PunchSource = DomainStatusNames.SourceWebPortal
            });
            db.DesktopWorkLogs.Add(new HRAttendanceMVC.Domain.Entities.DesktopWorkLog
            {
                OrganizationId = adminId,
                EmployeeId = webEmpId,
                WorkDate = new DateTime(2026, 12, 11),
                FirstLoginTime = new TimeSpan(10, 5, 0),
                LastActivityTime = new TimeSpan(20, 42, 15),
                CurrentState = "LoggedOut",
                ActiveSeconds = 25000,
                BreakSeconds = 1200,
                IdleSeconds = 300,
                LastEventUtc = DateTime.UtcNow,
                LastDeviceName = "WIN-POOJAPC"
            });
            await db.SaveChangesAsync();
        }

        // 1. Mid-day (14:00 IST = 08:30 UTC): biometric punch starts Web TodayPunchStatus timer
        var midTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 8, 30, 0, TimeSpan.Zero));
        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        var midBioSvc = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, midTime);

        await midBioSvc.SaveOrUpdateMachineAsync(adminId, new BiometricMachineRequest
        {
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "SN-AUTO-1",
            Location = "Main"
        }, sp);

        await midBioSvc.SaveIncomingPunchesAsync(adminId, new List<BiometricIncomingPunch>
        {
            new() { UserId = "201", PunchTime = "2026-12-11 09:40:00", Inout = "IN", SerialNo = "SN-AUTO-1" },
            new() { UserId = "201", PunchTime = "2026-12-11 19:25:00", Inout = "OUT", SerialNo = "SN-AUTO-1" }
        }, "SN-AUTO-1", "", "192.168.1.10", sp);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var uow = new UnitOfWork(db);
            var ctrl = new AttendanceController(new AttendanceService(uow, midTime), new EmployeeService(uow), db, null, midTime, null, midBioSvc, sp);
            ctrl.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, "501"),
                        new Claim(ClaimTypes.Email, "karan@test.local"),
                        new Claim(ClaimTypes.Role, DomainStatusNames.RoleEmployee),
                        new Claim("OrgId", adminId.ToString())
                    }, "TestAuth"))
                }
            };

            var statusJson = Assert.IsType<JsonResult>(await ctrl.TodayPunchStatus());
            var json = System.Text.Json.JsonSerializer.Serialize(statusJson.Value);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Assert.True(doc.RootElement.GetProperty("isPunchedIn").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("isPunchedOut").GetBoolean());
            Assert.Equal("09:40:00", doc.RootElement.GetProperty("checkInRaw").GetString());

            // HR DesktopActivity view also works and lists Pooja's DesktopWorkLog
            ctrl.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, adminId.ToString()),
                new Claim(ClaimTypes.Email, "admin.autoout@test.local"),
                new Claim(ClaimTypes.Role, DomainStatusNames.RoleAdmin),
                new Claim("OrgId", adminId.ToString())
            }, "TestAuth"));
            var desktopView = Assert.IsType<ViewResult>(await ctrl.DesktopActivity(new DateTime(2026, 12, 11)));
            var desktopRows = Assert.IsAssignableFrom<IEnumerable<HRAttendanceMVC.Models.DesktopActivityRowViewModel>>(desktopView.Model).ToList();
            var poojaRow = desktopRows.First(r => r.EmployeeId == webEmpId);
            Assert.True(poojaRow.HasDesktopLog);
            Assert.Equal(25000, poojaRow.ActiveSeconds);
        }

        // 2. Before 11:00 PM IST (22:45 IST = 17:15 UTC): auto-checkout must NOT fire yet
        var preCutoffTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 17, 15, 0, TimeSpan.Zero));
        var preCutoffSvc = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, preCutoffTime);
        Assert.Equal(0, await preCutoffSvc.AutoCheckOutOpenAttendancesAtCutoffAsync(sp));

        // 3. At 11:05 PM IST (23:05 IST = 17:35 UTC): auto-checkout fills CheckOut from last updated out/activity time
        var cutoffTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 17, 35, 0, TimeSpan.Zero));
        var cutoffSvc = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, cutoffTime);
        var autoCount = await cutoffSvc.AutoCheckOutOpenAttendancesAtCutoffAsync(sp);
        Assert.Equal(2, autoCount);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bioAtt = await db.Attendances.FirstAsync(a => a.EmployeeId == bioEmpId && a.AttendanceDate == new DateTime(2026, 12, 11));
            var webAtt = await db.Attendances.FirstAsync(a => a.EmployeeId == webEmpId && a.AttendanceDate == new DateTime(2026, 12, 11));

            Assert.Equal(new TimeSpan(19, 25, 0), bioAtt.CheckOut);
            Assert.Equal(new TimeSpan(20, 42, 15), webAtt.CheckOut);
            Assert.Equal(DomainStatusNames.SourceHybrid, webAtt.PunchSource);
        }
    }

    [Fact]
    public async Task BiometricPushController_BridgeEndpoints_RequireValidKey_AndSyncPrivateLanMachine()
    {
        var dbName = "BioBridge_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int adminId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = TestDbFactory.CreateUser("admin.bridge@test.local", DomainStatusNames.RoleAdmin);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
            adminId = admin.Id;

            db.Employees.Add(new Employee
            {
                EmployeeCode = "EMP-301",
                EmployeeSerialNumber = "301",
                FirstName = "Riya",
                LastName = "Verma",
                Email = "riya@test.local",
                Department = "Ops",
                Designation = "Lead",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        // Empty temp ContentRootPath has no BiometricSdk/pull_fk.ps1 (simulates cloud host)
        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        var midDay = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 5, 0, 0, TimeSpan.Zero)); // 10:30 IST
        var service = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, midDay);

        // Register machine with private LAN IP
        var saveRes = await service.SaveOrUpdateMachineAsync(adminId, new BiometricMachineRequest
        {
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "RSS1800022061092",
            Ip = "192.168.29.158",
            Location = "Noida"
        }, sp);
        Assert.True(saveRes.Ok);
        Assert.NotNull(saveRes.Machine);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BiometricAuth:ApiKey"] = "TestBridgeKey-123"
            })
            .Build();

        var ctrl = new BiometricPushController(service, sp, config);

        // Missing or wrong key -> 401
        ctrl.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        Assert.IsType<UnauthorizedObjectResult>(ctrl.BridgeGetMachines());

        var badKeyCtx = new DefaultHttpContext();
        badKeyCtx.Request.Headers["X-Biometric-Key"] = "WrongKey";
        ctrl.ControllerContext = new ControllerContext { HttpContext = badKeyCtx };
        Assert.IsType<UnauthorizedObjectResult>(await ctrl.BridgeSync(new BiometricBridgeSyncRequest()));

        // Valid key -> returns registered machine
        var goodCtx = new DefaultHttpContext();
        goodCtx.Request.Headers["X-Biometric-Key"] = "TestBridgeKey-123";
        ctrl.ControllerContext = new ControllerContext { HttpContext = goodCtx };
        var getRes = Assert.IsType<OkObjectResult>(ctrl.BridgeGetMachines());
        var getJson = System.Text.Json.JsonSerializer.Serialize(getRes.Value);
        Assert.Contains("RSS1800022061092", getJson);

        // Bridge sync -> marks Online (Sync Bridge) and records punch into Attendance
        var syncRes = Assert.IsType<OkObjectResult>(await ctrl.BridgeSync(new BiometricBridgeSyncRequest
        {
            OrgId = adminId,
            MachineId = saveRes.Machine.Id,
            SerialNo = "RSS1800022061092",
            Connected = true,
            Users = new List<BiometricBridgeUserDto>
            {
                new() { UserId = "301", CardNo = "00000301", Name = "Riya Verma" }
            },
            Punches = new List<BiometricBridgePunchDto>
            {
                new() { UserId = "301", PunchTime = "2026-12-14 09:45:00", Inout = "IN" }
            }
        }));
        var syncJson = System.Text.Json.JsonSerializer.Serialize(syncRes.Value);
        Assert.Contains("Online (Sync Bridge)", syncJson);

        // Cloud background poll must preserve Online (Sync Bridge) while heartbeat is fresh
        await service.PollAllLanMachinesAsync(sp, CancellationToken.None);
        var machinesAfterPoll = service.GetMachines(adminId);
        Assert.Equal("Online (Sync Bridge)", machinesAfterPoll[0].LastStatus);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var att = await db.Attendances.FirstOrDefaultAsync(a => a.AttendanceDate == new DateTime(2026, 12, 14));
            Assert.NotNull(att);
            Assert.Equal(new TimeSpan(9, 45, 0), att!.CheckIn);
            Assert.Null(att.CheckOut);
        }
    }

    [Fact]
    public async Task AttendanceModeToggles_AdminAndHrCanToggle_WebPunchAndBiometricEnforcementWorks()
    {
        var dbName = "ModeToggles_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int adminId, hrId, empId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = TestDbFactory.CreateUser("admin.modes@test.local", DomainStatusNames.RoleAdmin);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
            adminId = admin.Id;

            var hr = TestDbFactory.CreateUser("hr.modes@test.local", DomainStatusNames.RoleHR);
            hr.OrganizationAdminId = adminId;
            hr.CreatedByUserId = adminId;
            db.Users.Add(hr);
            await db.SaveChangesAsync();
            hrId = hr.Id;

            var emp = new Employee
            {
                EmployeeCode = "EMP-401",
                EmployeeSerialNumber = "401",
                FirstName = "Neha",
                LastName = "Singh",
                Email = "neha@test.local",
                Department = "Sales",
                Designation = "Exec",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            db.Employees.Add(emp);
            await db.SaveChangesAsync();
            empId = emp.Id;
        }

        // Verify [Authorize(Roles = "Admin,HR")] protects ToggleEmployeeAttendanceMode
        var toggleMethod = typeof(AttendanceController).GetMethod(nameof(AttendanceController.ToggleEmployeeAttendanceMode));
        var toggleAuth = toggleMethod?.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(toggleAuth);
        Assert.Equal("Admin,HR", toggleAuth!.Roles);

        var fixedTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 5, 0, 0, TimeSpan.Zero)); // 10:30 IST
        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        var bioSvc = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, fixedTime);

        await bioSvc.SaveOrUpdateMachineAsync(adminId, new BiometricMachineRequest
        {
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "SN-TOGGLE-1",
            Location = "Noida"
        }, sp);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var uow = new UnitOfWork(db);
            var ctrl = new AttendanceController(new AttendanceService(uow, fixedTime), new EmployeeService(uow), db, null, fixedTime, null, bioSvc, sp);

            // 1. HR disables Web Portal Punch In/Out and Biometric Machine
            var hrCtx = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, hrId.ToString()),
                    new Claim(ClaimTypes.Email, "hr.modes@test.local"),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleHR),
                    new Claim("OrgId", adminId.ToString())
                }, "TestAuth"))
            };
            hrCtx.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
            ctrl.ControllerContext = new ControllerContext { HttpContext = hrCtx };

            var webOff = Assert.IsType<JsonResult>(await ctrl.ToggleEmployeeAttendanceMode("web", false));
            Assert.Contains("\"allowWebPunch\":false", System.Text.Json.JsonSerializer.Serialize(webOff.Value));

            var bioOff = Assert.IsType<JsonResult>(await ctrl.ToggleEmployeeAttendanceMode("biometric", false));
            Assert.Contains("\"allowBiometric\":false", System.Text.Json.JsonSerializer.Serialize(bioOff.Value));

            // 2. Employee is blocked from Web Portal PunchIn while Web Punch is disabled
            var empCtx = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "901"),
                    new Claim(ClaimTypes.Email, "neha@test.local"),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleEmployee),
                    new Claim("OrgId", adminId.ToString())
                }, "TestAuth"))
            };
            empCtx.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
            ctrl.ControllerContext = new ControllerContext { HttpContext = empCtx };

            var punchRes = Assert.IsType<JsonResult>(await ctrl.PunchIn("Office", null));
            var punchJson = System.Text.Json.JsonSerializer.Serialize(punchRes.Value);
            Assert.Contains("\"success\":false", punchJson);
            Assert.Contains("disabled by Admin/HR", punchJson);

            var statusRes = Assert.IsType<JsonResult>(await ctrl.TodayPunchStatus());
            Assert.Contains("\"allowWebPunch\":false", System.Text.Json.JsonSerializer.Serialize(statusRes.Value));

            // 3. Biometric punches do NOT sync into SQL Attendances while Biometric toggle is OFF
            await bioSvc.SaveIncomingPunchesAsync(adminId, new List<BiometricIncomingPunch>
            {
                new() { UserId = "401", PunchTime = "2026-12-14 09:30:00", Inout = "IN", SerialNo = "SN-TOGGLE-1" }
            }, "SN-TOGGLE-1", "", "192.168.1.5", sp);

            Assert.Null(await db.Attendances.FirstOrDefaultAsync(a => a.EmployeeId == empId && a.AttendanceDate == new DateTime(2026, 12, 14)));

            // 4. Admin turns both toggles back ON -> Biometric syncs and Employee Web Punch works
            var adminCtx = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, adminId.ToString()),
                    new Claim(ClaimTypes.Email, "admin.modes@test.local"),
                    new Claim(ClaimTypes.Role, DomainStatusNames.RoleAdmin),
                    new Claim("OrgId", adminId.ToString())
                }, "TestAuth"))
            };
            adminCtx.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
            ctrl.ControllerContext = new ControllerContext { HttpContext = adminCtx };

            await ctrl.ToggleEmployeeAttendanceMode("biometric", true);
            await ctrl.ToggleEmployeeAttendanceMode("web", true);

            await bioSvc.SyncOrgPendingToAttendanceDbAsync(adminId, sp);
            var syncedAtt = await db.Attendances.FirstOrDefaultAsync(a => a.EmployeeId == empId && a.AttendanceDate == new DateTime(2026, 12, 14));
            Assert.NotNull(syncedAtt);
            Assert.Equal(new TimeSpan(9, 30, 0), syncedAtt!.CheckIn);

            ctrl.ControllerContext = new ControllerContext { HttpContext = empCtx };
            var statusAfter = Assert.IsType<JsonResult>(await ctrl.TodayPunchStatus());
            Assert.Contains("\"allowWebPunch\":true", System.Text.Json.JsonSerializer.Serialize(statusAfter.Value));
        }
    }

    [Fact]
    public async Task BiometricFirstPunch_MatchesTrailingCodeOrFirstName_OverridesLaterWebCheckIn_AndStartsPortalTimer()
    {
        var dbName = "BioFirstMatch_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int adminId, empTrailingId, empFirstNameId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = TestDbFactory.CreateUser("admin.firstmatch@test.local", DomainStatusNames.RoleAdmin);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
            adminId = admin.Id;

            var emp1 = new Employee
            {
                EmployeeCode = "EMP045",
                EmployeeSerialNumber = "45",
                FirstName = "Rajni",
                LastName = "Ray",
                Email = "rajni@test.local",
                Department = "Ops",
                Designation = "Lead",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            var emp2 = new Employee
            {
                EmployeeCode = "EMP900",
                FirstName = "Harsh",
                LastName = "Gupta",
                Email = "harsh.g@test.local",
                Department = "IT",
                Designation = "Dev",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            db.Employees.AddRange(emp1, emp2);
            await db.SaveChangesAsync();
            empTrailingId = emp1.Id;
            empFirstNameId = emp2.Id;

            // Simulate employee Rajni accidentally clicking Web Portal at 11:15 AM before biometric punch at 10:45 AM synced
            db.Attendances.Add(new Attendance
            {
                EmployeeId = empTrailingId,
                AttendanceDate = new DateTime(2026, 12, 14),
                Status = DomainStatusNames.AttendancePresent,
                CheckIn = new TimeSpan(11, 15, 0),
                CheckInSource = DomainStatusNames.SourceWebPortal,
                PunchSource = DomainStatusNames.SourceWebPortal
            });
            await db.SaveChangesAsync();
        }

        var nowTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero)); // 14:30 IST
        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        var bioSvc = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, nowTime);

        await bioSvc.SaveOrUpdateMachineAsync(adminId, new BiometricMachineRequest
        {
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "SN-FIRST-1",
            Location = "Noida"
        }, sp);

        var orgDir = Path.Combine(_tempRoot, "App_Data", "Biometric", $"org_{adminId}");
        await File.WriteAllTextAsync(
            Path.Combine(orgDir, "device_users.json"),
            """
            [
              { "userId": "46", "cardNo": "00000046", "name": "Harsh" }
            ]
            """);

        await bioSvc.SaveIncomingPunchesAsync(adminId, new List<BiometricIncomingPunch>
        {
            new() { UserId = "45", PunchTime = "2026-12-14 10:45:22", Inout = "IN", SerialNo = "SN-FIRST-1" },
            new() { UserId = "45", PunchTime = "2026-12-14 14:24:58", Inout = "OUT", SerialNo = "SN-FIRST-1" },
            new() { UserId = "46", PunchTime = "2026-12-14 10:08:00", Inout = "IN", SerialNo = "SN-FIRST-1" }
        }, "SN-FIRST-1", "", "192.168.29.158", sp);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var att1 = await db.Attendances.FirstOrDefaultAsync(a => a.EmployeeId == empTrailingId && a.AttendanceDate == new DateTime(2026, 12, 14));
            var att2 = await db.Attendances.FirstOrDefaultAsync(a => a.EmployeeId == empFirstNameId && a.AttendanceDate == new DateTime(2026, 12, 14));

            Assert.NotNull(att1);
            Assert.Equal(new TimeSpan(10, 45, 22), att1!.CheckIn); // Earlier biometric first punch wins
            Assert.Null(att1.CheckOut); // Live work timer stays running during workday

            Assert.NotNull(att2);
            Assert.Equal(new TimeSpan(10, 8, 0), att2!.CheckIn); // Unique FirstName "Harsh" matched "Harsh Gupta"
            Assert.Null(att2.CheckOut);

            // Employee with missing OrgId claim (falls back via Employee.HrUserId) gets TodayPunchStatus started
            var uow = new UnitOfWork(db);
            var ctrl = new AttendanceController(new AttendanceService(uow, nowTime), new EmployeeService(uow), db, null, nowTime, null, bioSvc, sp);
            ctrl.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, "999"),
                        new Claim(ClaimTypes.Email, "harsh.g@test.local"),
                        new Claim(ClaimTypes.Role, DomainStatusNames.RoleEmployee)
                    }, "TestAuth"))
                }
            };

            var statusRes = Assert.IsType<JsonResult>(await ctrl.TodayPunchStatus());
            var json = System.Text.Json.JsonSerializer.Serialize(statusRes.Value);
            Assert.Contains("\"isPunchedIn\":true", json);
            Assert.Contains("\"isPunchedOut\":false", json);
            Assert.Contains("\"checkInRaw\":\"10:08:00\"", json);
        }
    }

    [Fact]
    public async Task BiometricPunch_RequiresMatchingSerialAndName_DoesNotCrossAssignMismatchedEmployee_AndHealsStaleRow()
    {
        var dbName = "BioSerialName_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int adminId, anjuId, sarojId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = TestDbFactory.CreateUser("admin.sername@test.local", DomainStatusNames.RoleAdmin);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
            adminId = admin.Id;

            // Anju holds serial 00000002 in HR portal, but Saroj is the actual user 2 on the biometric machine
            var anju = new Employee
            {
                EmployeeCode = "EMP-ANJU",
                EmployeeSerialNumber = "00000002",
                FirstName = "Anju",
                LastName = "Monga",
                Email = "anju@test.local",
                Department = "Sales",
                Designation = "Exec",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            var saroj = new Employee
            {
                EmployeeCode = "EMP-SAROJ",
                EmployeeSerialNumber = "00000002",
                FirstName = "Saroj",
                LastName = "Devi",
                Email = "saroj@test.local",
                Department = "HR",
                Designation = "Exec",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            db.Employees.AddRange(anju, saroj);
            await db.SaveChangesAsync();
            anjuId = anju.Id;
            sarojId = saroj.Id;

            // Stale auto-synced row previously misattributed to Anju
            db.Attendances.Add(new Attendance
            {
                EmployeeId = anjuId,
                AttendanceDate = new DateTime(2026, 12, 15),
                Status = DomainStatusNames.AttendancePresent,
                CheckIn = new TimeSpan(10, 47, 0),
                CheckInSource = DomainStatusNames.SourceBiometric,
                PunchSource = DomainStatusNames.SourceBiometric,
                DeviceId = "Office Bio (SN-SER-1)",
                Remarks = "Realtime Biometric Punch"
            });
            await db.SaveChangesAsync();
        }

        var nowTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 11, 0, 0, TimeSpan.Zero));
        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        var bioSvc = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, nowTime);

        await bioSvc.SaveOrUpdateMachineAsync(adminId, new BiometricMachineRequest
        {
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "SN-SER-1",
            Location = "Noida",
            Name = "Office Bio"
        }, sp);

        var orgDir = Path.Combine(_tempRoot, "App_Data", "Biometric", $"org_{adminId}");
        await File.WriteAllTextAsync(
            Path.Combine(orgDir, "device_users.json"),
            """
            [
              { "userId": "2", "cardNo": "00000002", "name": "Saroj" }
            ]
            """);

        await bioSvc.SaveIncomingPunchesAsync(adminId, new List<BiometricIncomingPunch>
        {
            new() { UserId = "2", CardNo = "00000002", PunchTime = "2026-12-15 10:47:00", Inout = "IN", SerialNo = "SN-SER-1" }
        }, "SN-SER-1", "", "192.168.1.50", sp);

        // Also trigger SyncAndGetUnmatchedHistoryAsync as /Attendance page does
        await bioSvc.SyncAndGetUnmatchedHistoryAsync(adminId, sp, new DateTime(2022, 1, 1), 2026, 12, null);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var anjuAtt = await db.Attendances.FirstOrDefaultAsync(a => a.EmployeeId == anjuId && a.AttendanceDate == new DateTime(2026, 12, 15));
            var sarojAtt = await db.Attendances.FirstOrDefaultAsync(a => a.EmployeeId == sarojId && a.AttendanceDate == new DateTime(2026, 12, 15));

            Assert.Null(anjuAtt); // Anju was not in office and must NOT receive Saroj's punch
            Assert.NotNull(sarojAtt);
            Assert.Equal(new TimeSpan(10, 47, 0), sarojAtt!.CheckIn);
        }

        // Also check BiometricLive payload punch & employee mapping does not overwrite Saroj with Anju
        var dash = await bioSvc.BuildDashboardPayloadAsync(adminId, forceSync: false, httpPort: 5000, serviceProvider: sp);
        var punch = Assert.Single(dash.Punches);
        Assert.Contains("Saroj", punch.EmpName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Anju", punch.EmpName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SyncNow_QueuesBridgeResyncToken_AndReconcilesLatePreviousDayCheckOut()
    {
        var dbName = "BioBridgeResync_" + Guid.NewGuid().ToString("N");
        using var sp = BuildTestServices(dbName);

        int adminId, sarojId;
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = TestDbFactory.CreateUser("admin.resync@test.local", DomainStatusNames.RoleAdmin);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
            adminId = admin.Id;

            var saroj = new Employee
            {
                EmployeeCode = "EMP-023",
                EmployeeSerialNumber = "00000023",
                FirstName = "Saroj",
                LastName = "Kargeti",
                Email = "saroj.k@test.local",
                Department = "HR",
                Designation = "Exec",
                JoiningDate = new DateTime(2026, 1, 1),
                HrUserId = adminId,
                IsActive = true
            };
            db.Employees.Add(saroj);
            await db.SaveChangesAsync();
            sarojId = saroj.Id;
        }

        // Next afternoon: 2026-12-16 14:26 IST
        var nowTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 8, 56, 0, TimeSpan.Zero));
        var env = new StubWebHostEnvironment { ContentRootPath = _tempRoot };
        var bioSvc = new BiometricLiveService(env, NullLogger<BiometricLiveService>.Instance, nowTime);

        await bioSvc.SaveOrUpdateMachineAsync(adminId, new BiometricMachineRequest
        {
            Name = "Realtime RS9W",
            Brand = "Realtime",
            Model = "RS9W",
            SerialNo = "RSS1800022061092",
            Ip = "192.168.29.158",
            Port = 5005,
            Location = "Noida"
        }, sp);

        // Bridge sends morning-only punches on Dec 15 (missing 19:02:09)
        await bioSvc.ApplyBridgeSyncAsync(new BiometricBridgeSyncRequest
        {
            OrgId = adminId,
            SerialNo = "RSS1800022061092",
            Connected = true,
            Users = new List<BiometricBridgeUserDto>
            {
                new() { UserId = "23", CardNo = "00000023", Name = "Saroj Kargeti" }
            },
            Punches = new List<BiometricBridgePunchDto>
            {
                new() { UserId = "23", PunchTime = "2026-12-15 10:47:48", Inout = "OUT" },
                new() { UserId = "23", PunchTime = "2026-12-15 13:26:33", Inout = "IN" }
            }
        }, sp);

        // User clicks "Sync Now" on web -> queues ResyncToken on bridged machine
        var syncPayload = await bioSvc.SyncOrgMachinesAsync(adminId, 5000, sp);
        Assert.Contains("Bridge resync", syncPayload.SyncNote ?? "", StringComparison.OrdinalIgnoreCase);

        var bridgeMachine = Assert.Single(bioSvc.GetBridgeMachines(), m => m.OrgId == adminId);
        Assert.False(string.IsNullOrWhiteSpace(bridgeMachine.ResyncToken));

        // Bridge subsequently pushes the recovered missed 19:02:09 punch from Dec 15
        var lateSync = await bioSvc.ApplyBridgeSyncAsync(new BiometricBridgeSyncRequest
        {
            OrgId = adminId,
            SerialNo = "RSS1800022061092",
            Connected = true,
            Punches = new List<BiometricBridgePunchDto>
            {
                new() { UserId = "23", UserName = "Saroj Kargeti", PunchTime = "2026-12-15 19:02:09", Inout = "IN" }
            }
        }, sp);

        Assert.True(lateSync.Ok);
        Assert.Equal(1, lateSync.Added);

        // Force-reconcile on Sync Now also updates yesterday's CheckOut to 19:02:09 in Attendance DB
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var att = await db.Attendances.FirstOrDefaultAsync(a => a.EmployeeId == sarojId && a.AttendanceDate == new DateTime(2026, 12, 15));
            Assert.NotNull(att);
            Assert.Equal(new TimeSpan(10, 47, 48), att!.CheckIn);
            Assert.Equal(new TimeSpan(19, 2, 9), att.CheckOut);
        }
    }

    [Fact]
    public void AppDbContext_SqlServerModel_HasNoPendingModelChanges()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=(local);Database=HRAttendanceMVC;Trusted_Connection=True;TrustServerCertificate=True;")
            .Options;
        using var db = new AppDbContext(options);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
