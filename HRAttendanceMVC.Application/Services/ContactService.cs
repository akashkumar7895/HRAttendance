using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class ContactService : IContactService
{
    private readonly IContactRepository _contactRepository;
    private readonly TimeProvider _timeProvider;

    public ContactService(IContactRepository contactRepository, TimeProvider? timeProvider = null)
    {
        _contactRepository = contactRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<int> CreateAsync(ContactMessage contactMessage)
    {
        contactMessage.CreatedAt = TimeHelper.NowFrom(_timeProvider);
        return await _contactRepository.AddAsync(contactMessage);
    }

    public async Task<List<ContactMessage>> GetAllAsync()
    {
        return await _contactRepository.GetAllAsync();
    }

    public async Task<ContactMessage?> GetByIdAsync(int id)
    {
        return await _contactRepository.GetByIdAsync(id);
    }

    public async Task<bool> MarkAsReadAsync(int id)
    {
        return await _contactRepository.MarkAsReadAsync(id);
    }

    public async Task<bool> DeleteAsync(int id)
    {
        return await _contactRepository.DeleteAsync(id);
    }
}
