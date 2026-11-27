using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class SystemSettingRepository : ISystemSettingRepository
{
    private readonly AppDbContext _db;

    public SystemSettingRepository(AppDbContext db)
    {
        _db = db;
    }

    public async Task<SystemSetting> GetOrCreateAsync(CancellationToken cancellationToken = default)
    {
        var setting = await _db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (setting != null)
        {
            return setting;
        }

        setting = new SystemSetting();
        _db.SystemSettings.Add(setting);
        await _db.SaveChangesAsync(cancellationToken);
        return setting;
    }

    public async Task UpdateAsync(SystemSetting input, CancellationToken cancellationToken = default)
    {
        var setting = await _db.SystemSettings.FirstOrDefaultAsync(cancellationToken);
        if (setting == null)
        {
            input.UpdatedAt = DateTime.UtcNow;
            _db.SystemSettings.Add(input);
        }
        else
        {
            setting.PlatformName = string.IsNullOrWhiteSpace(input.PlatformName) ? "HR Attendance" : input.PlatformName.Trim();
            setting.SupportEmail = string.IsNullOrWhiteSpace(input.SupportEmail) ? "support@hrattendance.com" : input.SupportEmail.Trim();
            setting.FooterAddress = input.FooterAddress?.Trim() ?? string.Empty;
            setting.AllowPublicHrSignup = input.AllowPublicHrSignup;
            setting.AllowPublicEmployeeSignup = input.AllowPublicEmployeeSignup;
            setting.MaintenanceMode = input.MaintenanceMode;
            setting.DefaultShiftStart = string.IsNullOrWhiteSpace(input.DefaultShiftStart) ? "09:30" : input.DefaultShiftStart.Trim();
            setting.DefaultShiftEnd = string.IsNullOrWhiteSpace(input.DefaultShiftEnd) ? "18:30" : input.DefaultShiftEnd.Trim();
            setting.MaxLeaveDaysPerRequest = input.MaxLeaveDaysPerRequest < 1 ? 1 : input.MaxLeaveDaysPerRequest;
            setting.UpdatedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(cancellationToken);
    }
}
