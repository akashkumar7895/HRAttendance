using System.ComponentModel.DataAnnotations.Schema;
using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Domain.Entities;

public class EmployeeLeaveBalance
{
    public int Id { get; set; }

    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }

    public int LeaveTypeId { get; set; }
    public LeaveType? LeaveType { get; set; }

    public int Year { get; set; }

    [Column(TypeName = "decimal(8,2)")]
    public decimal AccruedDays { get; set; }

    [Column(TypeName = "decimal(8,2)")]
    public decimal CarriedForwardDays { get; set; }

    [Column(TypeName = "decimal(8,2)")]
    public decimal ManualAdjustmentDays { get; set; }

    [Column(TypeName = "decimal(8,2)")]
    public decimal UsedDays { get; set; }

    public int? LastAccruedYear { get; set; }
    public int? LastAccruedMonth { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [NotMapped]
    public decimal TotalCreditedDays => AccruedDays + CarriedForwardDays + ManualAdjustmentDays;

    [NotMapped]
    public decimal RemainingDays => Math.Max(0m, TotalCreditedDays - UsedDays);
}
