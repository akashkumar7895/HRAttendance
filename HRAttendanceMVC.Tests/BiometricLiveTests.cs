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
                EmployeeCode = "101",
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
        // 19:00 IST on 2026-12-10 -> after DefaultShiftEnd (18:30), so end-of-day punch-out reconciliation applies
        var eodTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 13, 30, 0, TimeSpan.Zero));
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
        // 19:00 IST on 2026-12-10 -> after DefaultShiftEnd (18:30), so end-of-day punch-out reconciliation applies
        var eodTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 13, 30, 0, TimeSpan.Zero));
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

            var empA = new Employee { EmployeeCode = "10", FirstName = "Alpha", LastName = "One", Email = "a@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hrId, IsActive = true };
            var empB = new Employee { EmployeeCode = "11", FirstName = "Beta", LastName = "Two", Email = "b@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hrId, IsActive = true };
            var empC = new Employee { EmployeeCode = "12", FirstName = "Gamma", LastName = "Three", Email = "c@test.local", Department = "IT", Designation = "Dev", JoiningDate = DateTime.Today, HrUserId = hrId, IsActive = true };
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

        // 2. End of day at 18:35 IST (13:05 UTC, after 18:30 DefaultShiftEnd):
        var eodTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 13, 5, 0, TimeSpan.Zero));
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
}
