using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Interfaces;

public interface IHrInvitationService
{
    Task<(bool Success, string Message, string? RawToken)> CreateInvitationAsync(
        string name,
        string email,
        string? companyName,
        string role,
        int invitedByUserId,
        CancellationToken cancellationToken = default,
        int? organizationAdminId = null);

    Task<HrInvitation?> ValidateTokenAsync(string rawToken, CancellationToken cancellationToken = default);

    Task<(bool Success, string Message)> AcceptInvitationAsync(
        string rawToken,
        string password,
        CancellationToken cancellationToken = default);

    Task<List<HrInvitation>> GetRecentInvitationsAsync(int count = 30, CancellationToken cancellationToken = default);
}
