using System.ComponentModel.DataAnnotations;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.DTOs
{
    public class LoginDto
    {
        [Required(ErrorMessage = "Email or Employee ID is required")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Password is required")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;
    }

    public class SignupDto
    {
        [Required(ErrorMessage = "The name is required")]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Email is required")]
        [EmailAddress]
        [MaxLength(150)]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Password is required")]
        [MinLength(8, ErrorMessage = "Password must be at least 8 characters long.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        public string Role { get; set; } = "Employee";

        [MaxLength(150)]
        public string? CompanyName { get; set; }
    }

    public class AcceptInviteDto
    {
        [Required]
        public string Token { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = "HR";

        [Required(ErrorMessage = "Password is required")]
        [MinLength(8, ErrorMessage = "Password must be at least 8 characters long.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessage = "Please confirm your password")]
        [Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
        [DataType(DataType.Password)]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public class AuthLoginResult
    {
        public bool IsSuccess { get; init; }
        public User? User { get; init; }
        public bool IsLockedOut { get; init; }
        public bool IsBlocked { get; init; }
        public string ErrorMessage { get; init; } = string.Empty;
    }
}
