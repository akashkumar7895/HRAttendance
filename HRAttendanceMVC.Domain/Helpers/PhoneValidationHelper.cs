using System.Text.RegularExpressions;

namespace HRAttendanceMVC.Domain.Helpers;

public static partial class PhoneValidationHelper
{
    public const int MaxDigits = 10;
    public const string ValidationPattern = @"^\d{10}$";
    public const string InvalidPhoneMessage = "Phone number must be exactly 10 digits.";

    [GeneratedRegex(ValidationPattern)]
    private static partial Regex TenDigitsRegex();

    /// <summary>
    /// Trims an optional phone number and verifies it contains exactly 10 digits when provided.
    /// </summary>
    public static bool TryNormalize(string? rawPhone, out string? normalizedPhone, out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(rawPhone))
        {
            normalizedPhone = null;
            errorMessage = string.Empty;
            return true;
        }

        var trimmed = rawPhone.Trim();
        if (!TenDigitsRegex().IsMatch(trimmed))
        {
            normalizedPhone = trimmed;
            errorMessage = InvalidPhoneMessage;
            return false;
        }

        normalizedPhone = trimmed;
        errorMessage = string.Empty;
        return true;
    }
}
