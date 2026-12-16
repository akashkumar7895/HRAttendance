using HRAttendanceMVC.Application.Abstractions;
using HRAttendanceMVC.Application.Interfaces;
using HRAttendanceMVC.Domain.Enities;
using HRAttendanceMVC.Domain.Enums;
using HRAttendanceMVC.Domain.Helpers;

namespace HRAttendanceMVC.Application.Services;

public class EmployeeService : IEmployeeService
{
    private readonly IUnitOfWork _unitOfWork;

    public EmployeeService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IReadOnlyList<Employee>> GetAllEmployeesAsync(int? hrUserId = null)
    {
        return await _unitOfWork.Employees.GetAllOrderedByNameAsync(hrUserId);
    }

    public async Task<IReadOnlyList<Employee>> GetActiveEmployeesAsync(int? hrUserId = null)
    {
        return await _unitOfWork.Employees.GetActiveEmployeesOrderedByNameAsync(hrUserId);
    }

    public async Task<Employee?> GetEmployeeByIdAsync(int id)
    {
        return await _unitOfWork.Employees.GetByIdAsync(id);
    }

    public async Task<Employee?> GetEmployeeByEmailAsync(string email)
    {
        return await _unitOfWork.Employees.GetByEmailAsync(email);
    }

    public async Task<Employee?> EnsureEmployeeProfileForHrAsync(int hrAccountId, string email, string? fullName, int orgScopeId)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var normalizedEmail = email.Trim();
        var existing = await _unitOfWork.Employees.GetByEmailAsync(normalizedEmail);
        if (existing != null)
        {
            return existing;
        }

        var parts = (fullName ?? string.Empty)
            .Trim()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var firstName = parts.Length > 0 ? parts[0] : "HR";
        var lastName = parts.Length > 1 ? string.Join(' ', parts.Skip(1)) : "HR";
        if (firstName.Length > 50) firstName = firstName[..50];
        if (lastName.Length > 50) lastName = lastName[..50];

        int ownerHrUserId = orgScopeId > 0 ? orgScopeId : hrAccountId;
        string baseCode = $"HR-{hrAccountId}";
        if (baseCode.Length > 20) baseCode = baseCode[..20];

        string employeeCode = baseCode;
        for (int suffix = 1; suffix <= 99; suffix++)
        {
            if (await _unitOfWork.Employees.IsCodeUniqueAsync(employeeCode, null, ownerHrUserId))
            {
                break;
            }
            var suffixStr = $"-{suffix}";
            var maxBaseLen = Math.Max(1, 20 - suffixStr.Length);
            employeeCode = (baseCode.Length > maxBaseLen ? baseCode[..maxBaseLen] : baseCode) + suffixStr;
        }

        var hrEmployee = new Employee
        {
            EmployeeCode = employeeCode,
            FirstName = firstName,
            LastName = lastName,
            Email = normalizedEmail,
            Department = "Human Resources",
            Designation = "HR",
            JoiningDate = DateTime.Today,
            IsActive = true,
            HrUserId = ownerHrUserId
        };

        await _unitOfWork.Employees.AddAsync(hrEmployee);
        await _unitOfWork.SaveChangesAsync();
        return hrEmployee;
    }

    private async Task<(bool Success, string? NormalizedSerialNumber, string? ErrorMessage)> ValidateAndNormalizeUniqueSerialNumberAsync(
        string? rawSerialNumber,
        int? excludeEmployeeId,
        int hrUserId)
    {
        var normalizedSerial = string.IsNullOrWhiteSpace(rawSerialNumber) ? null : rawSerialNumber.Trim();
        if (string.IsNullOrEmpty(normalizedSerial))
        {
            return (true, null, null);
        }

        if (normalizedSerial.Length > 50)
        {
            return (false, null, "Employee Serial Number cannot exceed 50 characters.");
        }

        var isSerialUnique = await _unitOfWork.Employees.IsSerialNumberUniqueAsync(normalizedSerial, excludeEmployeeId, hrUserId);
        if (!isSerialUnique)
        {
            return (false, null, "Employee Serial Number already exists for another employee.");
        }

        return (true, normalizedSerial, null);
    }

    private async Task<(bool Success, string? NormalizedPhone, string? ErrorMessage)> ValidateAndNormalizeUniquePhoneAsync(
        string? rawPhone,
        int? excludeEmployeeId,
        int hrUserId)
    {
        if (!PhoneValidationHelper.TryNormalize(rawPhone, out var normalizedPhone, out var phoneError))
        {
            return (false, null, phoneError);
        }

        if (!string.IsNullOrEmpty(normalizedPhone))
        {
            var isPhoneUnique = await _unitOfWork.Employees.IsPhoneUniqueAsync(normalizedPhone, excludeEmployeeId, hrUserId);
            if (!isPhoneUnique)
            {
                return (false, null, "Contact number already exists for another employee.");
            }
        }

        return (true, normalizedPhone, null);
    }

    public async Task<ServiceResult<Employee>> CreateEmployeeAsync(Employee employee)
    {
        if (string.IsNullOrWhiteSpace(employee.EmployeeCode))
        {
            return ServiceResult<Employee>.Failed("Employee Code is required.", nameof(employee.EmployeeCode));
        }

        var isUnique = await _unitOfWork.Employees.IsCodeUniqueAsync(employee.EmployeeCode.Trim(), null, employee.HrUserId);
        if (!isUnique)
        {
            return ServiceResult<Employee>.Failed("Employee Code already exists.", nameof(employee.EmployeeCode));
        }

        var serialCheck = await ValidateAndNormalizeUniqueSerialNumberAsync(employee.EmployeeSerialNumber, null, employee.HrUserId);
        if (!serialCheck.Success)
        {
            return ServiceResult<Employee>.Failed(serialCheck.ErrorMessage!, nameof(employee.EmployeeSerialNumber));
        }

        var phoneCheck = await ValidateAndNormalizeUniquePhoneAsync(employee.Phone, null, employee.HrUserId);
        if (!phoneCheck.Success)
        {
            return ServiceResult<Employee>.Failed(phoneCheck.ErrorMessage!, nameof(employee.Phone));
        }

        if (string.IsNullOrWhiteSpace(employee.EmployeeCategory))
        {
            employee.EmployeeCategory = DomainStatusNames.EmployeeCategoryPermanent;
        }
        else if (!DomainStatusNames.TryNormalizeEmployeeCategory(employee.EmployeeCategory, out var normalizedCategory))
        {
            return ServiceResult<Employee>.Failed("Please select a valid employee category.", nameof(employee.EmployeeCategory));
        }
        else
        {
            employee.EmployeeCategory = normalizedCategory;
        }

        employee.EmployeeCode = employee.EmployeeCode.Trim();
        employee.EmployeeSerialNumber = serialCheck.NormalizedSerialNumber;
        employee.Email = employee.Email.Trim();
        employee.Phone = phoneCheck.NormalizedPhone;
        employee.LastAppraisalDate = employee.LastAppraisalDate?.Date;
        employee.NextAppraisalDate = employee.NextAppraisalDate?.Date;
        await _unitOfWork.Employees.AddAsync(employee);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<Employee>.Ok(employee, "Employee added successfully.");
    }

    public async Task<ServiceResult<Employee>> UpdateEmployeeAsync(int id, Employee employee)
    {
        if (id != employee.Id)
        {
            return ServiceResult<Employee>.Failed("Employee ID mismatch.");
        }

        var existing = await _unitOfWork.Employees.GetByIdAsync(id);
        if (existing == null)
        {
            return ServiceResult<Employee>.Failed("Employee not found.");
        }

        var isUnique = await _unitOfWork.Employees.IsCodeUniqueAsync(employee.EmployeeCode.Trim(), id, existing.HrUserId);
        if (!isUnique)
        {
            return ServiceResult<Employee>.Failed("Employee Code already exists.", nameof(employee.EmployeeCode));
        }

        var serialCheck = await ValidateAndNormalizeUniqueSerialNumberAsync(employee.EmployeeSerialNumber, id, existing.HrUserId);
        if (!serialCheck.Success)
        {
            return ServiceResult<Employee>.Failed(serialCheck.ErrorMessage!, nameof(employee.EmployeeSerialNumber));
        }

        var phoneCheck = await ValidateAndNormalizeUniquePhoneAsync(employee.Phone, id, existing.HrUserId);
        if (!phoneCheck.Success)
        {
            return ServiceResult<Employee>.Failed(phoneCheck.ErrorMessage!, nameof(employee.Phone));
        }

        string normalizedCategory;
        if (string.IsNullOrWhiteSpace(employee.EmployeeCategory))
        {
            normalizedCategory = string.IsNullOrWhiteSpace(existing.EmployeeCategory)
                ? DomainStatusNames.EmployeeCategoryPermanent
                : existing.EmployeeCategory;
        }
        else if (!DomainStatusNames.TryNormalizeEmployeeCategory(employee.EmployeeCategory, out normalizedCategory))
        {
            return ServiceResult<Employee>.Failed("Please select a valid employee category.", nameof(employee.EmployeeCategory));
        }

        existing.EmployeeCode = employee.EmployeeCode.Trim();
        existing.EmployeeSerialNumber = serialCheck.NormalizedSerialNumber;
        existing.FirstName = employee.FirstName.Trim();
        existing.LastName = employee.LastName.Trim();
        existing.Email = employee.Email.Trim();
        existing.Phone = phoneCheck.NormalizedPhone;
        existing.Department = employee.Department.Trim();
        existing.Designation = employee.Designation.Trim();
        existing.EmployeeCategory = normalizedCategory;
        existing.JoiningDate = employee.JoiningDate;
        existing.LastAppraisalDate = employee.LastAppraisalDate?.Date;
        existing.NextAppraisalDate = employee.NextAppraisalDate?.Date;
        existing.IsActive = employee.IsActive;

        _unitOfWork.Employees.Update(existing);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult<Employee>.Ok(existing, "Employee updated successfully.");
    }

    public async Task<ServiceResult> SetActiveStatusAsync(int id, bool isActive)
    {
        var employee = await _unitOfWork.Employees.GetByIdAsync(id);
        if (employee == null)
        {
            return ServiceResult.Failed("Employee not found.");
        }

        if (employee.IsActive == isActive)
        {
            return ServiceResult.Ok(isActive
                ? "Employee is already active."
                : "Employee is already deactivated/archived.");
        }

        employee.IsActive = isActive;
        _unitOfWork.Employees.Update(employee);
        await _unitOfWork.SaveChangesAsync();

        return ServiceResult.Ok(isActive
            ? "Employee reactivated and restored to Active List."
            : "Employee deactivated and moved to Archive. Historical attendance, leave, and payroll data is preserved.");
    }

    public async Task<ServiceResult> DeleteEmployeeAsync(int id)
    {
        var employee = await _unitOfWork.Employees.GetByIdAsync(id);
        if (employee == null)
        {
            return ServiceResult.Failed("Employee not found.");
        }

        var hasRelations = await _unitOfWork.Employees.HasRelatedRecordsAsync(id);
        if (hasRelations)
        {
            return ServiceResult.Failed("Employee cannot be deleted because attendance, leave, or payroll records exist. Please use Deactivate / Archive instead to keep historical data safe.");
        }

        try
        {
            _unitOfWork.Employees.Delete(employee);
            await _unitOfWork.SaveChangesAsync();
            return ServiceResult.Ok("Employee deleted successfully.");
        }
        catch (Exception)
        {
            return ServiceResult.Failed("Unable to delete employee because linked records exist. Please use Deactivate / Archive instead to keep historical data safe.");
        }
    }

    public async Task<ServiceResult> ForceDeleteEmployeeAsync(int id)
    {
        try
        {
            var deleted = await _unitOfWork.Employees.ForceDeleteWithRelatedAsync(id);
            return deleted
                ? ServiceResult.Ok("Employee and linked attendance, leave, and payroll records deleted successfully.")
                : ServiceResult.Failed("Employee not found.");
        }
        catch (Exception)
        {
            return ServiceResult.Failed("Unable to delete employee due to related database constraints. Please use Deactivate / Archive instead.");
        }
    }
}
