namespace HRAttendanceMVC.Domain.Helpers;

public static class PasswordPolicyHelper
{
    public static bool IsStrong(string? password, out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            errorMessage = "Password must be at least 8 characters long.";
            return false;
        }

        bool hasUpper = password.Any(char.IsUpper);
        bool hasLower = password.Any(char.IsLower);
        bool hasDigit = password.Any(char.IsDigit);

        if (!hasUpper || !hasLower || !hasDigit)
        {
            errorMessage = "Password must include at least one uppercase letter, one lowercase letter, and one digit.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }
}
