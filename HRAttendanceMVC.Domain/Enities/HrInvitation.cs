using System.ComponentModel.DataAnnotations;

namespace HRAttendanceMVC.Domain.Entities;

public class HrInvitation
{
    public int Id { get; set; }

    [Required]
    [MaxLength(150)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    [MaxLength(150)]
    public string? CompanyName { get; set; }

    [Required]
    [MaxLength(50)]
    public string Role { get; set; } = "HR";

    [Required]
    [MaxLength(128)]
    public string TokenHash { get; set; } = string.Empty;

    public DateTime ExpiresAtUtc { get; set; }

    public DateTime? AcceptedAtUtc { get; set; }

    public int InvitedByUserId { get; set; }

    public int? OrganizationAdminId { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
