using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using HRAttendanceMVC.Domain.Enums;

namespace HRAttendanceMVC.Domain.Enities;

public class LeaveType
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Please select an employee category.")]
    [StringLength(50)]
    [Display(Name = "Employee Category")]
    public string EmployeeCategory { get; set; } = DomainStatusNames.EmployeeCategoryPermanent;

    [Required, StringLength(80)]
    [Display(Name = "Leave Policy Name")]
    public string Name { get; set; } = "";

    [StringLength(15)]
    [Display(Name = "Short Code (Optional)")]
    public string? Code { get; set; } = "";

    [Range(0, 365)]
    [Display(Name = "Annual Entitlement (Days)")]
    public int TotalDays { get; set; }

    [Range(0, 31)]
    [Column(TypeName = "decimal(6,2)")]
    [Display(Name = "Monthly Accrual (Days)")]
    public decimal MonthlyAccrualDays { get; set; }

    [Required, StringLength(20)]
    [Display(Name = "Accrual Frequency")]
    public string AccrualFrequency { get; set; } = DomainStatusNames.AccrualFrequencyMonthly;

    [Required, StringLength(30)]
    [Display(Name = "Accrual Start")]
    public string AccrualStart { get; set; } = DomainStatusNames.AccrualStartFromJoiningDate;

    [Display(Name = "Auto Accrual")]
    public bool AutoAccrual { get; set; } = true;

    [Display(Name = "Adjust on Leave Taken")]
    public bool AdjustOnLeaveTaken { get; set; } = true;

    [Display(Name = "Carry Forward")]
    public bool CarryForward { get; set; } = false;

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    public int HrUserId { get; set; }

    [NotMapped]
    public string EffectiveCode
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Code))
            {
                return Code.Trim().ToUpperInvariant();
            }

            var words = (Name ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length >= 2)
            {
                return string.Concat(words.Take(3).Select(w => char.ToUpperInvariant(w[0])));
            }
            if (words.Length == 1)
            {
                var w = words[0].ToUpperInvariant();
                return w.Length <= 3 ? w : w[..2];
            }
            return "LV";
        }
    }
}
