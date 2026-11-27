using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Services;

public class AuditLogService : IAuditLogService
{
    private readonly IAuditLogRepository _auditLogRepository;
    private readonly TimeProvider _timeProvider;

    public AuditLogService(IAuditLogRepository auditLogRepository, TimeProvider? timeProvider = null)
    {
        _auditLogRepository = auditLogRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task LogAsync(
        string action,
        int? userId = null,
        string? actorEmail = null,
        string? actorRole = null,
        string? entityType = null,
        string? entityId = null,
        string? details = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        var log = new AuditLog
        {
            Action = action,
            UserId = userId,
            ActorEmail = actorEmail,
            ActorRole = actorRole,
            EntityType = entityType,
            EntityId = entityId,
            Details = details,
            IpAddress = ipAddress,
            CreatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime
        };

        await _auditLogRepository.AddAsync(log, cancellationToken);
    }

    public Task<PagedResult<AuditLog>> GetPagedLogsAsync(
        int pageNumber = 1,
        int pageSize = 25,
        string? actionFilter = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        return _auditLogRepository.GetPagedAsync(pageNumber, pageSize, actionFilter, search, cancellationToken);
    }
}
