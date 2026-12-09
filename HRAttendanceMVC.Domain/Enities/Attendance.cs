using System.ComponentModel.DataAnnotations;

namespace HRAttendanceMVC.Domain.Enities;

public class Attendance
{
    public int Id { get; set; }

    [Required]
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }

    [DataType(DataType.Date)]
    [Display(Name = "Attendance Date")]
    public DateTime AttendanceDate { get; set; } = DateTime.Today;

    [Required, StringLength(20)]
    public string Status { get; set; } = "Present";

    [DataType(DataType.Time)]
    public TimeSpan? CheckIn { get; set; }

    [DataType(DataType.Time)]
    public TimeSpan? CheckOut { get; set; }

    [StringLength(300)]
    public string? Remarks { get; set; }

    [StringLength(50)]
    public string? PunchSource { get; set; } = "Web Portal";

    [StringLength(50)]
    public string? CheckInSource { get; set; }

    [StringLength(50)]
    public string? CheckOutSource { get; set; }

    [StringLength(100)]
    public string? DeviceId { get; set; }

    public bool AllowEmployeeEdit { get; set; } = false;

    public bool IsEditedByEmployee { get; set; } = false;

    public DateTime? EmployeeEditedAt { get; set; }

    public bool IsOnBreak { get; set; } = false;

    public TimeSpan? BreakStartTime { get; set; }

    public int TotalBreakSeconds { get; set; } = 0;

    [Timestamp]
    public byte[]? RowVersion { get; set; }
}
