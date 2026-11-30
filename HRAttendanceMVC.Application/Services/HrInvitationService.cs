using System.Security.Cryptography;
using System.Text;
using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class HrInvitationService : IHrInvitationService
{
    private readonly IHrInvitationRepository _invitationRepo;
    private readonly IUserRepository _userRepo;
    private readonly TimeProvider _timeProvider;

    public HrInvitationService(
        IHrInvitationRepository invitationRepo,
        IUserRepository userRepo,
        TimeProvider? timeProvider = null)
    {
        _invitationRepo = invitationRepo;
        _userRepo = userRepo;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<(bool Success, string Message, string? RawToken)> CreateInvitationAsync(
        string name,
        string email,
        string? companyName,
        string role,
        int invitedByUserId,
        CancellationToken cancellationToken = default,
        int? organizationAdminId = null)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email))
        {
            return (false, "Name and email are required.", null);
        }

        if (role != "HR" && role != "Admin")
        {
            return (false, "Invitations can only assign HR or Admin roles.", null);
        }

        var normalizedEmail = email.Trim();
        if (await _userRepo.UserExistsAsync(normalizedEmail, cancellationToken))
        {
            return (false, "A user with this email is already registered.", null);
        }

        var rawBytes = RandomNumberGenerator.GetBytes(32);
        var rawToken = Convert.ToBase64String(rawBytes)
            .Replace("+", "-")
            .Replace("/", "_")
            .TrimEnd('=');

        var tokenHash = HashToken(rawToken);
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

        var invitation = new HrInvitation
        {
            Name = name.Trim(),
            Email = normalizedEmail,
            CompanyName = string.IsNullOrWhiteSpace(companyName) ? null : companyName.Trim(),
            Role = role,
            TokenHash = tokenHash,
            ExpiresAtUtc = nowUtc.AddHours(48),
            InvitedByUserId = invitedByUserId,
            OrganizationAdminId = organizationAdminId,
            CreatedAtUtc = nowUtc
        };

        await _invitationRepo.AddAsync(invitation, cancellationToken);
        return (true, "Invitation created successfully.", rawToken);
    }

    public async Task<HrInvitation?> ValidateTokenAsync(string rawToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return null;

        var hash = HashToken(rawToken.Trim());
        var invite = await _invitationRepo.GetByTokenHashAsync(hash, cancellationToken);
        if (invite == null || invite.AcceptedAtUtc.HasValue)
            return null;

        if (invite.ExpiresAtUtc < _timeProvider.GetUtcNow().UtcDateTime)
            return null;

        return invite;
    }

    public async Task<(bool Success, string Message)> AcceptInvitationAsync(
        string rawToken,
        string password,
        CancellationToken cancellationToken = default)
    {
        var invite = await ValidateTokenAsync(rawToken, cancellationToken);
        if (invite == null)
        {
            return (false, "This invitation link is invalid or has expired.");
        }

        if (!PasswordPolicyHelper.IsStrong(password, out var policyError))
        {
            return (false, policyError);
        }

        if (await _userRepo.UserExistsAsync(invite.Email, cancellationToken))
        {
            return (false, "An account with this email already exists.");
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var user = new User
        {
            Name = invite.Name,
            Email = invite.Email,
            CompanyName = invite.CompanyName,
            Role = invite.Role,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            Permissions = PermissionConstants.GetDefaultPermissionsForRole(invite.Role),
            IsBlocked = false,
            CreatedAt = nowUtc,
            CreatedByUserId = invite.InvitedByUserId,
            OrganizationAdminId = invite.OrganizationAdminId,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };

        await _userRepo.AddUserAsync(user, cancellationToken);

        invite.AcceptedAtUtc = nowUtc;
        await _invitationRepo.UpdateAsync(invite, cancellationToken);

        return (true, $"{invite.Role} account activated! Please login with your email and new password.");
    }

    public Task<List<HrInvitation>> GetRecentInvitationsAsync(int count = 30, CancellationToken cancellationToken = default)
    {
        return _invitationRepo.GetRecentAsync(count, cancellationToken);
    }

    private static string HashToken(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(bytes);
    }
}
