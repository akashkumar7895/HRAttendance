using System.ComponentModel.DataAnnotations;
using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Domain.Entities;

public class AppraisalNotification
{
    public int Id { get; set; }

    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }

    public int HrUserId { get; set; }

    public int AppraisalYear { get; set; }

    public int DaysCompleted { get; set; }

    [DataType(DataType.Date)]
    public DateTime JoiningDateSnapshot { get; set; }

    [DataType(DataType.Date)]
    public DateTime MilestoneDate { get; set; }

    [Required, StringLength(200)]
    public string Title { get; set; } = string.Empty;

    [Required, StringLength(600)]
    public string EmployeeMessage { get; set; } = string.Empty;

    [Required, StringLength(600)]
    public string HrMessage { get; set; } = string.Empty;

    public bool IsReadByEmployee { get; set; }
    public DateTime? ReadByEmployeeAtUtc { get; set; }

    public bool IsReadByHr { get; set; }
    public DateTime? ReadByHrAtUtc { get; set; }

    [Required, StringLength(30)]
    public string Status { get; set; } = "Due";

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
