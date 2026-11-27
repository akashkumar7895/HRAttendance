using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface IContactRepository
{
    Task<int> AddAsync(ContactMessage contact, CancellationToken cancellationToken = default);
    Task<List<ContactMessage>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<ContactMessage?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
    Task<bool> MarkAsReadAsync(int id, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default);
}
