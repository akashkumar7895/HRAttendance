using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace HRAttendanceMVC.Domain.Enities;

public class PayrollCustomField
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "Earning";
    public decimal Amount { get; set; }
}

public class Payroll
{
    public int Id { get; set; }

    [Required]
    [Display(Name = "Employee")]
    public int EmployeeId { get; set; }

    public Employee? Employee { get; set; }

    [Required]
    [Display(Name = "Month")]
    [Range(1, 12)]
    public int Month { get; set; }

    [Required]
    [Display(Name = "Year")]
    [Range(2000, 2100)]
    public int Year { get; set; }

    [Required]
    [Display(Name = "Basic Salary")]
    [Column(TypeName = "decimal(18,2)")]
    [Range(0, double.MaxValue)]
    public decimal BasicSalary { get; set; }

    [Display(Name = "HRA")]
    [Column(TypeName = "decimal(18,2)")]
    public decimal HRA { get; set; }

    [Display(Name = "Other Allowances")]
    [Column(TypeName = "decimal(18,2)")]
    public decimal OtherAllowances { get; set; }

    [Display(Name = "Deductions")]
    [Column(TypeName = "decimal(18,2)")]
    public decimal Deductions { get; set; }

    [Display(Name = "Net Salary")]
    [Column(TypeName = "decimal(18,2)")]
    public decimal NetSalary => TotalEarnings - TotalDeductions;

    public string? CustomFieldsJson { get; set; }

    [NotMapped]
    public IReadOnlyList<PayrollCustomField> CustomFields => ParseCustomFields(CustomFieldsJson);

    [NotMapped]
    public decimal CustomEarningsTotal => CustomFields
        .Where(f => !string.Equals(f.Type, "Deduction", StringComparison.OrdinalIgnoreCase))
        .Sum(f => f.Amount);

    [NotMapped]
    public decimal CustomDeductionsTotal => CustomFields
        .Where(f => string.Equals(f.Type, "Deduction", StringComparison.OrdinalIgnoreCase))
        .Sum(f => f.Amount);

    [NotMapped]
    public decimal TotalEarnings => BasicSalary + HRA + OtherAllowances + CustomEarningsTotal;

    [NotMapped]
    public decimal TotalDeductions => Deductions + CustomDeductionsTotal;

    public static IReadOnlyList<PayrollCustomField> ParseCustomFields(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<PayrollCustomField>();

        try
        {
            var items = JsonSerializer.Deserialize<List<PayrollCustomField>>(
                json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (items == null || items.Count == 0)
                return Array.Empty<PayrollCustomField>();

            return items
                .Where(f => !string.IsNullOrWhiteSpace(f.Name) && f.Amount >= 0)
                .Select(f => new PayrollCustomField
                {
                    Name = f.Name.Trim(),
                    Type = string.Equals(f.Type, "Deduction", StringComparison.OrdinalIgnoreCase) ? "Deduction" : "Earning",
                    Amount = Math.Round(f.Amount, 2)
                })
                .ToList();
        }
        catch
        {
            return Array.Empty<PayrollCustomField>();
        }
    }

    public static string? NormalizeCustomFieldsJson(string? json)
    {
        var parsed = ParseCustomFields(json);
        return parsed.Count == 0 ? null : JsonSerializer.Serialize(parsed);
    }

    [StringLength(500)]
    [Display(Name = "Remarks")]
    public string? Remarks { get; set; }

    [Display(Name = "Status")]
    [StringLength(20)]
    public string Status { get; set; } = "Pending"; // Pending / Paid

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    // HR who created this payroll record
    public int HrUserId { get; set; }

    public string MonthName => new DateTime(Year, Month, 1).ToString("MMMM yyyy");

    public string SlipNo
    {
        get
        {
            var code = string.IsNullOrWhiteSpace(Employee?.EmployeeCode)
                ? $"ID{EmployeeId:D4}"
                : Employee.EmployeeCode.Trim().Replace(" ", "-").ToUpperInvariant();
            return $"PS-{Year:D4}{Month:D2}-{code}";
        }
    }

    [Timestamp]
    public byte[]? RowVersion { get; set; }
}
