using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class HrInvitationRepository : IHrInvitationRepository
{
    private readonly AppDbContext _db;

    public HrInvitationRepository(AppDbContext db)
    {
        _db = db;
    }

    public async Task AddAsync(HrInvitation invitation, CancellationToken cancellationToken = default)
    {
        _db.HrInvitations.Add(invitation);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<HrInvitation?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        return await _db.HrInvitations
            .FirstOrDefaultAsync(i => i.TokenHash == tokenHash, cancellationToken);
    }

    public async Task<List<HrInvitation>> GetRecentAsync(int count = 30, CancellationToken cancellationToken = default)
    {
        return await _db.HrInvitations
            .AsNoTracking()
            .OrderByDescending(i => i.CreatedAtUtc)
            .Take(count)
            .ToListAsync(cancellationToken);
    }

    public async Task UpdateAsync(HrInvitation invitation, CancellationToken cancellationToken = default)
    {
        _db.HrInvitations.Update(invitation);
        await _db.SaveChangesAsync(cancellationToken);
    }
}
