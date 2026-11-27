using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface IHrInvitationRepository
{
    Task AddAsync(HrInvitation invitation, CancellationToken cancellationToken = default);
    Task<HrInvitation?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);
    Task<List<HrInvitation>> GetRecentAsync(int count = 30, CancellationToken cancellationToken = default);
    Task UpdateAsync(HrInvitation invitation, CancellationToken cancellationToken = default);
}
