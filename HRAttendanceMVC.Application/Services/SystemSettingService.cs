using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Services;

public class SystemSettingService : ISystemSettingService
{
    private readonly ISystemSettingRepository _repository;

    public SystemSettingService(ISystemSettingRepository repository)
    {
        _repository = repository;
    }

    public Task<SystemSetting> GetSettingsAsync()
    {
        return _repository.GetOrCreateAsync();
    }

    public Task UpdateSettingsAsync(SystemSetting input)
    {
        return _repository.UpdateAsync(input);
    }
}
