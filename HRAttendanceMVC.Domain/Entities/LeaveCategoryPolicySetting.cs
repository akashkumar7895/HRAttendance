using System.ComponentModel.DataAnnotations;
using HRAttendanceMVC.Domain.Enums;

namespace HRAttendanceMVC.Domain.Entities;

public class LeaveCategoryPolicySetting
{
    public int Id { get; set; }

    public int HrUserId { get; set; }

    [Required, StringLength(50)]
    public string EmployeeCategory { get; set; } = DomainStatusNames.EmployeeCategoryPermanent;

    [Required, StringLength(20)]
    public string AccrualFrequency { get; set; } = DomainStatusNames.AccrualFrequencyMonthly;

    [Required, StringLength(30)]
    public string AccrualStart { get; set; } = DomainStatusNames.AccrualStartFromJoiningDate;

    public bool AutoAccrual { get; set; } = true;

    public bool AdjustOnLeaveTaken { get; set; } = true;

    public bool CarryForward { get; set; } = false;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
