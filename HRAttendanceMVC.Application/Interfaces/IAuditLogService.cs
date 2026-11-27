using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Interfaces;

public interface IAuditLogService
{
    Task LogAsync(
        string action,
        int? userId = null,
        string? actorEmail = null,
        string? actorRole = null,
        string? entityType = null,
        string? entityId = null,
        string? details = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AuditLog>> GetPagedLogsAsync(
        int pageNumber = 1,
        int pageSize = 25,
        string? actionFilter = null,
        string? search = null,
        CancellationToken cancellationToken = default);
}
