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

public enum AttendanceStatus
{
    Present,
    Absent,
    HalfDay,
    Leave,
    WorkFromHome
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
}
