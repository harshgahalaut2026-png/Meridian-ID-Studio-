using System.Globalization;
using System.Text.RegularExpressions;

namespace Meridian.Core.Cardholders;

public sealed record FieldError(long FieldId, string Field, string Message);

public static class CardholderValidator
{
    public const int MaxNameLength = 60;
    public const int MaxValueLength = 2000;
    private static readonly Regex Email = new(@"^[^@\s]+@[^@\s.]+(\.[^@\s.]+)+$", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"^\+?[0-9 ()\-.]+$", RegexOptions.Compiled);

    /// <returns>Why the name cannot be used, otherwise null. Braces and '|' would break {{placeholders}}.</returns>
    public static string? FieldNameProblem(string? name, IEnumerable<CardholderField> existing, long ownId = 0)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return "Enter a field name.";
        if (trimmed.Length > MaxNameLength) return $"Field names are limited to {MaxNameLength} characters.";
        if (trimmed.IndexOfAny(new[] { '{', '}', '|' }) >= 0) return "Field names cannot contain { } or |.";
        return existing.Any(f => f.Id != ownId && string.Equals(f.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            ? $"A field named '{trimmed}' already exists." : null;
    }

    /// <returns>Why the value is not acceptable for the field, otherwise null.</returns>
    public static string? ValueProblem(CardholderField field, string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0) return field.Required ? $"{field.Name} is required." : null;
        if (text.Length > MaxValueLength) return $"{field.Name} is limited to {MaxValueLength} characters.";
        return field.Type switch
        {
            FieldType.Number when !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out _)
                => $"{field.Name} must be a number, for example 1250 or 12.5.",
            FieldType.Date when !DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                => $"{field.Name} must be a date written as yyyy-MM-dd, for example 2004-03-27.",
            FieldType.Email when !Email.IsMatch(text) => $"{field.Name} is not a valid email address.",
            FieldType.Phone when !Phone.IsMatch(text) || text.Count(char.IsAsciiDigit) is < 4 or > 20
                => $"{field.Name} must be a phone number (digits, spaces, + - ( ) and dots).",
            _ => null
        };
    }

    public static IReadOnlyList<FieldError> Validate(IEnumerable<CardholderField> fields, Cardholder record)
    {
        var errors = new List<FieldError>();
        foreach (var field in fields)
            if (ValueProblem(field, record.ValueOf(field.Id)) is { } problem)
                errors.Add(new FieldError(field.Id, field.Name, problem));
        return errors;
    }
}
