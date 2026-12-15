using System.Security.Claims;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRAttendanceMVC.Controllers;

[Authorize(Roles = "Employee,HR,Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MyPayslipController : Controller
{
    private readonly IPayrollService _payrollService;
    private readonly IEmployeeService _employeeService;

    public MyPayslipController(IPayrollService payrollService, IEmployeeService employeeService)
    {
        _payrollService = payrollService;
        _employeeService = employeeService;
    }

    private async Task<Employee?> GetCurrentEmployeeAsync()
    {
        var email = (User.FindFirst(ClaimTypes.Email)?.Value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        return await _employeeService.GetEmployeeByEmailAsync(email);
    }

    public async Task<IActionResult> Index(int? year = null)
    {
        var employee = await GetCurrentEmployeeAsync();
        if (employee == null)
        {
            ViewBag.EmployeeLinked = false;
            ViewBag.AvailableYears = Array.Empty<int>();
            ViewBag.SelectedYear = year;
            return View(Array.Empty<Payroll>());
        }

        var allPayslips = await _payrollService.GetPayrollsByEmployeeIdAsync(employee.Id);
        var availableYears = allPayslips
            .Select(p => p.Year)
            .Distinct()
            .OrderByDescending(y => y)
            .ToList();

        var filtered = year.HasValue
            ? allPayslips.Where(p => p.Year == year.Value).ToList()
            : allPayslips.ToList();

        ViewBag.EmployeeLinked = true;
        ViewBag.Employee = employee;
        ViewBag.AvailableYears = availableYears;
        ViewBag.SelectedYear = year;

        return View(filtered);
    }

    public async Task<IActionResult> Details(int id, bool download = false, bool print = false, string? returnUrl = null)
    {
        var employee = await GetCurrentEmployeeAsync();
        if (employee == null)
        {
            return NotFound();
        }

        var payroll = await _payrollService.GetPayrollByIdAsync(id);
        if (payroll == null || payroll.EmployeeId != employee.Id)
        {
            return NotFound();
        }

        bool isPaid = string.Equals(payroll.Status, DomainStatusNames.PayrollPaid, StringComparison.OrdinalIgnoreCase);
        if ((download || print) && !isPaid)
        {
            TempData["Error"] = "Salary slip cannot be downloaded or printed while status is Pending.";
            ViewBag.AutoDownload = false;
            ViewBag.AutoPrint = false;
        }
        else
        {
            ViewBag.AutoDownload = download;
            ViewBag.AutoPrint = print && !download;
        }

        ViewBag.IsEmployeeSelfService = true;
        ViewBag.ReturnUrl = returnUrl;
        return View("~/Views/Payroll/Details.cshtml", payroll);
    }
}
