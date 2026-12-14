using System.ComponentModel.DataAnnotations;

namespace HRAttendanceMVC.Domain.Entities
{
    public class User
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [Required]
        [MaxLength(150)]
        public string Email { get; set; } = string.Empty;

        [Required]
        [MaxLength(255)]
        public string PasswordHash { get; set; } = string.Empty;

        [Required]
        [MaxLength(50)]
        public string Role { get; set; } = "HR";

        [MaxLength(150)]
        public string? CompanyName { get; set; }

        public bool IsBlocked { get; set; } = false;

        [MaxLength(500)]
        public string? Permissions { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public int? CreatedByUserId { get; set; }

        public int? OrganizationAdminId { get; set; }

        public int FailedLoginAttempts { get; set; } = 0;

        public DateTime? LockoutEndUtc { get; set; }

        public bool AllowEmployeeBiometric { get; set; } = true;

        public bool AllowEmployeeWebPunch { get; set; } = true;

        public bool AllowEmployeeDesktop { get; set; } = true;

        [MaxLength(64)]
        public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

        [Timestamp]
        public byte[]? RowVersion { get; set; }
    }
}
