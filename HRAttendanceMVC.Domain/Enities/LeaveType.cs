using System.ComponentModel.DataAnnotations;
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

    [Range(0, 365)]
    [Display(Name = "Total Days")]
    public int TotalDays { get; set; }

    public int HrUserId { get; set; }
}
