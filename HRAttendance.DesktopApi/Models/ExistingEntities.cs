using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace HRAttendance.DesktopApi.Models;

[Table("Users")]
public class AppUser
{
    public int Id { get; set; }

    [MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    [MaxLength(255)]
    public string PasswordHash { get; set; } = string.Empty;

    [MaxLength(50)]
    public string Role { get; set; } = "Employee";

    [MaxLength(150)]
    public string? CompanyName { get; set; }

    public bool IsBlocked { get; set; }

    public int? CreatedByUserId { get; set; }

    public int? OrganizationAdminId { get; set; }

    public int FailedLoginAttempts { get; set; }

    public DateTime? LockoutEndUtc { get; set; }

    [MaxLength(64)]
    public string SecurityStamp { get; set; } = string.Empty;

    [Timestamp]
    public byte[]? RowVersion { get; set; }
}

[Table("Employees")]
public class AppEmployee
{
    public int Id { get; set; }

    [MaxLength(20)]
    public string EmployeeCode { get; set; } = string.Empty;

    [MaxLength(50)]
    public string FirstName { get; set; } = string.Empty;

    [MaxLength(50)]
    public string LastName { get; set; } = string.Empty;

    [MaxLength(120)]
    public string Email { get; set; } = string.Empty;

    [MaxLength(20)]
    public string? Phone { get; set; }

    [MaxLength(80)]
    public string Department { get; set; } = string.Empty;

    [MaxLength(80)]
    public string Designation { get; set; } = string.Empty;

    public DateTime JoiningDate { get; set; }

    public bool IsActive { get; set; }

    public int HrUserId { get; set; }

    [NotMapped]
    public string FullName => $"{FirstName} {LastName}".Trim();
}

[Table("Attendances")]
public class AppAttendance
{
    public int Id { get; set; }

    public int EmployeeId { get; set; }

    public DateTime AttendanceDate { get; set; }

    [MaxLength(20)]
    public string Status { get; set; } = "Present";

    public TimeSpan? CheckIn { get; set; }

    public TimeSpan? CheckOut { get; set; }

    [MaxLength(300)]
    public string? Remarks { get; set; }

    [MaxLength(50)]
    public string? PunchSource { get; set; }

    [MaxLength(50)]
    public string? CheckInSource { get; set; }

    [MaxLength(50)]
    public string? CheckOutSource { get; set; }

    [MaxLength(100)]
    public string? DeviceId { get; set; }

    public bool AllowEmployeeEdit { get; set; }

    public bool IsEditedByEmployee { get; set; }

    public DateTime? EmployeeEditedAt { get; set; }

    public bool IsOnBreak { get; set; }

    public TimeSpan? BreakStartTime { get; set; }

    public int TotalBreakSeconds { get; set; }

    [Timestamp]
    public byte[]? RowVersion { get; set; }
}
