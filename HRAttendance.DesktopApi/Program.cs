using HRAttendance.DesktopApi.Authentication;
using HRAttendance.DesktopApi.Data;
using HRAttendance.DesktopApi.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "HRAttendance Desktop API",
        Version = "v1",
        Description = "Dedicated .NET Core API for Desktop App tracking (enter & fetch data using the HRAttendanceMVC database, scoped by Organization and logged-in Employee)."
    });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "DesktopToken",
        In = ParameterLocation.Header,
        Description = "Enter the Bearer token returned by POST /api/desktop/auth/login"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

builder.Services.AddDbContext<DesktopApiDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddScoped<DesktopAuthService>();
builder.Services.AddScoped<DesktopActivityService>();

builder.Services.AddAuthentication(DesktopTokenAuthHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, DesktopTokenAuthHandler>(DesktopTokenAuthHandler.SchemeName, _ => { });
builder.Services.AddAuthorization();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DesktopApiDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    await DesktopSchemaInitializer.EnsureDesktopTablesAsync(db, logger);
}

app.UseSwagger();
app.UseSwaggerUI();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", async (DesktopApiDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    return Results.Ok(new { ok = canConnect, service = "HRAttendance.DesktopApi", utc = DateTime.UtcNow });
});

app.MapControllers();

app.Run();
