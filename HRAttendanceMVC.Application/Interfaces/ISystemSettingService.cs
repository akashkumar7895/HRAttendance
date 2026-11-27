using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Interfaces
{
    public interface ISystemSettingService
    {
        Task<SystemSetting> GetSettingsAsync();
        Task UpdateSettingsAsync(SystemSetting setting);
    }
}
