namespace HRAttendanceMVC.Domain.Enums;

public enum UserRole
{
    SuperAdmin,
    Admin,
    HR,
    Employee
}

public enum LeaveStatus
{
    Pending,
    Approved,
    Rejected
}

public enum PayrollStatus
{
    Pending,
    Paid
}

public static class DomainStatusNames
{
    public const string RoleSuperAdmin = nameof(UserRole.SuperAdmin);
    public const string RoleAdmin = nameof(UserRole.Admin);
    public const string RoleHR = nameof(UserRole.HR);
    public const string RoleEmployee = nameof(UserRole.Employee);

    public const string LeavePending = nameof(LeaveStatus.Pending);
    public const string LeaveApproved = nameof(LeaveStatus.Approved);
    public const string LeaveRejected = nameof(LeaveStatus.Rejected);

    public const string PayrollPending = nameof(PayrollStatus.Pending);
    public const string PayrollPaid = nameof(PayrollStatus.Paid);

    public const string AttendancePresent = "Present";
    public const string AttendanceAbsent = "Absent";
    public const string AttendanceHalfDay = "Half Day";
    public const string AttendanceLeave = "Leave";
    public const string AttendanceWfh = "Work From Home";

    public const string SourceWebPortal = "Web Portal";
    public const string SourceBiometric = "Biometric Machine";
    public const string SourceManual = "Manual Entry";
    public const string SourceHybrid = "Hybrid";

    public const string EmployeeCategoryPermanent = "Permanent Employees";
    public const string EmployeeCategoryProbational = "Probational Employees";
    public const string EmployeeCategoryContractual = "Contractual Employees";
    public const string EmployeeCategoryUnderTraining = "Under Training Employees";

    public static readonly IReadOnlyList<string> EmployeeCategories = new[]
    {
        EmployeeCategoryPermanent,
        EmployeeCategoryProbational,
        EmployeeCategoryContractual,
        EmployeeCategoryUnderTraining
    };

    public const string AccrualFrequencyMonthly = "Monthly";
    public const string AccrualFrequencyAnnual = "Annual";

    public const string AccrualStartFromJoiningDate = "FromJoiningDate";
    public const string AccrualStartCalendarYear = "StartOfYear";

    public const string LeaveTxMonthlyAccrual = "MonthlyAccrual";
    public const string LeaveTxCarryForward = "CarryForward";
    public const string LeaveTxLeaveApproved = "LeaveApproved";
    public const string LeaveTxLeaveReversed = "LeaveReversed";
    public const string LeaveTxManualIncrease = "ManualIncrease";
    public const string LeaveTxManualDecrease = "ManualDecrease";

    public static string GetShortCategoryLabel(string? category) => category switch
    {
        EmployeeCategoryPermanent => "Permanent",
        EmployeeCategoryProbational => "Probational",
        EmployeeCategoryContractual => "Contractual",
        EmployeeCategoryUnderTraining => "Under Training",
        _ => category ?? string.Empty
    };

    public static bool TryNormalizeEmployeeCategory(string? category, out string normalized)
    {
        var trimmed = category?.Trim() ?? string.Empty;
        foreach (var valid in EmployeeCategories)
        {
            if (string.Equals(trimmed, valid, StringComparison.OrdinalIgnoreCase))
            {
                normalized = valid;
                return true;
            }
        }

        normalized = string.Empty;
        return false;
    }
}
