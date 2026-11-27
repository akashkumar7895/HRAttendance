using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface ISystemSettingRepository
{
    Task<SystemSetting> GetOrCreateAsync(CancellationToken cancellationToken = default);
    Task UpdateAsync(SystemSetting setting, CancellationToken cancellationToken = default);
}
