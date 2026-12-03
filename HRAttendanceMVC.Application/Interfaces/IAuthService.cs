using HRAttendanceMVC.Application.DTOs;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.Interfaces
{
    public interface IAuthService
    {
        Task<AuthLoginResult> AuthenticateAsync(LoginDto loginDto, CancellationToken cancellationToken = default);
        Task<(bool IsSuccess, string Message)> SignupAsync(SignupDto signupDto, CancellationToken cancellationToken = default);
    }
}
