using System.ComponentModel.DataAnnotations;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.DTOs
{
    public class OrgAdminDashboardViewModel
    {
        public string OrganizationName { get; set; } = "Default Company";
        public int TotalHrs { get; set; }
        public int ActiveHrs { get; set; }
        public int TotalEmployees { get; set; }
        public int ActiveEmployees { get; set; }
        public int EmployeeLoginsCount { get; set; }
        public int TodayPresent { get; set; }
        public int PendingLeaves { get; set; }
        public int TotalPayrolls { get; set; }
        public List<User> RecentHrs { get; set; } = new();
    }

    public class CreateOrgHrDto
    {
        [Required(ErrorMessage = "Full name is required.")]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Email is required.")]
        [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
        [MaxLength(150)]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Password is required.")]
        [MinLength(8, ErrorMessage = "Password must be at least 8 characters.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        public List<string> SelectedPermissions { get; set; } = new();
    }

    public class EditOrgHrDto
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "Full name is required.")]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Email is required.")]
        [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
        [MaxLength(150)]
        public string Email { get; set; } = string.Empty;

        [MinLength(8, ErrorMessage = "New password must be at least 8 characters.")]
        [DataType(DataType.Password)]
        public string? NewPassword { get; set; }

        public bool IsBlocked { get; set; }

        public List<string> SelectedPermissions { get; set; } = new();
    }

    public class OrgEmployeeAccountsViewModel
    {
        public string OrganizationName { get; set; } = "Default Company";
        public List<User> EmployeeUsers { get; set; } = new();
        public List<Employee> EmployeesWithoutLogin { get; set; } = new();
        public Dictionary<string, Employee> EmployeesByEmail { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class CreateOrgEmployeeLoginDto
    {
        [Required(ErrorMessage = "Please select an employee.")]
        public int EmployeeId { get; set; }

        [Required(ErrorMessage = "Password is required.")]
        [MinLength(8, ErrorMessage = "Password must be at least 8 characters.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        public List<string> SelectedPermissions { get; set; } = new();
    }
}
