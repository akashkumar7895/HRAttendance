using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Helpers;
using HRAttendanceMVC.Infrastructure.Data;        
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;               
using System.Security.Claims;                       

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR,Employee")]
[RequirePermission(PermissionConstants.LeaveRequests)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LeaveRequestController : Controller
{
    private readonly ILeaveRequestService _leaveRequestService;
    private readonly IEmployeeService _employeeService;
    private readonly ILeaveTypeService _leaveTypeService;
    private readonly IAuditLogService _auditLogService;
    private readonly AppDbContext _db;
    private readonly ILeaveBalanceService? _leaveBalanceService;

    public LeaveRequestController(
        ILeaveRequestService leaveRequestService,
        IEmployeeService employeeService,
        ILeaveTypeService leaveTypeService,
        IAuditLogService auditLogService,
        AppDbContext db,
        ILeaveBalanceService? leaveBalanceService = null)
    {
        _leaveRequestService = leaveRequestService;
        _employeeService = employeeService;
        _leaveTypeService = leaveTypeService;
        _auditLogService = auditLogService;
        _db = db;
        _leaveBalanceService = leaveBalanceService;
    }

    // ---------- helpers ----------
    private bool IsEmployeeRole => User.IsInRole("Employee");
    private bool IsSuperAdmin => User.IsInRole("SuperAdmin");
    private int CurrentActorUserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private int CurrentHrUserId => PermissionConstants.GetOrganizationScopeId(User) ?? 0;
    private int? EffectiveHrScopeId => (!IsSuperAdmin && !IsEmployeeRole) ? PermissionConstants.GetOrganizationScopeId(User) : null;

    private async Task<int?> GetMyEmployeeIdAsync()
    {
        var email = (User.FindFirst(ClaimTypes.Email)?.Value ?? "").Trim().ToLower();
        if (string.IsNullOrWhiteSpace(email)) return null;
        var emp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Email.ToLower() == email);
        return emp?.Id;
    }
    // ----------------------------------

    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> Index(string? status = null)
    {
        var data = await _leaveRequestService.GetAllLeaveRequestsAsync(EffectiveHrScopeId);

        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            data = myId.HasValue
                ? data.Where(x => x.EmployeeId == myId.Value).ToList()
                : new List<LeaveRequest>();
        }
        else if (!IsSuperAdmin && CurrentHrUserId > 0)
        {
            data = data.Where(x => x.Employee != null && x.Employee.HrUserId == CurrentHrUserId).ToList();
        }

        var selectedStatus = status?.Trim().ToLowerInvariant() switch
        {
            "approved" => DomainStatusNames.LeaveApproved,
            "rejected" => DomainStatusNames.LeaveRejected,
            "pending" => DomainStatusNames.LeavePending,
            _ => "All"
        };

        if (!string.Equals(selectedStatus, "All", StringComparison.OrdinalIgnoreCase))
        {
            data = data.Where(x => string.Equals(x.Status?.Trim(), selectedStatus, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        ViewBag.SelectedStatus = selectedStatus;
        return View(data);
    }

    [HttpGet]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> ExportCsv(DateTime? fromDate, DateTime? toDate, string? status)
    {
        var today = TimeHelper.Today;
        var start = (fromDate ?? new DateTime(today.Year, today.Month, 1)).Date;
        var end = (toDate ?? today).Date;
        if (end < start)
        {
            (start, end) = (end, start);
        }
        var endExclusive = end.AddDays(1);

        var data = await _leaveRequestService.GetAllLeaveRequestsAsync(EffectiveHrScopeId);

        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            data = myId.HasValue
                ? data.Where(x => x.EmployeeId == myId.Value).ToList()
                : new List<LeaveRequest>();
        }
        else if (!IsSuperAdmin && CurrentHrUserId > 0)
        {
            data = data.Where(x => x.Employee != null && x.Employee.HrUserId == CurrentHrUserId).ToList();
        }

        // Filter leaves overlapping the selected From-To date range
        var filtered = data
            .Where(x => x.ToDate.Date >= start && x.FromDate.Date < endExclusive)
            .ToList();

        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "All", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered
                .Where(x => string.Equals(x.Status, status.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var headers = new[]
        {
            "Employee Code", "Employee Name", "Department",
            "Leave Type", "From Date", "To Date", "Total Days", "Reason", "Status", "Applied On"
        };

        var csvBytes = CsvExportHelper.BuildCsv(filtered, headers, x => new[]
        {
            x.Employee?.EmployeeCode ?? "",
            x.Employee?.FullName ?? "",
            x.Employee?.Department ?? "",
            x.LeaveType?.Name ?? "",
            // Leading space keeps dates as text in Excel so narrow default columns do not render "########".
            " " + x.FromDate.ToString("dd-MM-yyyy"),
            " " + x.ToDate.ToString("dd-MM-yyyy"),
            x.TotalDays.ToString(),
            x.Reason ?? "",
            x.Status,
            " " + x.CreatedAt.ToString("dd-MM-yyyy HH:mm")
        });

        var fileName = $"LeaveRequests_{start:yyyy-MM-dd}_to_{end:yyyy-MM-dd}.csv";
        return File(csvBytes, "text/csv; charset=utf-8", fileName);
    }

    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Create()
    {
        await LoadLists();

        var model = new LeaveRequest { FromDate = DateTime.Today, ToDate = DateTime.Today };

        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            if (myId.HasValue) model.EmployeeId = myId.Value;
        }

        return View(model);
    }

    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Create(LeaveRequest model)
    {
        if (IsEmployeeRole)
        {
            var myId = await GetMyEmployeeIdAsync();
            if (!myId.HasValue) return NotFound();
            model.EmployeeId = myId.Value;
            ModelState.Remove(nameof(LeaveRequest.EmployeeId));
        }
        else if (!IsSuperAdmin && CurrentHrUserId > 0)
        {
            var emp = await _employeeService.GetEmployeeByIdAsync(model.EmployeeId);
            if (emp == null || emp.HrUserId != CurrentHrUserId)
            {
                ModelState.AddModelError(nameof(LeaveRequest.EmployeeId), "Selected employee is not assigned to your account.");
            }
        }

        if (!ModelState.IsValid)
        {
            await LoadLists();
            return View(model);
        }

        var result = await _leaveRequestService.CreateLeaveRequestAsync(model);
        if (!result.Success)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Key, error.Value);
            }
            if (result.Errors.Count == 0 && !string.IsNullOrEmpty(result.Message))
            {
                ModelState.AddModelError(string.Empty, result.Message);
            }

            await LoadLists();
            return View(model);
        }

        TempData["Success"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Admin,HR")]
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> UpdateStatus(int id, string status, string? returnUrl = null)
    {
        if (!IsSuperAdmin && CurrentHrUserId > 0)
        {
            var req = await _leaveRequestService.GetLeaveRequestByIdAsync(id);
            if (req == null) return NotFound();
            if (req.Employee != null && req.Employee.HrUserId != CurrentHrUserId)
            {
                TempData["Error"] = "Unauthorized to update this leave request.";
                return (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                    ? LocalRedirect(returnUrl)
                    : RedirectToAction(nameof(Index));
            }
        }

        var result = await _leaveRequestService.UpdateStatusAsync(id, status);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
        }
        else
        {
            await _auditLogService.LogAsync(
                "LeaveStatusUpdated",
                userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "LeaveRequest",
                entityId: id.ToString(),
                details: $"Updated leave request #{id} status to {status}.");
            TempData["Success"] = result.Message;
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Admin,HR")]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, string? returnUrl = null)
    {
        var req = await _leaveRequestService.GetLeaveRequestByIdAsync(id);
        if (req == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && req.Employee != null && req.Employee.HrUserId != CurrentHrUserId)
            return NotFound();

        await LoadListsForEdit();
        ViewBag.ReturnUrl = returnUrl;
        return View(req);
    }

    [Authorize(Roles = "Admin,HR")]
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, LeaveRequest model, string? returnUrl = null)
    {
        if (id != model.Id) return BadRequest();

        var existing = await _leaveRequestService.GetLeaveRequestByIdAsync(id);
        if (existing == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && existing.Employee != null && existing.Employee.HrUserId != CurrentHrUserId)
            return NotFound();

        if (!IsSuperAdmin && CurrentHrUserId > 0)
        {
            var emp = await _employeeService.GetEmployeeByIdAsync(model.EmployeeId);
            if (emp == null || emp.HrUserId != CurrentHrUserId)
            {
                ModelState.AddModelError(nameof(LeaveRequest.EmployeeId), "Selected employee is not assigned to your account.");
            }
        }

        if (!ModelState.IsValid)
        {
            await LoadListsForEdit();
            ViewBag.ReturnUrl = returnUrl;
            return View(model);
        }

        var result = await _leaveRequestService.UpdateLeaveRequestAsync(id, model);
        if (!result.Success)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Key, error.Value);
            }
            if (result.Errors.Count == 0 && !string.IsNullOrEmpty(result.Message))
            {
                ModelState.AddModelError(string.Empty, result.Message);
            }
            await LoadListsForEdit();
            ViewBag.ReturnUrl = returnUrl;
            return View(model);
        }

        await _auditLogService.LogAsync(
            "LeaveRequestUpdated",
            userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
            actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
            actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
            entityType: "LeaveRequest",
            entityId: id.ToString(),
            details: $"Updated leave request #{id} (Status={model.Status}).");

        TempData["Success"] = result.Message;
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Admin,HR")]
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.LeaveRequests, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Delete(int id, string? returnUrl = null)
    {
        var req = await _leaveRequestService.GetLeaveRequestByIdAsync(id);
        if (req == null) return NotFound();
        if (!IsSuperAdmin && CurrentHrUserId > 0 && req.Employee != null && req.Employee.HrUserId != CurrentHrUserId)
            return NotFound();

        var result = await _leaveRequestService.DeleteLeaveRequestAsync(id);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
        }
        else
        {
            await _auditLogService.LogAsync(
                "LeaveRequestDeleted",
                userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "LeaveRequest",
                entityId: id.ToString(),
                details: $"Deleted leave request #{id}.");
            TempData["Success"] = result.Message;
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    private async Task LoadListsForEdit()
    {
        ViewBag.Employees = await _employeeService.GetAllEmployeesAsync(EffectiveHrScopeId);
        ViewBag.LeaveTypes = await _leaveTypeService.GetAllLeaveTypesAsync(EffectiveHrScopeId);
    }

    private async Task LoadLists()
    {
        List<Employee> employees;
        IReadOnlyList<LeaveType> leaveTypes;

        if (IsEmployeeRole)
        {
            var email = (User.FindFirst(ClaimTypes.Email)?.Value ?? "").Trim().ToLower();
            var myEmp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Email.ToLower() == email);
            employees = myEmp != null ? new List<Employee> { myEmp } : new List<Employee>();
            leaveTypes = myEmp != null
                ? (await _leaveTypeService.GetAllLeaveTypesAsync(myEmp.HrUserId))
                    .Where(t => t.IsActive && string.Equals(t.EmployeeCategory, myEmp.EmployeeCategory, StringComparison.OrdinalIgnoreCase))
                    .ToList()
                : new List<LeaveType>();
        }
        else
        {
            employees = (await _employeeService.GetActiveEmployeesAsync(EffectiveHrScopeId)).ToList();
            leaveTypes = (await _leaveTypeService.GetAllLeaveTypesAsync(EffectiveHrScopeId))
                .Where(t => t.IsActive)
                .ToList();
        }

        ViewBag.Employees = employees;
        ViewBag.LeaveTypes = leaveTypes;
        ViewBag.ApprovedLeaveDays = await BuildApprovedLeaveDaysMapAsync(employees);

        var balMap = new Dictionary<int, Dictionary<int, object>>();
        if (_leaveBalanceService != null)
        {
            foreach (var emp in employees)
            {
                var summary = await _leaveBalanceService.GetEmployeeLeaveSummaryAsync(emp.Id);
                if (summary != null)
                {
                    balMap[emp.Id] = summary.Balances.ToDictionary(
                        b => b.LeaveTypeId,
                        b => (object)new
                        {
                            accrued = b.AccruedDays,
                            carriedForward = b.CarriedForwardDays,
                            manual = b.ManualAdjustmentDays,
                            used = b.UsedDays,
                            available = b.AvailableDays,
                            annual = b.AnnualEntitlementDays,
                            monthlyRate = b.MonthlyAccrualRate,
                            autoAccrual = b.AutoAccrual,
                            isUnlimited = b.IsUnlimited
                        });
                }
            }
        }
        ViewBag.LeaveBalanceDetails = balMap;
    }

    private async Task<Dictionary<int, Dictionary<int, int>>> BuildApprovedLeaveDaysMapAsync(IEnumerable<Employee> employees)
    {
        var empIds = employees.Select(e => e.Id).ToList();
        if (empIds.Count == 0)
        {
            return new Dictionary<int, Dictionary<int, int>>();
        }

        var approvedLeaves = await _db.LeaveRequests
            .AsNoTracking()
            .Where(r => empIds.Contains(r.EmployeeId) && r.Status == DomainStatusNames.LeaveApproved)
            .ToListAsync();

        return approvedLeaves
            .GroupBy(r => r.EmployeeId)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(r => r.LeaveTypeId)
                      .ToDictionary(tg => tg.Key, tg => tg.Sum(r => r.TotalDays)));
    }
}