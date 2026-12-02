using System.ComponentModel.DataAnnotations;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Domain.Enities
{
    public class ContactMessage
    {
        public int Id { get; set; }

        [Required]
        [StringLength(100)]
        public string Name { get; set; } = string.Empty;

        [Required]
        [EmailAddress]
        [StringLength(150)]
        public string Email { get; set; } = string.Empty;

        [StringLength(PhoneValidationHelper.MaxDigits, ErrorMessage = PhoneValidationHelper.InvalidPhoneMessage)]
        [RegularExpression(PhoneValidationHelper.ValidationPattern, ErrorMessage = PhoneValidationHelper.InvalidPhoneMessage)]
        public string? Phone { get; set; }

        [Required]
        [StringLength(200)]
        public string Subject { get; set; } = string.Empty;

        [Required]
        public string Message { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; }

        
    }
}