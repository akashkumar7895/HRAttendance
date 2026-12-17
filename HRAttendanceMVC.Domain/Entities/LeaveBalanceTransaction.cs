using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Domain.Entities;

public class LeaveBalanceTransaction
{
    public int Id { get; set; }

    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }

    public int LeaveTypeId { get; set; }
    public LeaveType? LeaveType { get; set; }

    public int Year { get; set; }
    public int? Month { get; set; }

    [Required, StringLength(40)]
    public string TransactionType { get; set; } = string.Empty;

    [Column(TypeName = "decimal(8,2)")]
    public decimal DaysDelta { get; set; }

    [Column(TypeName = "decimal(8,2)")]
    public decimal BalanceAfter { get; set; }

    public int? LeaveRequestId { get; set; }

    [StringLength(300)]
    public string? Notes { get; set; }

    [StringLength(120)]
    public string? CreatedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
