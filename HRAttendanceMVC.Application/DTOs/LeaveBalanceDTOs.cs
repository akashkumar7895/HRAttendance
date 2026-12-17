namespace HRAttendanceMVC.Application.DTOs;

public class LeaveBalanceItemDto
{
    public int LeaveTypeId { get; set; }
    public string LeaveTypeName { get; set; } = string.Empty;
    public string LeaveCode { get; set; } = string.Empty;
    public string EmployeeCategory { get; set; } = string.Empty;
    public int Year { get; set; }
    public int AnnualEntitlementDays { get; set; }
    public decimal MonthlyAccrualRate { get; set; }
    public bool AutoAccrual { get; set; }
    public bool AdjustOnLeaveTaken { get; set; }
    public bool CarryForward { get; set; }
    public bool IsUnlimited { get; set; }
    public decimal AccruedDays { get; set; }
    public decimal CarriedForwardDays { get; set; }
    public decimal ManualAdjustmentDays { get; set; }
    public decimal UsedDays { get; set; }
    public decimal AvailableDays { get; set; }
    public int? LastAccruedMonth { get; set; }
    public int? LastAccruedYear { get; set; }
}

public class EmployeeLeaveSummaryDto
{
    public int EmployeeId { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string Designation { get; set; } = string.Empty;
    public string EmployeeCategory { get; set; } = string.Empty;
    public DateTime JoiningDate { get; set; }
    public List<LeaveBalanceItemDto> Balances { get; set; } = new();

    public decimal TotalAvailableDays => Balances.Where(b => !b.IsUnlimited).Sum(b => b.AvailableDays);
    public decimal TotalAccruedDays => Balances.Where(b => !b.IsUnlimited).Sum(b => b.AccruedDays + b.CarriedForwardDays + b.ManualAdjustmentDays);
    public decimal TotalUsedDays => Balances.Sum(b => b.UsedDays);
}
