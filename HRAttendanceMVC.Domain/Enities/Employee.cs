using System.ComponentModel.DataAnnotations;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Domain.Enities;

public class Employee
{
    public int Id { get; set; }

    [Required, StringLength(20)]
    [Display(Name = "Employee Code")]
    public string EmployeeCode { get; set; } = "";

    [StringLength(50)]
    [Display(Name = "Employee Serial Number")]
    public string? EmployeeSerialNumber { get; set; }

    [Required, StringLength(50)]
    [Display(Name = "First Name")]
    public string FirstName { get; set; } = "";

    [Required, StringLength(50)]
    [Display(Name = "Last Name")]
    public string LastName { get; set; } = "";

    [Required, EmailAddress, StringLength(120)]
    public string Email { get; set; } = "";

    [StringLength(PhoneValidationHelper.MaxDigits, ErrorMessage = PhoneValidationHelper.InvalidPhoneMessage)]
    [RegularExpression(PhoneValidationHelper.ValidationPattern, ErrorMessage = PhoneValidationHelper.InvalidPhoneMessage)]
    public string? Phone { get; set; }

    [Required, StringLength(80)]
    public string Department { get; set; } = "";

    [Required, StringLength(80)]
    public string Designation { get; set; } = "";

    [Required(ErrorMessage = "Please select an employee category.")]
    [StringLength(50)]
    [Display(Name = "Employee Category")]
    public string EmployeeCategory { get; set; } = DomainStatusNames.EmployeeCategoryPermanent;

    [DataType(DataType.Date)]
    [Display(Name = "Joining Date")]
    public DateTime JoiningDate { get; set; } = DateTime.Today;

    [DataType(DataType.Date)]
    [Display(Name = "Last Appraisal Date")]
    public DateTime? LastAppraisalDate { get; set; }

    [DataType(DataType.Date)]
    [Display(Name = "Appraisal Date")]
    public DateTime? NextAppraisalDate { get; set; }

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    public int HrUserId { get; set; }

    public string FullName => $"{FirstName} {LastName}";
}
