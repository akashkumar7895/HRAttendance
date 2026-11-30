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
        private readonly IEmployeeRepository? _employeeRepository;
        private readonly TimeProvider _timeProvider;

        public AuthService(
            IUserRepository userRepository,
            TimeProvider? timeProvider = null,
            IEmployeeRepository? employeeRepository = null)
        {
            _userRepository = userRepository;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _employeeRepository = employeeRepository;
        }

        private static string NormalizeName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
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

            if (string.Equals(user.Role, DomainStatusNames.RoleEmployee, StringComparison.OrdinalIgnoreCase)
                && _employeeRepository != null)
            {
                var employee = await _employeeRepository.GetByEmailAsync(user.Email, cancellationToken);
                if (employee == null || !employee.IsActive)
                {
                    return new AuthLoginResult
                    {
                        IsSuccess = false,
                        User = user,
                        ErrorMessage = "Your account is not registered or active in HR Employee records. Please contact HR."
                    };
                }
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

            var effectiveRole = string.IsNullOrWhiteSpace(signupDto.Role)
                ? DomainStatusNames.RoleEmployee
                : signupDto.Role;

            var canonicalName = signupDto.Name.Trim();
            var resolvedCompany = string.IsNullOrWhiteSpace(signupDto.CompanyName)
                ? null
                : signupDto.CompanyName.Trim();
            int? resolvedOrgAdminId = null;

            if (string.Equals(effectiveRole, DomainStatusNames.RoleEmployee, StringComparison.OrdinalIgnoreCase)
                && _employeeRepository != null)
            {
                var employee = await _employeeRepository.GetByEmailAsync(normalizedEmail, cancellationToken);
                if (employee == null || !employee.IsActive)
                {
                    return (false, "Signup is only allowed for active employees registered under HR. Please ask HR to add your email first.");
                }

                if (!string.Equals(NormalizeName(canonicalName), NormalizeName(employee.FullName), StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "Your entered Name does not match the HR Employee record for this Email. Please enter the exact name added by HR.");
                }

                canonicalName = employee.FullName.Trim();
                resolvedOrgAdminId = employee.HrUserId > 0 ? employee.HrUserId : null;
                if (string.IsNullOrWhiteSpace(resolvedCompany) && employee.HrUserId > 0)
                {
                    var hrUser = await _userRepository.GetByIdAsync(employee.HrUserId, cancellationToken);
                    resolvedCompany = hrUser?.CompanyName;
                }
            }

            string passwordHash = BCrypt.Net.BCrypt.HashPassword(signupDto.Password);

            var newUser = new User
            {
                Name = canonicalName,
                Email = normalizedEmail,
                PasswordHash = passwordHash,
                Role = effectiveRole,
                CompanyName = resolvedCompany,
                OrganizationAdminId = resolvedOrgAdminId,
                IsBlocked = false,
                CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
                SecurityStamp = Guid.NewGuid().ToString("N")
            };

            await _userRepository.AddUserAsync(newUser, cancellationToken);

            return (true, "Account Successfully registered!");
        }
    }
}
