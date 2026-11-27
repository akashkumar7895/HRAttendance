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
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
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

// Authentication & Hardened Cookies
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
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
                    var effectivePerms = user.Permissions ?? PermissionConstants.GetDefaultPermissionsForRole(user.Role);

                    if (!string.Equals(currentRole, user.Role, StringComparison.Ordinal)
                        || !string.Equals(currentPerms, effectivePerms, StringComparison.Ordinal))
                    {
                        var claims = new List<Claim>
                        {
                            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                            new Claim(ClaimTypes.Name, user.Name ?? string.Empty),
                            new Claim(ClaimTypes.Email, user.Email ?? string.Empty),
                            new Claim(ClaimTypes.Role, user.Role),
                            new Claim("Permissions", effectivePerms),
                            new Claim("CompanyName", user.CompanyName ?? string.Empty),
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
builder.Services.AddScoped<IPayrollRepository, PayrollRepository>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IContactRepository, ContactRepository>();
builder.Services.AddScoped<ISystemSettingRepository, SystemSettingRepository>();
builder.Services.AddScoped<IAuditLogRepository, AuditLogRepository>();
builder.Services.AddScoped<IHrInvitationRepository, HrInvitationRepository>();
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();

// Application Services
builder.Services.AddScoped<IEmployeeService, EmployeeService>();
builder.Services.AddScoped<IAttendanceService, AttendanceService>();
builder.Services.AddScoped<ILeaveRequestService, LeaveRequestService>();
builder.Services.AddScoped<ILeaveTypeService, LeaveTypeService>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IContactService, ContactService>();
builder.Services.AddScoped<IPayrollService, PayrollService>();
builder.Services.AddScoped<ISystemSettingService, SystemSettingService>();
builder.Services.AddScoped<IAuditLogService, AuditLogService>();
builder.Services.AddScoped<IHrInvitationService, HrInvitationService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();

app.UseMiddleware<RequestTimingMiddleware>();
app.UseRateLimiter();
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

        var empEmail = app.Configuration["DefaultAccountsSeed:EmployeeEmail"] ?? "employee@hrattendance.com";
        if (!db.Users.Any(u => u.Email == empEmail))
        {
            var empName = app.Configuration["DefaultAccountsSeed:EmployeeName"] ?? "Default Employee";
            var empPassword = app.Configuration["DefaultAccountsSeed:EmployeePassword"] ?? "Employee@123";

            db.Users.Add(new HRAttendanceMVC.Domain.Entities.User
            {
                Name = empName,
                Email = empEmail,
                CompanyName = adminUser?.CompanyName ?? "Default Company",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(empPassword),
                Role = DomainStatusNames.RoleEmployee,
                Permissions = PermissionConstants.GetDefaultPermissionsForRole(DomainStatusNames.RoleEmployee),
                SecurityStamp = Guid.NewGuid().ToString("N")
            });
            db.SaveChanges();
        }

        if (!db.Employees.Any(e => e.Email.ToLower() == empEmail.ToLower()))
        {
            var empCode = app.Configuration["DefaultAccountsSeed:EmployeeCode"] ?? "EMP001";
            var ownerId = adminUser?.Id ?? db.Users.OrderBy(u => u.Id).Select(u => u.Id).FirstOrDefault();
            if (ownerId > 0)
            {
                db.Employees.Add(new HRAttendanceMVC.Domain.Enities.Employee
                {
                    EmployeeCode = empCode,
                    FirstName = "Default",
                    LastName = "Employee",
                    Email = empEmail,
                    Department = "General",
                    Designation = "Staff",
                    JoiningDate = DateTime.Today,
                    IsActive = true,
                    HrUserId = ownerId
                });
                db.SaveChanges();
            }
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Database migration or startup provisioning failed.");
        throw;
    }
}

app.Run();
