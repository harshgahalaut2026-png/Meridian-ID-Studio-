using Meridian.Core.Design;
using Meridian.Core.Models;

namespace Meridian.Core.Records;

public enum FieldValueState { Ok, Empty, Missing, Invalid }

public sealed record FieldPreviewRow(string Field, BoundFieldUse Use, string? Column, string Value, FieldValueState State, string? Message);

/// <param name="Card">The design with this record's data filled in; null when there is no record to show.</param>
public sealed record RecordPreview(int Index, int Total, BoundCard? Card, IReadOnlyList<FieldPreviewRow> Fields)
{
    public static RecordPreview None { get; } = new(-1, 0, null, Array.Empty<FieldPreviewRow>());

    public bool HasRecord => Card is not null;
    public int Number => Index + 1;
    public bool HasProblems => Fields.Any(f => f.State is FieldValueState.Missing or FieldValueState.Invalid);
    public IReadOnlyList<BindingIssue> Issues => Card?.Issues ?? Array.Empty<BindingIssue>();
}

public static class RecordPreviewBuilder
{
    /// <summary>Binds one real record into the design (the design itself is never modified) and describes each field's value.</summary>
    public static RecordPreview Build(CardDesign design, MappingPlan plan, TabularData? table, int index, string? imageFolder)
    {
        if (table is null || table.Rows.Count == 0) return RecordPreview.None;
        if (index < 0 || index >= table.Rows.Count) index = Math.Clamp(index, 0, table.Rows.Count - 1);

        var record = RecordBinder.GetRecord(table, index);
        var card = RecordBinder.Bind(design, plan.Mapping, record, imageFolder);
        var rows = new List<FieldPreviewRow>();

        foreach (var field in DesignFields.Collect(design))
        {
            var column = plan.Mapping.ColumnFor(field.Name);
            var issue = card.Issues.FirstOrDefault(i => string.Equals(i.Field, field.Name, StringComparison.OrdinalIgnoreCase));
            var value = column is not null && record.Values.TryGetValue(column, out var v) ? v : string.Empty;

            FieldValueState state;
            if (issue is { Kind: BindingIssueKind.MissingColumn }) state = FieldValueState.Missing;
            else if (issue is { Kind: BindingIssueKind.EmptyValue }) state = FieldValueState.Empty;
            else if (issue is not null) state = FieldValueState.Invalid;
            else if (column is null) state = FieldValueState.Missing;
            else if (string.IsNullOrWhiteSpace(value)) state = FieldValueState.Empty;
            else state = FieldValueState.Ok;

            rows.Add(new FieldPreviewRow(field.Name, field.Use, column, value, state, issue?.Message));
        }
        return new RecordPreview(index, table.Rows.Count, card, rows);
    }
}

public static class RecordSelection
{
    /// <summary>Record indices for a 1-based inclusive range. Null bounds mean "from the first" / "to the last".</summary>
    public static IReadOnlyList<int> Range(int total, int? fromNumber, int? toNumber)
    {
        if (total <= 0) throw new ArgumentException("There are no records to generate.");
        var from = fromNumber ?? 1;
        var to = toNumber ?? total;
        if (from < 1 || from > total) throw new ArgumentException($"The first record must be between 1 and {total}.");
        if (to < 1 || to > total) throw new ArgumentException($"The last record must be between 1 and {total}.");
        if (to < from) throw new ArgumentException("The last record cannot be before the first record.");
        return Enumerable.Range(from - 1, to - from + 1).ToList();
    }
}
