using System.ComponentModel.DataAnnotations;
using HRAttendanceMVC.Domain.Enities;

namespace HRAttendanceMVC.Domain.Entities;

public class PerformanceAppraisal
{
    public int Id { get; set; }

    public int AppraisalNotificationId { get; set; }
    public AppraisalNotification? AppraisalNotification { get; set; }

    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }

    public int HrUserId { get; set; }

    public int AppraisalYear { get; set; }

    [Required, StringLength(40)]
    public string Status { get; set; } = "Draft";

    // Employee Self-Appraisal Fields
    [StringLength(2000)]
    [Display(Name = "Key Achievements & Contributions")]
    public string KeyAchievements { get; set; } = string.Empty;

    [StringLength(2000)]
    [Display(Name = "Goals & Responsibilities Accomplished")]
    public string GoalsCompleted { get; set; } = string.Empty;

    [StringLength(1500)]
    [Display(Name = "Key Strengths & Skills")]
    public string? Strengths { get; set; }

    [StringLength(1500)]
    [Display(Name = "Areas for Improvement / Training Needs")]
    public string? AreasForImprovement { get; set; }

    [StringLength(1500)]
    [Display(Name = "Goals for Upcoming Year")]
    public string? FutureGoals { get; set; }

    [Range(1, 5)]
    [Display(Name = "Self Rating (1 to 5)")]
    public int SelfRating { get; set; } = 3;

    [StringLength(1000)]
    [Display(Name = "Employee Additional Comments")]
    public string? EmployeeComments { get; set; }

    public DateTime? SubmittedAtUtc { get; set; }

    // HR Review Fields
    public int? HrReviewerUserId { get; set; }

    [StringLength(150)]
    public string? HrReviewerName { get; set; }

    [Range(1, 5)]
    [Display(Name = "HR Rating (1 to 5)")]
    public int? HrRating { get; set; }

    [StringLength(2000)]
    [Display(Name = "HR Review Comments & Feedback")]
    public string? HrReviewComments { get; set; }

    [StringLength(80)]
    [Display(Name = "Appraisal Outcome")]
    public string? AppraisalOutcome { get; set; }

    [Range(0, 100)]
    [Display(Name = "Recommended Increment (%)")]
    public decimal? RecommendedIncrementPercent { get; set; }

    public DateTime? ReviewedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
