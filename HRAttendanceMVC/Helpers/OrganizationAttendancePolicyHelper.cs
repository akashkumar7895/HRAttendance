using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HRAttendanceMVC.Helpers;

public readonly record struct OrgAttendanceModes(
    bool AllowBiometric,
    bool AllowWebPunch,
    bool AllowDesktop);

public static class OrganizationAttendancePolicyHelper
{
    public static async Task<int> ResolveOrgAdminUserIdAsync(AppDbContext db, int orgOrHrUserId, CancellationToken ct = default)
    {
        if (orgOrHrUserId <= 0) return 0;

        var u = await db.Users.AsNoTracking()
            .Where(x => x.Id == orgOrHrUserId)
            .Select(x => new { x.Id, x.Role, x.OrganizationAdminId, x.CreatedByUserId })
            .FirstOrDefaultAsync(ct);

        if (u == null) return orgOrHrUserId;
        if (u.OrganizationAdminId.HasValue && u.OrganizationAdminId.Value > 0)
            return u.OrganizationAdminId.Value;

        if (string.Equals(u.Role, DomainStatusNames.RoleHR, StringComparison.OrdinalIgnoreCase)
            && u.CreatedByUserId.HasValue && u.CreatedByUserId.Value > 0)
        {
            var creator = await db.Users.AsNoTracking()
                .Where(x => x.Id == u.CreatedByUserId.Value)
                .Select(x => new { x.Id, x.Role, x.OrganizationAdminId })
                .FirstOrDefaultAsync(ct);

            if (creator != null && !string.Equals(creator.Role, DomainStatusNames.RoleSuperAdmin, StringComparison.OrdinalIgnoreCase))
            {
                return creator.OrganizationAdminId ?? creator.Id;
            }
        }

        return u.Id;
    }

    public static async Task<OrgAttendanceModes> GetModesForOrgAsync(AppDbContext? db, int orgOrHrUserId, CancellationToken ct = default)
    {
        if (db == null || orgOrHrUserId <= 0)
            return new OrgAttendanceModes(true, true, true);

        var targetUserId = await ResolveOrgAdminUserIdAsync(db, orgOrHrUserId, ct);
        var flags = await db.Users.AsNoTracking()
            .Where(x => x.Id == targetUserId)
            .Select(x => new { x.AllowEmployeeBiometric, x.AllowEmployeeWebPunch, x.AllowEmployeeDesktop })
            .FirstOrDefaultAsync(ct);

        if (flags == null)
            return new OrgAttendanceModes(true, true, true);

        return new OrgAttendanceModes(flags.AllowEmployeeBiometric, flags.AllowEmployeeWebPunch, flags.AllowEmployeeDesktop);
    }

    public static async Task<OrgAttendanceModes> GetModesForEmployeeAsync(AppDbContext? db, int employeeId, CancellationToken ct = default)
    {
        if (db == null || employeeId <= 0)
            return new OrgAttendanceModes(true, true, true);

        var hrUserId = await db.Employees.AsNoTracking()
            .Where(e => e.Id == employeeId)
            .Select(e => e.HrUserId)
            .FirstOrDefaultAsync(ct);

        return await GetModesForOrgAsync(db, hrUserId, ct);
    }
}
