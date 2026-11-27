using System.ComponentModel.DataAnnotations;

namespace HRAttendanceMVC.Domain.Entities;

public class AuditLog
{
    public long Id { get; set; }

    public int? UserId { get; set; }

    [MaxLength(150)]
    public string? ActorEmail { get; set; }

    [MaxLength(50)]
    public string? ActorRole { get; set; }

    [Required]
    [MaxLength(100)]
    public string Action { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? EntityType { get; set; }

    [MaxLength(100)]
    public string? EntityId { get; set; }

    [MaxLength(1000)]
    public string? Details { get; set; }

    [MaxLength(64)]
    public string? IpAddress { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
