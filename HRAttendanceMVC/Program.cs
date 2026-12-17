using System.Security.Claims;
using System.Threading.RateLimiting;
using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Application.Services;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Infrastructure.Data;
using HRAttendanceMVC.Infrastructure.Repositories;
using HRAttendanceMVC.Middleware;
using HRAttendanceMVC.Services.Appraisal;
using HRAttendanceMVC.Services.Biometric;
using HRAttendanceMVC.Services.Leave;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllersWithViews();
builder.Services.AddMemoryCache();
builder.Services.AddHealthChecks();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// Rate Limiting (Brute-force, Biometric & Contact abuse protection)
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddFixedWindowLimiter("auth", limiter =>
    {
        limiter.PermitLimit = 10;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });

    options.AddFixedWindowLimiter("biometric", limiter =>
    {
        limiter.PermitLimit = 120;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });

    options.AddFixedWindowLimiter("contact", limiter =>
    {
        limiter.PermitLimit = 5;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
});

// Persist DataProtection keys across app restarts / IIS AppPool recycles so logged-in users are not signed out unexpectedly
var dataProtectionKeysPath = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "DataProtectionKeys");
Directory.CreateDirectory(dataProtectionKeysPath);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath))
    .SetApplicationName("HRAttendanceMVC")
    .SetDefaultKeyLifetime(TimeSpan.FromDays(365));

// Authentication & Hardened Cookies
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromDays(365);
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var userIdStr = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                if (!int.TryParse(userIdStr, out var userId) || userId <= 0)
                {
                    return;
                }

                try
                {
                    var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                    var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
                    var setting = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync();

                    if (user == null || user.IsBlocked || (setting?.MaintenanceMode == true && user.Role != DomainStatusNames.RoleSuperAdmin))
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                        return;
                    }

                    var currentStamp = context.Principal?.FindFirst("SecurityStamp")?.Value ?? "";
                    var userStamp = string.IsNullOrWhiteSpace(user.SecurityStamp) ? "default" : user.SecurityStamp;
                    if (!string.Equals(currentStamp, userStamp, StringComparison.Ordinal))
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                        return;
                    }

                    var currentRole = context.Principal?.FindFirst(ClaimTypes.Role)?.Value ?? "";
                    var currentPerms = context.Principal?.FindFirst("Permissions")?.Value ?? "";
                    var currentName = context.Principal?.FindFirst(ClaimTypes.Name)?.Value ?? "";
                    var currentOrgId = context.Principal?.FindFirst("OrgId")?.Value ?? "";
                    var effectivePerms = user.Permissions ?? PermissionConstants.GetDefaultPermissionsForRole(user.Role);
                    var effectiveName = user.Name ?? string.Empty;

                    string? creatorRole = null;
                    int? creatorOrgAdminId = null;
                    if (string.Equals(user.Role, DomainStatusNames.RoleHR, StringComparison.OrdinalIgnoreCase)
                        && !user.OrganizationAdminId.HasValue
                        && user.CreatedByUserId.HasValue)
                    {
                        var creator = await db.Users.AsNoTracking()
                            .Where(c => c.Id == user.CreatedByUserId.Value)
                            .Select(c => new { c.Role, c.OrganizationAdminId })
                            .FirstOrDefaultAsync();
                        creatorRole = creator?.Role;
                        creatorOrgAdminId = creator?.OrganizationAdminId;
                    }

                    var effectiveOrgId = PermissionConstants.ResolveOrganizationIdForCreator(
                        user.Role,
                        user.Id,
                        user.OrganizationAdminId,
                        user.CreatedByUserId,
                        creatorRole,
                        creatorOrgAdminId).ToString();

                    if (string.Equals(user.Role, DomainStatusNames.RoleEmployee, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(user.Email))
                    {
                        var normalizedEmail = user.Email.Trim().ToLower();
                        var empProfile = await db.Employees.AsNoTracking()
                            .FirstOrDefaultAsync(e => e.Email.ToLower() == normalizedEmail);
                        if (empProfile != null && !string.IsNullOrWhiteSpace(empProfile.FullName))
                        {
                            effectiveName = empProfile.FullName.Trim();
                        }
                    }

                    if (!string.Equals(currentRole, user.Role, StringComparison.Ordinal)
                        || !string.Equals(currentPerms, effectivePerms, StringComparison.Ordinal)
                        || !string.Equals(currentName, effectiveName, StringComparison.Ordinal)
                        || !string.Equals(currentOrgId, effectiveOrgId, StringComparison.Ordinal))
                    {
                        var claims = new List<Claim>
                        {
                            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                            new Claim(ClaimTypes.Name, effectiveName),
                            new Claim(ClaimTypes.Email, user.Email ?? string.Empty),
                            new Claim(ClaimTypes.Role, user.Role),
                            new Claim("Permissions", effectivePerms),
                            new Claim("CompanyName", user.CompanyName ?? string.Empty),
                            new Claim("OrgId", effectiveOrgId),
                            new Claim("SecurityStamp", userStamp)
                        };
                        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
                        context.ReplacePrincipal(new ClaimsPrincipal(identity));
                        context.ShouldRenew = true;
                    }
                }
                catch (Exception ex)
                {
                    var logger = context.HttpContext.RequestServices.GetService<ILogger<Program>>();
                    logger?.LogWarning(ex, "Principal validation transient error for user {UserId}", userId);
                }
            }
        };
    });

// Repositories & Unit of Work
builder.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
builder.Services.AddScoped<IEmployeeRepository, EmployeeRepository>();
builder.Services.AddScoped<IAttendanceRepository, AttendanceRepository>();
builder.Services.AddScoped<ILeaveRequestRepository, LeaveRequestRepository>();
builder.Services.AddScoped<ILeaveTypeRepository, LeaveTypeRepository>();
builder.Services.AddScoped<ILeaveBalanceRepository, LeaveBalanceRepository>();
builder.Services.AddScoped<IPayrollRepository, PayrollRepository>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IContactRepository, ContactRepository>();
builder.Services.AddScoped<ISystemSettingRepository, SystemSettingRepository>();
builder.Services.AddScoped<IAuditLogRepository, AuditLogRepository>();
builder.Services.AddScoped<IHrInvitationRepository, HrInvitationRepository>();
builder.Services.AddScoped<IAppraisalNotificationRepository, AppraisalNotificationRepository>();
builder.Services.AddScoped<IPerformanceAppraisalRepository, PerformanceAppraisalRepository>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();

// Application Services
builder.Services.AddScoped<IEmployeeService, EmployeeService>();
builder.Services.AddScoped<IAttendanceService, AttendanceService>();
builder.Services.AddScoped<ILeaveRequestService, LeaveRequestService>();
builder.Services.AddScoped<ILeaveTypeService, LeaveTypeService>();
builder.Services.AddScoped<ILeaveBalanceService, LeaveBalanceService>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IContactService, ContactService>();
builder.Services.AddScoped<IPayrollService, PayrollService>();
builder.Services.AddScoped<ISystemSettingService, SystemSettingService>();
builder.Services.AddScoped<IAuditLogService, AuditLogService>();
builder.Services.AddScoped<IHrInvitationService, HrInvitationService>();
builder.Services.AddScoped<IAppraisalNotificationService, AppraisalNotificationService>();
builder.Services.AddScoped<IPerformanceAppraisalService, PerformanceAppraisalService>();

// Biometric Live Sync & Automatic Appraisal Services
builder.Services.AddSingleton<BiometricLiveService>();
builder.Services.AddHostedService<BiometricLanSyncHostedService>();
builder.Services.AddHostedService<AppraisalNotificationHostedService>();
builder.Services.AddHostedService<LeaveAccrualHostedService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Skip HTTPS redirection for direct biometric hardware push routes (many devices only support plain HTTP)
app.UseWhen(
    ctx => !ctx.Request.Path.StartsWithSegments("/iclock", StringComparison.OrdinalIgnoreCase)
        && !ctx.Request.Path.StartsWithSegments("/Standard", StringComparison.OrdinalIgnoreCase)
        && !ctx.Request.Path.StartsWithSegments("/api/push", StringComparison.OrdinalIgnoreCase)
        && !ctx.Request.Path.StartsWithSegments("/api/biometric-live/push", StringComparison.OrdinalIgnoreCase),
    branch => branch.UseHttpsRedirection());
app.UseStaticFiles();
app.UseRouting();

app.UseMiddleware<RequestTimingMiddleware>();
app.UseRateLimiter();
app.UseWebSockets();
app.Use(async (context, next) =>
{
    if (context.WebSockets.IsWebSocketRequest)
    {
        var bioService = context.RequestServices.GetRequiredService<BiometricLiveService>();
        var remoteIp = (context.Connection.RemoteIpAddress?.ToString() ?? "").Replace("::ffff:", "");
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        bioService.LogPacket("WebSocket Machine", $"Connected on HTTP port from {remoteIp}");
        var buffer = new byte[64 * 1024];
        string connSn = "";

        while (ws.State == System.Net.WebSockets.WebSocketState.Open)
        {
            var msgStream = new MemoryStream();
            System.Net.WebSockets.WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, context.RequestAborted);
                if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                {
                    await ws.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "Closing", context.RequestAborted);
                    return;
                }
                msgStream.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            var text = System.Text.Encoding.UTF8.GetString(msgStream.ToArray());
            if (string.IsNullOrWhiteSpace(text)) continue;

            bioService.LogPacket("WebSocket Data", $"From {remoteIp}", text);
            string replyJson = System.Text.Json.JsonSerializer.Serialize(new { ret = "ok", result = false });
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.TryGetProperty("sn", out var snEl)) connSn = snEl.ToString();
                var cmd = root.TryGetProperty("cmd", out var cmdEl) ? cmdEl.ToString()
                    : (root.TryGetProperty("request_code", out var rcEl) ? rcEl.ToString() : "");
                var tok = root.TryGetProperty("token", out var tokEl) ? tokEl.ToString() : "";

                var (orgId, authMachine) = await bioService.FindMachineAcrossAllOrgsAsync(connSn, tok);
                var nowStr = TimeHelper.Now.ToString("yyyy-MM-dd HH:mm:ss");

                if (cmd == "reg")
                {
                    if (authMachine == null)
                    {
                        bioService.RecordPendingDevice(connSn, remoteIp, "Realtime WebSocket");
                        bioService.LogPacket("Blocked WS Register", $"Unregistered SN={(string.IsNullOrEmpty(connSn) ? "empty" : connSn)} from {remoteIp}");
                        replyJson = System.Text.Json.JsonSerializer.Serialize(new { ret = "reg", result = false, reason = "Register machine in Setup first" });
                    }
                    else
                    {
                        await bioService.MarkAdmsHeartbeatAsync(orgId, connSn);
                        replyJson = System.Text.Json.JsonSerializer.Serialize(new { ret = "reg", result = true, cloudtime = nowStr });
                    }
                }
                else if (cmd is "sendlog" or "realtime_glog")
                {
                    var items = BiometricLiveService.ParseFlexiblePayload(text, connSn, remoteIp, "WebSocket Machine", tok);
                    if (authMachine != null && orgId > 0)
                    {
                        var saved = await bioService.SaveIncomingPunchesAsync(orgId, items, connSn, tok, remoteIp, app.Services);
                        replyJson = System.Text.Json.JsonSerializer.Serialize(new { ret = cmd, result = saved.Blocked == 0, count = saved.Added, cloudtime = nowStr });
                    }
                    else
                    {
                        bioService.RecordPendingDevice(connSn, remoteIp, "Realtime WebSocket");
                        replyJson = System.Text.Json.JsonSerializer.Serialize(new { ret = cmd, result = false, count = 0, cloudtime = nowStr });
                    }
                }
                else
                {
                    var items = BiometricLiveService.ParseFlexiblePayload(text, connSn, remoteIp, "WebSocket Machine", tok);
                    if (items.Count > 0 && authMachine != null && orgId > 0)
                    {
                        await bioService.SaveIncomingPunchesAsync(orgId, items, connSn, tok, remoteIp, app.Services);
                    }
                    replyJson = System.Text.Json.JsonSerializer.Serialize(new { ret = string.IsNullOrEmpty(cmd) ? "ok" : cmd, result = authMachine != null });
                }
            }
            catch
            {
                var items = BiometricLiveService.ParseFlexiblePayload(text, connSn, remoteIp, "WebSocket Machine");
                if (items.Count > 0)
                {
                    var (orgId, authMachine) = await bioService.FindMachineAcrossAllOrgsAsync(connSn, "");
                    if (authMachine != null && orgId > 0)
                        await bioService.SaveIncomingPunchesAsync(orgId, items, connSn, "", remoteIp, app.Services);
                }
            }

            var replyBytes = System.Text.Encoding.UTF8.GetBytes(replyJson);
            await ws.SendAsync(replyBytes, System.Net.WebSockets.WebSocketMessageType.Text, true, context.RequestAborted);
        }
        return;
    }

    await next();
});
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health");
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Dashboard}/{action=Index}/{id?}");

// Database migration & first-time provisioning (EF Core migrations are source of truth)
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    try
    {
        db.Database.Migrate();

        if (!db.SystemSettings.Any())
        {
            db.SystemSettings.Add(new HRAttendanceMVC.Domain.Entities.SystemSetting());
            db.SaveChanges();
        }

        if (!db.Users.Any(u => u.Role == DomainStatusNames.RoleSuperAdmin))
        {
            var superAdminName = app.Configuration["SuperAdminSeed:Name"] ?? "Super Admin";
            var superAdminEmail = app.Configuration["SuperAdminSeed:Email"] ?? "superadmin@hrattendance.com";
            var superAdminPassword = app.Configuration["SuperAdminSeed:Password"] ?? "SuperAdmin@123";

            if (!db.Users.Any(u => u.Email == superAdminEmail))
            {
                db.Users.Add(new HRAttendanceMVC.Domain.Entities.User
                {
                    Name = superAdminName,
                    Email = superAdminEmail,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(superAdminPassword),
                    Role = DomainStatusNames.RoleSuperAdmin,
                    CompanyName = "System",
                    SecurityStamp = Guid.NewGuid().ToString("N")
                });
                db.SaveChanges();
            }
        }

        var adminEmail = app.Configuration["DefaultAccountsSeed:AdminEmail"] ?? "admin@hrattendance.com";
        var adminUser = db.Users.FirstOrDefault(u => u.Role == DomainStatusNames.RoleAdmin);
        if (adminUser == null && !db.Users.Any(u => u.Email == adminEmail))
        {
            var adminName = app.Configuration["DefaultAccountsSeed:AdminName"] ?? "Default Admin";
            var adminPassword = app.Configuration["DefaultAccountsSeed:AdminPassword"] ?? "Admin@123";
            var adminCompany = app.Configuration["DefaultAccountsSeed:AdminCompany"] ?? "Default Company";

            adminUser = new HRAttendanceMVC.Domain.Entities.User
            {
                Name = adminName,
                Email = adminEmail,
                CompanyName = adminCompany,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(adminPassword),
                Role = DomainStatusNames.RoleAdmin,
                Permissions = PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleAdmin),
                SecurityStamp = Guid.NewGuid().ToString("N")
            };
            db.Users.Add(adminUser);
            db.SaveChanges();
        }

        var legacyDefaultEmpEmail = (app.Configuration["DefaultAccountsSeed:EmployeeEmail"] ?? "employee@hrattendance.com").Trim().ToLowerInvariant();
        var legacyDefaultEmployees = db.Employees
            .Where(e => e.Email.ToLower() == legacyDefaultEmpEmail
                && e.FirstName == "Default"
                && e.LastName == "Employee")
            .ToList();

        if (legacyDefaultEmployees.Count > 0)
        {
            var legacyEmpIds = legacyDefaultEmployees.Select(e => e.Id).ToList();
            var legacyAtt = db.Attendances.Where(a => legacyEmpIds.Contains(a.EmployeeId)).ToList();
            if (legacyAtt.Count > 0) db.Attendances.RemoveRange(legacyAtt);

            var legacyLeaves = db.LeaveRequests.Where(l => legacyEmpIds.Contains(l.EmployeeId)).ToList();
            if (legacyLeaves.Count > 0) db.LeaveRequests.RemoveRange(legacyLeaves);

            var legacyPayrolls = db.Payrolls.Where(p => legacyEmpIds.Contains(p.EmployeeId)).ToList();
            if (legacyPayrolls.Count > 0) db.Payrolls.RemoveRange(legacyPayrolls);

            db.Employees.RemoveRange(legacyDefaultEmployees);
            db.SaveChanges();
        }

        if (!db.Employees.Any(e => e.Email.ToLower() == legacyDefaultEmpEmail))
        {
            var legacyDefaultEmpUser = db.Users
                .FirstOrDefault(u => u.Email.ToLower() == legacyDefaultEmpEmail && u.Role == DomainStatusNames.RoleEmployee);
            if (legacyDefaultEmpUser != null)
            {
                db.Users.Remove(legacyDefaultEmpUser);
                db.SaveChanges();
            }
        }

        // Normalize legacy HR organization links & employee/leave/payroll ownership safely
        var adminOrgMap = db.Users.AsNoTracking()
            .Where(u => u.Role == DomainStatusNames.RoleAdmin)
            .Select(u => new { u.Id, OrgId = u.OrganizationAdminId ?? u.Id })
            .ToDictionary(x => x.Id, x => x.OrgId);

        var hrsNeedingOrg = db.Users
            .Where(u => u.Role == DomainStatusNames.RoleHR && !u.OrganizationAdminId.HasValue && u.CreatedByUserId.HasValue)
            .ToList();
        bool orgDirty = false;
        foreach (var hr in hrsNeedingOrg)
        {
            if (hr.CreatedByUserId.HasValue && adminOrgMap.TryGetValue(hr.CreatedByUserId.Value, out var resolvedOrgId))
            {
                hr.OrganizationAdminId = resolvedOrgId;
                orgDirty = true;
            }
        }
        if (orgDirty)
        {
            db.SaveChanges();
        }

        var orgHrLinks = db.Users.AsNoTracking()
            .Where(u => u.Role == DomainStatusNames.RoleHR && u.OrganizationAdminId.HasValue && u.OrganizationAdminId.Value != u.Id)
            .Select(u => new { HrId = u.Id, OrgId = u.OrganizationAdminId!.Value })
            .ToList();

        if (orgHrLinks.Count > 0)
        {
            bool dataDirty = false;
            foreach (var link in orgHrLinks)
            {
                var existingCodes = db.Employees.AsNoTracking()
                    .Where(e => e.HrUserId == link.OrgId)
                    .Select(e => e.EmployeeCode.ToLower())
                    .ToHashSet();

                var legacyEmps = db.Employees.Where(e => e.HrUserId == link.HrId).ToList();
                foreach (var emp in legacyEmps)
                {
                    var codeKey = (emp.EmployeeCode ?? string.Empty).Trim().ToLowerInvariant();
                    if (!existingCodes.Contains(codeKey))
                    {
                        emp.HrUserId = link.OrgId;
                        existingCodes.Add(codeKey);
                        dataDirty = true;
                    }
                }

                var existingLtNames = db.LeaveTypes.AsNoTracking()
                    .Where(l => l.HrUserId == link.OrgId)
                    .Select(l => (l.EmployeeCategory + "|" + l.Name).ToLower())
                    .ToHashSet();

                var legacyLts = db.LeaveTypes.Where(l => l.HrUserId == link.HrId).ToList();
                foreach (var lt in legacyLts)
                {
                    var nameKey = $"{(lt.EmployeeCategory ?? string.Empty).Trim()}|{(lt.Name ?? string.Empty).Trim()}".ToLowerInvariant();
                    if (!existingLtNames.Contains(nameKey))
                    {
                        lt.HrUserId = link.OrgId;
                        existingLtNames.Add(nameKey);
                        dataDirty = true;
                    }
                }

                var legacyPays = db.Payrolls.Where(p => p.HrUserId == link.HrId).ToList();
                foreach (var pay in legacyPays)
                {
                    pay.HrUserId = link.OrgId;
                    dataDirty = true;
                }
            }

            if (dataDirty)
            {
                db.SaveChanges();
            }
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Database migration or startup provisioning failed.");
        Console.Error.WriteLine($"[FATAL STARTUP ERROR] Database migration or startup provisioning failed: {ex}");
        throw;
    }
}

app.Run();
