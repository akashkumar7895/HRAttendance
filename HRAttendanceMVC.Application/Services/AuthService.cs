using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Entities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services
{
    public class AuthService : IAuthService
    {
        private const int MaxFailedAttempts = 5;
        private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

        private readonly IUserRepository _userRepository;
        private readonly TimeProvider _timeProvider;

        public AuthService(IUserRepository userRepository, TimeProvider? timeProvider = null)
        {
            _userRepository = userRepository;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public async Task<User?> LoginAsync(LoginDto loginDto, CancellationToken cancellationToken = default)
        {
            var result = await AuthenticateAsync(loginDto, cancellationToken);
            return result.IsSuccess ? result.User : null;
        }

        public async Task<AuthLoginResult> AuthenticateAsync(LoginDto loginDto, CancellationToken cancellationToken = default)
        {
            var user = await _userRepository.GetByLoginIdentifierAsync(loginDto.Email, cancellationToken);
            if (user == null)
            {
                return new AuthLoginResult
                {
                    IsSuccess = false,
                    ErrorMessage = "Incorrect email/ID or password!"
                };
            }

            if (user.IsBlocked)
            {
                return new AuthLoginResult
                {
                    IsSuccess = false,
                    IsBlocked = true,
                    User = user,
                    ErrorMessage = "Your account has been blocked by the Super Admin. Please contact your administrator."
                };
            }

            var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
            if (user.LockoutEndUtc.HasValue && user.LockoutEndUtc.Value > nowUtc)
            {
                var remainingMins = Math.Max(1, (int)Math.Ceiling((user.LockoutEndUtc.Value - nowUtc).TotalMinutes));
                return new AuthLoginResult
                {
                    IsSuccess = false,
                    IsLockedOut = true,
                    User = user,
                    ErrorMessage = $"Account temporarily locked due to multiple failed attempts. Try again in {remainingMins} minute(s)."
                };
            }

            bool isPasswordValid = !string.IsNullOrEmpty(loginDto.Password)
                && BCrypt.Net.BCrypt.Verify(loginDto.Password, user.PasswordHash);

            if (!isPasswordValid)
            {
                user.FailedLoginAttempts += 1;
                bool lockedNow = false;
                if (user.FailedLoginAttempts >= MaxFailedAttempts)
                {
                    user.LockoutEndUtc = nowUtc.Add(LockoutDuration);
                    user.FailedLoginAttempts = 0;
                    lockedNow = true;
                }

                await _userRepository.UpdateUserAsync(user, cancellationToken);

                return new AuthLoginResult
                {
                    IsSuccess = false,
                    IsLockedOut = lockedNow,
                    User = user,
                    ErrorMessage = lockedNow
                        ? "Too many failed login attempts. Your account is locked for 15 minutes."
                        : "Incorrect email/ID or password!"
                };
            }

            if (user.FailedLoginAttempts > 0 || user.LockoutEndUtc.HasValue)
            {
                user.FailedLoginAttempts = 0;
                user.LockoutEndUtc = null;
                await _userRepository.UpdateUserAsync(user, cancellationToken);
            }

            return new AuthLoginResult
            {
                IsSuccess = true,
                User = user
            };
        }

        public async Task<(bool IsSuccess, string Message)> SignupAsync(
            SignupDto signupDto,
            CancellationToken cancellationToken = default)
        {
            if (!PasswordPolicyHelper.IsStrong(signupDto.Password, out var policyError))
            {
                return (false, policyError);
            }

            var normalizedEmail = signupDto.Email.Trim();
            if (await _userRepository.UserExistsAsync(normalizedEmail, cancellationToken))
            {
                return (false, "This email is already registered.");
            }

            string passwordHash = BCrypt.Net.BCrypt.HashPassword(signupDto.Password);

            var newUser = new User
            {
                Name = signupDto.Name.Trim(),
                Email = normalizedEmail,
                PasswordHash = passwordHash,
                Role = string.IsNullOrWhiteSpace(signupDto.Role)
                    ? DomainStatusNames.RoleEmployee
                    : signupDto.Role,
                CompanyName = string.IsNullOrWhiteSpace(signupDto.CompanyName)
                    ? null
                    : signupDto.CompanyName.Trim(),
                IsBlocked = false,
                CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
                SecurityStamp = Guid.NewGuid().ToString("N")
            };

            await _userRepository.AddUserAsync(newUser, cancellationToken);

            return (true, "Account Successfully registered!");
        }
    }
}
