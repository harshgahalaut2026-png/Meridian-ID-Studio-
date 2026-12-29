using System.Globalization;
using System.Text.RegularExpressions;
using Meridian.Core.Design;

namespace Meridian.Core.Records;

public enum BoundFieldUse { Text, Image, Barcode }

public sealed record BoundField(string Name, BoundFieldUse Use);

/// <summary>
/// Placeholders inside text: {{FieldName}}, optionally followed by filters, for example {{Name|upper}},
/// {{Joined|date:dd MMM yyyy}}, {{Code|pad:6}} or {{Dept|default:General}}, {{Title|suffix:" - "}}, {{Type|if:S=STAFF}}. Filters are a fixed list; nothing is executed.
/// A token with an unknown filter is treated as a field name, so it is reported as a missing column instead of guessed.
/// </summary>
public static class TextTemplate
{
    private static readonly Regex Token = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);

    public static IReadOnlyList<string> Fields(string? template) =>
        string.IsNullOrEmpty(template) ? Array.Empty<string>() : Token.Matches(template).Select(m => Split(m.Groups[1].Value).Field).ToList();

    /// <summary>Replaces each {{Field}} with lookup(field); unknown fields (null) become empty text.</summary>
    public static string Resolve(string template, Func<string, string?> lookup) =>
        Token.Replace(template, m =>
        {
            var (field, filters) = Split(m.Groups[1].Value);
            var value = lookup(field) ?? string.Empty;
            foreach (var (name, argument) in filters) value = Apply(value, name, argument);
            return value;
        });

    private static (string Field, IReadOnlyList<(string Name, string Argument)> Filters) Split(string token)
    {
        var parts = token.Split('|');
        var filters = new List<(string, string)>();
        for (var i = 1; i < parts.Length; i++)
        {
            var colon = parts[i].IndexOf(':');
            var name = (colon < 0 ? parts[i] : parts[i][..colon]).Trim().ToLowerInvariant();
            var argument = colon < 0 ? string.Empty : parts[i][(colon + 1)..];
            // prefix/suffix keep their spaces; quotes protect a space at the very end of a token.
            argument = name is "prefix" or "suffix" ? Unquote(argument) : argument.Trim();
            if (!IsKnown(name, argument)) return (token, Array.Empty<(string, string)>());
            filters.Add((name, argument));
        }
        return (parts[0].Trim(), filters);
    }

    private static string Unquote(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    private static bool IsKnown(string name, string argument) => name switch
    {
        "upper" or "lower" or "title" or "trim" => argument.Length == 0,
        "default" or "prefix" or "suffix" => argument.Length > 0,
        "if" => argument.IndexOf('=') >= 0,
        "date" => argument.Length is > 0 and <= 30,
        "number" => argument.Length is > 0 and <= 20 && !Regex.IsMatch(argument, @"^[A-Za-z]\d{3,}$"),
        "pad" => int.TryParse(argument, out var width) && width is > 0 and <= 64,
        _ => false
    };

    private static string Apply(string value, string name, string argument)
    {
        var invariant = CultureInfo.InvariantCulture;
        try
        {
            switch (name)
            {
                case "upper": return value.ToUpper(CultureInfo.CurrentCulture);
                case "lower": return value.ToLower(CultureInfo.CurrentCulture);
                case "title": return invariant.TextInfo.ToTitleCase(value.ToLower(invariant));
                case "trim": return value.Trim();
                case "default": return string.IsNullOrWhiteSpace(value) ? argument : value;
                // prefix/suffix add nothing to a missing value, so no stray "Dr. " or " years" is printed.
                case "prefix": return string.IsNullOrWhiteSpace(value) ? value : argument + value;
                case "suffix": return string.IsNullOrWhiteSpace(value) ? value : value + argument;
                case "if":
                    var eq = argument.IndexOf('=');
                    return string.Equals(value.Trim(), argument[..eq].Trim(), StringComparison.OrdinalIgnoreCase)
                        ? argument[(eq + 1)..].Trim() : value;
                case "pad": return value.Trim().Length == 0 ? value : value.Trim().PadLeft(int.Parse(argument, invariant), '0');
                case "date":
                    // Only unambiguous ISO dates (what Excel date cells become); "03/04/2026" is left exactly as written.
                    return DateTime.TryParseExact(value.Trim(), new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss" }, invariant, DateTimeStyles.None, out var date)
                        ? date.ToString(argument, invariant) : value;
                case "number":
                    return decimal.TryParse(value.Trim(), NumberStyles.Number, invariant, out var number) ? number.ToString(argument, invariant) : value;
                default: return value;
            }
        }
        catch (FormatException) { return value; }
    }
}

public static class DesignFields
{
    /// <summary>All data fields the design uses (bound text/image/barcode objects and {{tokens}}), in order of first use.</summary>
    public static IReadOnlyList<BoundField> Collect(CardDesign design)
    {
        var result = new List<BoundField>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? name, BoundFieldUse use)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var trimmed = name.Trim();
            if (seen.Add(trimmed)) result.Add(new BoundField(trimmed, use));
        }

        foreach (var surface in new[] { design.Front, design.Back })
            foreach (var e in surface.Elements)
                switch (e)
                {
                    case TextElement t:
                        Add(t.BoundField, BoundFieldUse.Text);
                        foreach (var f in TextTemplate.Fields(t.Text)) Add(f, BoundFieldUse.Text);
                        break;
                    case ImageElement i: Add(i.BoundField, BoundFieldUse.Image); break;
                    case BarcodeElement b: Add(b.BoundField, BoundFieldUse.Barcode); break;
                }
        return result;
    }
}

/// <summary>Maps design field names to spreadsheet column names. A field without an entry is looked up by its own name.</summary>
public sealed class ColumnMapping
{
    private readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);

    public ColumnMapping(IEnumerable<KeyValuePair<string, string>>? entries = null)
    {
        if (entries is null) return;
        foreach (var (field, column) in entries)
            if (!string.IsNullOrWhiteSpace(field) && !string.IsNullOrWhiteSpace(column)) _map[field.Trim()] = column;
    }

    public IReadOnlyDictionary<string, string> Map => _map;

    public string? ColumnFor(string field) => _map.TryGetValue(field.Trim(), out var column) ? column : null;

    /// <summary>Returns a copy with the field mapped to the column (null or empty removes the entry).</summary>
    public ColumnMapping With(string field, string? column)
    {
        var copy = new ColumnMapping(_map);
        if (string.IsNullOrWhiteSpace(column)) copy._map.Remove(field.Trim());
        else copy._map[field.Trim()] = column;
        return copy;
    }

    /// <summary>Maps fields to columns with the same name, ignoring case, spaces, dashes and underscores (first column wins).</summary>
    public static ColumnMapping AutoMap(IEnumerable<string> fields, IEnumerable<string> columns)
    {
        var byNormalized = new Dictionary<string, string>();
        foreach (var column in columns) byNormalized.TryAdd(Normalize(column), column);

        var mapping = new ColumnMapping();
        foreach (var field in fields)
            if (byNormalized.TryGetValue(Normalize(field), out var column)) mapping._map[field.Trim()] = column;
        return mapping;
    }

    /// <summary>Fields that point at a column which does not exist in the data.</summary>
    public IReadOnlyList<string> Unmapped(IEnumerable<string> fields, IEnumerable<string> columns)
    {
        var existing = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
        return fields.Where(f => !existing.Contains(ColumnFor(f) ?? f.Trim())).ToList();
    }

    private static string Normalize(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
