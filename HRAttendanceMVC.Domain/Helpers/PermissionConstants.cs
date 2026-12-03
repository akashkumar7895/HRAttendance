using System.Security.Claims;

namespace HRAttendanceMVC.Domain.Helpers
{
    public static class PermissionConstants
    {
        public const string Employees = "Employees";
        public const string Attendance = "Attendance";
        public const string LeaveTypes = "LeaveTypes";
        public const string LeaveRequests = "LeaveRequests";
        public const string Payroll = "Payroll";
        public const string Engage = "Engage";
        public const string Onboarding = "Onboarding";
        public const string Reports = "Reports";

        public static readonly IReadOnlyList<(string Key, string Label, string Description)> AllModules = new List<(string, string, string)>
        {
            (Employees, "Employees", "Create, edit, and manage employee records"),
            (Attendance, "Attendance", "View and mark daily attendance & punches"),
            (LeaveTypes, "Leave Types", "Configure leave policies and quotas"),
            (LeaveRequests, "Leave Requests", "Submit, approve, or reject leave applications"),
            (Payroll, "Payroll", "Generate, edit, and mark salary payslips"),
            (Engage, "Engage Hub", "Publish announcements, events, and posts"),
            (Onboarding, "Onboarding / Offboarding", "Manage joining and exit checklists"),
            (Reports, "Reports", "Access operational and summary reports")
        };

        public static readonly IReadOnlyList<string> AllRoles = new List<string>
        {
            "SuperAdmin",
            "Admin",
            "HR",
            "Employee"
        };

        public static string GetDefaultPermissionsForRole(string? role)
        {
            return role switch
            {
                "SuperAdmin" => string.Join(",", AllModules.Select(m => m.Key)),
                "Admin" => string.Join(",", AllModules.Select(m => m.Key)),
                "HR" => $"{Employees},{Attendance},{LeaveTypes},{LeaveRequests},{Payroll},{Engage},{Onboarding}",
                "Employee" => $"{Attendance},{LeaveRequests}",
                _ => string.Empty
            };
        }

        public static HashSet<string> ParsePermissions(string? csv, string? role)
        {
            var effectiveCsv = csv == null ? GetDefaultPermissionsForRole(role) : csv;
            return effectiveCsv
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        public static bool HasPermission(ClaimsPrincipal user, string permission)
        {
            if (user == null || user.Identity?.IsAuthenticated != true)
                return false;

            if (user.IsInRole("SuperAdmin"))
                return true;

            var role = user.FindFirst(ClaimTypes.Role)?.Value;
            var permClaim = user.FindFirst("Permissions")?.Value;
            var perms = ParsePermissions(permClaim, role);
            return perms.Contains(permission);
        }

        public static int ResolveOrganizationId(string? role, int userId, int? organizationAdminId, int? createdByUserId = null)
        {
            if (string.Equals(role, "SuperAdmin", StringComparison.OrdinalIgnoreCase))
                return 0;

            if (string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase))
                return organizationAdminId ?? userId;

            if (string.Equals(role, "HR", StringComparison.OrdinalIgnoreCase))
                return organizationAdminId ?? createdByUserId ?? userId;

            return organizationAdminId ?? 0;
        }

        public static int ResolveOrganizationIdForCreator(
            string? role,
            int userId,
            int? organizationAdminId,
            int? createdByUserId,
            string? creatorRole,
            int? creatorOrganizationAdminId = null)
        {
            int? validCreatorOrgId = null;
            if (createdByUserId.HasValue && !string.Equals(creatorRole, "SuperAdmin", StringComparison.OrdinalIgnoreCase))
            {
                validCreatorOrgId = creatorOrganizationAdminId ?? createdByUserId;
            }

            return ResolveOrganizationId(role, userId, organizationAdminId, validCreatorOrgId);
        }

        public static int? GetOrganizationScopeId(ClaimsPrincipal user)
        {
            if (user.IsInRole("SuperAdmin"))
                return null;

            if (int.TryParse(user.FindFirst("OrgId")?.Value, out var orgId) && orgId > 0)
                return orgId;

            if (int.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId) && userId > 0)
                return userId;

            return null;
        }
    }
}
