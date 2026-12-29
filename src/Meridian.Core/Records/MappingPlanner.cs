using Meridian.Core.Design;

namespace Meridian.Core.Records;

public enum MappingStatus
{
    /// <summary>The user chose this column and it exists in the data.</summary>
    Mapped,
    /// <summary>No explicit choice: a column with a matching name was found automatically.</summary>
    AutoMatched,
    /// <summary>No usable column. Records will show empty text or be reported as problems.</summary>
    Missing
}

public sealed record MappingEntry(string Field, BoundFieldUse Use, string? Column, MappingStatus Status, string Note);

/// <param name="Mapping">Effective mapping to bind records with (explicit choices that exist plus automatic matches).</param>
/// <param name="Warnings">Problems in the design itself, such as a {{placeholder that is never closed.</param>
public sealed record MappingPlan(IReadOnlyList<MappingEntry> Entries, ColumnMapping Mapping, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<string> MissingFields => Entries.Where(e => e.Status == MappingStatus.Missing).Select(e => e.Field).ToList();
    public bool IsComplete => Entries.All(e => e.Status != MappingStatus.Missing);
    public bool HasFields => Entries.Count > 0;
}

public static class MappingPlanner
{
    /// <summary>
    /// Works out, for every field the design uses ({{placeholders}} and bound text / barcode / QR / image objects),
    /// which spreadsheet column feeds it. Explicit choices win; fields without a (valid) choice are matched by name
    /// ignoring case, spaces, dashes and underscores.
    /// </summary>
    public static MappingPlan Build(CardDesign design, ColumnMapping explicitMapping, IReadOnlyList<string> columns)
    {
        var fields = DesignFields.Collect(design);
        var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in columns) existing.TryAdd(c, c);

        var auto = ColumnMapping.AutoMap(fields.Select(f => f.Name), columns);
        var entries = new List<MappingEntry>();
        var effective = new List<KeyValuePair<string, string>>();

        foreach (var field in fields)
        {
            var chosen = explicitMapping.ColumnFor(field.Name);
            if (chosen is not null && existing.TryGetValue(chosen, out var realColumn))
            {
                entries.Add(new MappingEntry(field.Name, field.Use, realColumn, MappingStatus.Mapped, $"Uses column '{realColumn}'."));
                effective.Add(new(field.Name, realColumn));
                continue;
            }

            var matched = auto.ColumnFor(field.Name);
            if (matched is not null)
            {
                var note = chosen is null
                    ? $"Matched automatically to column '{matched}'."
                    : $"Column '{chosen}' is not in this data; matched automatically to '{matched}'.";
                entries.Add(new MappingEntry(field.Name, field.Use, matched, MappingStatus.AutoMatched, note));
                effective.Add(new(field.Name, matched));
                continue;
            }

            entries.Add(new MappingEntry(field.Name, field.Use, null, MappingStatus.Missing,
                chosen is null ? "No column with this name. Choose one." : $"Column '{chosen}' is not in this data. Choose another."));
        }

        return new MappingPlan(entries, new ColumnMapping(effective), PlaceholderCheck.FindProblems(design));
    }
}

public static class PlaceholderCheck
{
    /// <summary>Finds text objects whose braces do not form complete {{Field}} placeholders (they would print literally).</summary>
    public static IReadOnlyList<string> FindProblems(CardDesign design)
    {
        var problems = new List<string>();
        foreach (var (side, surface) in new[] { (CardSide.Front, design.Front), (CardSide.Back, design.Back) })
            foreach (var e in surface.Elements)
            {
                if (e is not TextElement t || string.IsNullOrEmpty(t.Text) || !string.IsNullOrWhiteSpace(t.BoundField)) continue;
                var opens = CountOccurrences(t.Text, "{{");
                var closes = CountOccurrences(t.Text, "}}");
                var complete = TextTemplate.Fields(t.Text).Count;
                if (opens != closes || opens != complete)
                {
                    var label = string.IsNullOrWhiteSpace(t.Name) ? "Text" : t.Name;
                    problems.Add($"{side}: '{label}' has an incomplete or empty {{{{placeholder}}}} and will print the braces as written.");
                }
            }
        return problems;
    }

    private static int CountOccurrences(string text, string token)
    {
        var count = 0;
        for (var i = text.IndexOf(token, StringComparison.Ordinal); i >= 0; i = text.IndexOf(token, i + token.Length, StringComparison.Ordinal)) count++;
        return count;
    }
}
