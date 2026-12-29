using Meridian.Core.Design;
using Meridian.Core.Models;

namespace Meridian.Core.Records;

public sealed record DuplicateGroup(string Value, IReadOnlyList<int> RecordIndices);

public static class DuplicateFinder
{
    /// <summary>Groups records that share the same value in a column (trimmed, case-insensitive by default; empty values ignored).</summary>
    public static IReadOnlyList<DuplicateGroup> Find(TabularData table, string column, bool ignoreCase = true, bool ignoreEmpty = true)
    {
        var index = -1;
        for (var i = 0; i < table.Columns.Count; i++)
            if (string.Equals(table.Columns[i], column, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        if (index < 0) throw new ArgumentException($"Column '{column}' does not exist.", nameof(column));

        var groups = new Dictionary<string, List<int>>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var value = (index < table.Rows[r].Length ? table.Rows[r][index] : string.Empty).Trim();
            if (ignoreEmpty && value.Length == 0) continue;
            if (!groups.TryGetValue(value, out var list)) groups[value] = list = new List<int>();
            list.Add(r);
        }
        return groups.Where(g => g.Value.Count > 1).Select(g => new DuplicateGroup(g.Key, g.Value)).OrderBy(g => g.RecordIndices[0]).ToList();
    }
}

public sealed record DataCheckReport(
    IReadOnlyList<string> UnmappedFields,
    IReadOnlyList<BindingIssue> Issues,
    IReadOnlyList<DuplicateGroup> Duplicates,
    int RecordsChecked)
{
    public IReadOnlyCollection<int> RecordsWithIssues => Issues.Select(i => i.RecordIndex).Distinct().ToList();
    public bool IsClean => UnmappedFields.Count == 0 && Issues.Count == 0;
}

public static class DataCheck
{
    /// <summary>Binds each record (without keeping the result) to find missing columns, invalid barcodes and missing images before generating cards.</summary>
    public static DataCheckReport Run(
        CardDesign design, ColumnMapping mapping, TabularData table, IEnumerable<int>? recordIndices,
        string? imageBaseDirectory, string? uniqueColumn = null, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var fields = DesignFields.Collect(design).Select(f => f.Name).ToList();
        var unmapped = mapping.Unmapped(fields, table.Columns);

        var issues = new List<BindingIssue>();
        var indices = (recordIndices ?? Enumerable.Range(0, table.Rows.Count)).ToList();
        var done = 0;
        foreach (var index in indices)
        {
            ct.ThrowIfCancellationRequested();
            var record = RecordBinder.GetRecord(table, index);
            issues.AddRange(RecordBinder.Bind(design, mapping, record, imageBaseDirectory).Issues);
            progress?.Report(++done);
        }

        var duplicates = string.IsNullOrWhiteSpace(uniqueColumn) ? Array.Empty<DuplicateGroup>() : DuplicateFinder.Find(table, uniqueColumn);
        return new DataCheckReport(unmapped, issues, duplicates, indices.Count);
    }
}
