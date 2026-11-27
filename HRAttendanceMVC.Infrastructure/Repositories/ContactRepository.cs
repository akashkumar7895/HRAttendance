using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Infrastructure.Repositories;

public class ContactRepository : IContactRepository
{
    private readonly AppDbContext _context;

    public ContactRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<int> AddAsync(ContactMessage contact, CancellationToken cancellationToken = default)
    {
        _context.ContactMessages.Add(contact);
        await _context.SaveChangesAsync(cancellationToken);
        return contact.Id;
    }

    public async Task<List<ContactMessage>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.ContactMessages
            .AsNoTracking()
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<ContactMessage?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        return await _context.ContactMessages
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<bool> MarkAsReadAsync(int id, CancellationToken cancellationToken = default)
    {
        var contact = await _context.ContactMessages.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        return contact != null;
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var contact = await _context.ContactMessages.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (contact == null)
            return false;

        _context.ContactMessages.Remove(contact);
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
