using System.Text.RegularExpressions;

namespace Meridian.Core.Security;

public static class PasswordPolicy
{
    public const int MinLength = 8;
    private static readonly Regex UsernamePattern = new("^[A-Za-z0-9._-]{3,32}$", RegexOptions.Compiled);

    /// <returns>An error message, or null when the password is acceptable.</returns>
    public static string? Validate(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            return $"Password must be at least {MinLength} characters.";
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            return "Password must contain at least one letter and one number.";
        return null;
    }

    public static string? ValidateUsername(string? username) =>
        username is not null && UsernamePattern.IsMatch(username.Trim())
            ? null
            : "Username must be 3-32 characters: letters, numbers, dot, dash or underscore.";
}
