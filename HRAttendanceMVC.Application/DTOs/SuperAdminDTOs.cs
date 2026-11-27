using System.ComponentModel.DataAnnotations;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Entities;

namespace HRAttendanceMVC.Application.DTOs
{
    public class SuperAdminDashboardViewModel
    {
        public int TotalUsers { get; set; }
        public int TotalSuperAdmins { get; set; }
        public int TotalAdmins { get; set; }
        public int BlockedUsers { get; set; }
        public int TotalHrUsers { get; set; }
        public int TotalEmployeeUsers { get; set; }
        public int TotalCompanies { get; set; }
        public int TotalEmployees { get; set; }
        public int ActiveEmployees { get; set; }
        public int TodayPresent { get; set; }
        public int PendingLeaves { get; set; }
        public int TotalLeaveTypes { get; set; }
        public int TotalPayrolls { get; set; }
        public int TotalContactMessages { get; set; }
        public bool MaintenanceMode { get; set; }
        public List<HrAccountOverviewDto> HrOverviews { get; set; } = new();
    }

    public class HrAccountOverviewDto
    {
        public int UserId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string CompanyName { get; set; } = "Default Company";
        public bool IsBlocked { get; set; }
        public int EmployeeCount { get; set; }
        public int LeaveTypeCount { get; set; }
        public int PayrollCount { get; set; }
    }

    public class CompanyOverviewDto
    {
        public string CompanyKey { get; set; } = string.Empty;
        public string CompanyName { get; set; } = string.Empty;
        public int AdminCount { get; set; }
        public int HrCount { get; set; }
        public List<string> OwnerNames { get; set; } = new();
        public int TotalEmployees { get; set; }
        public int ActiveEmployees { get; set; }
        public int TodayPresent { get; set; }
        public int PendingLeaves { get; set; }
        public int TotalPayrolls { get; set; }
        public decimal TotalNetPayroll { get; set; }
    }

    public class CompanyDetailsViewModel
    {
        public string CompanyName { get; set; } = string.Empty;
        public List<User> Owners { get; set; } = new();
        public List<Employee> Employees { get; set; } = new();
        public List<Attendance> RecentAttendances { get; set; } = new();
        public List<LeaveRequest> LeaveRequests { get; set; } = new();
        public List<Payroll> Payrolls { get; set; } = new();
    }

    public class CreateUserDto
    {
        [Required(ErrorMessage = "Full name is required.")]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Email is required.")]
        [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
        [MaxLength(150)]
        public string Email { get; set; } = string.Empty;

        [MaxLength(150)]
        public string? CompanyName { get; set; }

        [Required(ErrorMessage = "Password is required.")]
        [MinLength(6, ErrorMessage = "Password must be at least 6 characters.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessage = "Role is required.")]
        [RegularExpression("^(SuperAdmin|Admin|HR|Employee)$", ErrorMessage = "Please select a valid role.")]
        public string Role { get; set; } = "Admin";

        public List<string> SelectedPermissions { get; set; } = new();
    }

    public class EditUserDto
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "Full name is required.")]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Email is required.")]
        [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
        [MaxLength(150)]
        public string Email { get; set; } = string.Empty;

        [MaxLength(150)]
        public string? CompanyName { get; set; }

        [MinLength(6, ErrorMessage = "New password must be at least 6 characters.")]
        [DataType(DataType.Password)]
        public string? NewPassword { get; set; }

        [Required(ErrorMessage = "Role is required.")]
        [RegularExpression("^(SuperAdmin|Admin|HR|Employee)$", ErrorMessage = "Please select a valid role.")]
        public string Role { get; set; } = "Admin";

        public bool IsBlocked { get; set; }

        public List<string> SelectedPermissions { get; set; } = new();

        public string? ReturnTo { get; set; }
    }

    public class SystemReportsViewModel
    {
        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }
        public int? SelectedHrUserId { get; set; }
        public List<User> HrAndAdminUsers { get; set; } = new();

        // User stats
        public int TotalUsers { get; set; }
        public int TotalSuperAdmins { get; set; }
        public int TotalAdmins { get; set; }
        public int TotalHrs { get; set; }
        public int TotalEmployeeAccounts { get; set; }
        public int BlockedUsersCount { get; set; }

        // Employee stats
        public int TotalEmployees { get; set; }
        public int ActiveEmployees { get; set; }
        public int InactiveEmployees { get; set; }

        // Attendance stats (filtered by date range)
        public int TotalAttendanceLogs { get; set; }
        public int PresentLogs { get; set; }
        public int AbsentLogs { get; set; }
        public int HalfDayLogs { get; set; }
        public int LeaveLogs { get; set; }
        public int WfhLogs { get; set; }
        public int BiometricPunches { get; set; }
        public int WebPortalPunches { get; set; }

        // Leave stats (filtered by date range)
        public int TotalLeaveRequests { get; set; }
        public int ApprovedLeaves { get; set; }
        public int PendingLeaves { get; set; }
        public int RejectedLeaves { get; set; }

        // Payroll stats
        public int TotalPayrollRecords { get; set; }
        public int PaidPayrollCount { get; set; }
        public int PendingPayrollCount { get; set; }
        public decimal TotalGrossSalary { get; set; }
        public decimal TotalDeductions { get; set; }
        public decimal TotalNetPayout { get; set; }

        public List<DepartmentReportRow> DepartmentBreakdown { get; set; } = new();
        public List<CompanyOverviewDto> CompanyBreakdown { get; set; } = new();
    }

    public class DepartmentReportRow
    {
        public string Department { get; set; } = string.Empty;
        public int TotalEmployees { get; set; }
        public int ActiveEmployees { get; set; }
        public int PresentLogs { get; set; }
        public int AbsentLogs { get; set; }
        public int LeaveRequests { get; set; }
    }
}
