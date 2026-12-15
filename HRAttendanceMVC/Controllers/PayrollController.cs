using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Helpers;
using HRAttendanceMVC.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.Security.Claims;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Admin,HR")]
[RequirePermission(PermissionConstants.Payroll)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PayrollController : Controller
{
    private readonly IPayrollService _payrollService;
    private readonly IEmployeeService _employeeService;
    private readonly IAuditLogService _auditLogService;

    public PayrollController(IPayrollService payrollService, IEmployeeService employeeService, IAuditLogService auditLogService)
    {
        _payrollService  = payrollService;
        _employeeService = employeeService;
        _auditLogService = auditLogService;
    }

    private bool IsSuperAdmin => User.IsInRole("SuperAdmin");
    private int CurrentActorUserId =>
        int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;
    private int CurrentHrUserId => PermissionConstants.GetOrganizationScopeId(User) ?? CurrentActorUserId;
    private int? EffectiveHrScopeId => PermissionConstants.GetOrganizationScopeId(User);
    private bool CanAccessPayroll(Payroll payroll) =>
        IsSuperAdmin || CurrentHrUserId <= 0 || payroll.HrUserId == CurrentHrUserId
        || (payroll.Employee != null && payroll.Employee.HrUserId == CurrentHrUserId);

    // ================================================================
    // INDEX - List all payroll records
    // ================================================================
    [RequirePermission(PermissionConstants.Payroll, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> Index()
    {
        var payrolls = await _payrollService.GetAllPayrollsAsync(EffectiveHrScopeId);
        return View(payrolls);
    }

    // ================================================================
    // CREATE (GET)
    // ================================================================
    [RequirePermission(PermissionConstants.Payroll, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Create()
    {
        await PopulateDropdownsAsync();
        return View(new Payroll
        {
            Month = DateTime.Today.Month,
            Year  = DateTime.Today.Year
        });
    }

    // ================================================================
    // CREATE (POST)
    // ================================================================
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Payroll, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Create(Payroll payroll)
    {
        // Remove computed/nav properties from validation
        ClearComputedPayrollModelState();

        if (IsSuperAdmin)
        {
            var selectedEmp = await _employeeService.GetEmployeeByIdAsync(payroll.EmployeeId);
            payroll.HrUserId = selectedEmp != null && selectedEmp.HrUserId > 0
                ? selectedEmp.HrUserId
                : (CurrentHrUserId > 0 ? CurrentHrUserId : 1);
        }
        else
        {
            payroll.HrUserId = CurrentHrUserId > 0 ? CurrentHrUserId : 1;
        }

        if (!ModelState.IsValid)
        {
            await PopulateDropdownsAsync(payroll.EmployeeId);
            return View(payroll);
        }

        var result = await _payrollService.CreatePayrollAsync(payroll);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Message ?? "Could not create payroll.");
            await PopulateDropdownsAsync(payroll.EmployeeId);
            return View(payroll);
        }

        TempData["Success"] = result.Message;
        return RedirectToAction(nameof(Index));
    }

    // ================================================================
    // EDIT (GET)
    // ================================================================
    [RequirePermission(PermissionConstants.Payroll, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, string? returnUrl = null)
    {
        var payroll = await _payrollService.GetPayrollByIdAsync(id);
        if (payroll == null)
            return NotFound();

        if (!CanAccessPayroll(payroll))
            return NotFound();

        await PopulateDropdownsAsync(payroll.EmployeeId);
        ViewBag.ReturnUrl = returnUrl;
        return View(payroll);
    }

    // ================================================================
    // EDIT (POST)
    // ================================================================
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Payroll, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Edit(int id, Payroll payroll, string? returnUrl = null)
    {
        if (id != payroll.Id) return BadRequest();

        ClearComputedPayrollModelState();

        var existing = await _payrollService.GetPayrollByIdAsync(id);
        if (existing == null) return NotFound();
        if (!CanAccessPayroll(existing)) return NotFound();
        payroll.HrUserId = existing.HrUserId;

        if (!ModelState.IsValid)
        {
            await PopulateDropdownsAsync(payroll.EmployeeId);
            ViewBag.ReturnUrl = returnUrl;
            return View(payroll);
        }

        var result = await _payrollService.UpdatePayrollAsync(id, payroll);
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Message ?? "Could not update payroll.");
            await PopulateDropdownsAsync(payroll.EmployeeId);
            ViewBag.ReturnUrl = returnUrl;
            return View(payroll);
        }

        TempData["Success"] = result.Message;
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    // ================================================================
    // DELETE (POST)
    // ================================================================
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Payroll, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> Delete(int id, string? returnUrl = null)
    {
        var payroll = await _payrollService.GetPayrollByIdAsync(id);
        if (payroll == null)
            return NotFound();

        if (!CanAccessPayroll(payroll))
            return NotFound();

        var result = await _payrollService.DeletePayrollAsync(id);
        if (result.Success)
        {
            await _auditLogService.LogAsync(
                "PayrollDeleted",
                userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "Payroll",
                entityId: id.ToString(),
                details: $"Deleted payroll #{id}.");
        }
        TempData[result.Success ? "Success" : "Error"] = result.Message;

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    // ================================================================
    // MARK AS PAID (POST)
    // ================================================================
    [HttpPost, ValidateAntiForgeryToken]
    [RequirePermission(PermissionConstants.Payroll, PermissionConstants.PermissionAccess.Edit)]
    public async Task<IActionResult> MarkAsPaid(int id, string? returnUrl = null)
    {
        var payroll = await _payrollService.GetPayrollByIdAsync(id);
        if (payroll == null)
            return NotFound();

        if (!CanAccessPayroll(payroll))
            return NotFound();

        var result = await _payrollService.MarkAsPaidAsync(id);
        if (result.Success)
        {
            await _auditLogService.LogAsync(
                "PayrollPaid",
                userId: CurrentActorUserId > 0 ? CurrentActorUserId : null,
                actorEmail: User.FindFirst(ClaimTypes.Email)?.Value,
                actorRole: User.FindFirst(ClaimTypes.Role)?.Value,
                entityType: "Payroll",
                entityId: id.ToString(),
                details: $"Marked payroll #{id} as Paid.");
        }
        TempData[result.Success ? "Success" : "Error"] = result.Message;

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    // ================================================================
    // DETAILS (GET) - Employee payroll slip / Download PDF
    // ================================================================
    [RequirePermission(PermissionConstants.Payroll, PermissionConstants.PermissionAccess.Read)]
    public async Task<IActionResult> Details(int id, bool download = false)
    {
        var payroll = await _payrollService.GetPayrollByIdAsync(id);
        if (payroll == null)
            return NotFound();

        if (!CanAccessPayroll(payroll))
            return NotFound();

        bool isPaid = string.Equals(payroll.Status, HRAttendanceMVC.Domain.Enums.DomainStatusNames.PayrollPaid, StringComparison.OrdinalIgnoreCase);
        if (download && !isPaid)
        {
            TempData["Error"] = "Salary slip cannot be downloaded while status is Pending. Mark it as Paid first.";
            ViewBag.AutoDownload = false;
        }
        else
        {
            ViewBag.AutoDownload = download;
        }

        return View(payroll);
    }

    private void ClearComputedPayrollModelState()
    {
        ModelState.Remove(nameof(Payroll.Employee));
        ModelState.Remove(nameof(Payroll.NetSalary));
        ModelState.Remove(nameof(Payroll.MonthName));
        ModelState.Remove(nameof(Payroll.SlipNo));
        ModelState.Remove(nameof(Payroll.CustomFields));
        ModelState.Remove(nameof(Payroll.CustomEarningsTotal));
        ModelState.Remove(nameof(Payroll.CustomDeductionsTotal));
        ModelState.Remove(nameof(Payroll.TotalEarnings));
        ModelState.Remove(nameof(Payroll.TotalDeductions));
    }

    // ================================================================
    // HELPER - Populate Employee dropdown
    // ================================================================
    private async Task PopulateDropdownsAsync(int? selectedEmployeeId = null)
    {
        var employees = await _employeeService.GetAllEmployeesAsync(EffectiveHrScopeId);
        ViewBag.EmployeeList = new SelectList(
            employees.Select(e => new { e.Id, Name = e.FullName + " (" + e.EmployeeCode + ")" }),
            "Id", "Name",
            selectedEmployeeId);

        // Month list
        ViewBag.MonthList = new SelectList(
            Enumerable.Range(1, 12).Select(m => new
            {
                Value = m,
                Text  = new DateTime(2000, m, 1).ToString("MMMM")
            }), "Value", "Text");

        // Year list (last 3 years to next 2)
        int currentYear = DateTime.Today.Year;
        ViewBag.YearList = new SelectList(
            Enumerable.Range(currentYear - 3, 6).Select(y => new { Value = y, Text = y.ToString() }),
            "Value", "Text");
    }
}
