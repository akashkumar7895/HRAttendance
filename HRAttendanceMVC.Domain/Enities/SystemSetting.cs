using System.ComponentModel.DataAnnotations;

namespace HRAttendanceMVC.Domain.Entities
{
    public class SystemSetting
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(150)]
        public string PlatformName { get; set; } = "HR Attendance";

        [Required]
        [EmailAddress]
        [MaxLength(150)]
        public string SupportEmail { get; set; } = "support@hrattendance.com";

        [MaxLength(300)]
        public string FooterAddress { get; set; } = "B-33, 2nd Floor, Sector-6, Noida, Uttar Pradesh, 201301, India";

        public bool AllowPublicHrSignup { get; set; } = true;

        public bool AllowPublicEmployeeSignup { get; set; } = true;

        public bool MaintenanceMode { get; set; } = false;

        [MaxLength(20)]
        public string DefaultShiftStart { get; set; } = "09:30";

        [MaxLength(20)]
        public string DefaultShiftEnd { get; set; } = "18:30";

        [Range(1, 365)]
        public int MaxLeaveDaysPerRequest { get; set; } = 30;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        [Timestamp]
        public byte[]? RowVersion { get; set; }
    }
}
