using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Abstractions;

public interface IAuditLogRepository
{
    Task AddAsync(AuditLog entry, CancellationToken cancellationToken = default);
    Task<PagedResult<AuditLog>> GetPagedAsync(int pageNumber, int pageSize, string? actionFilter = null, string? search = null, CancellationToken cancellationToken = default);
}
