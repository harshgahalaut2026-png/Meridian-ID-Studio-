namespace Meridian.Core.Batch;

public sealed record WorkflowState(bool TemplateHasContent, bool HasData, IReadOnlyList<string> UnmappedFields,
    int SelectedRecords, bool AnyOutput, string OutputFolder, bool BackSelected, bool BackHasContent, string? LayoutError);

public sealed record StepProblem(int Step, string Name, string Fix)
{
    public override string ToString() => $"Step {Step}, {Name}: {Fix}";
}

public static class WorkflowCheck
{
    public static IReadOnlyList<StepProblem> Check(WorkflowState s)
    {
        var list = new List<StepProblem>();
        void Add(int step, string name, string fix) => list.Add(new StepProblem(step, name, fix));
        if (!s.TemplateHasContent) Add(1, "Template selection", "Import artwork or add fields in the designer.");
        if (!s.HasData) Add(2, "Data import", "Import an Excel or CSV file.");
        else if (s.UnmappedFields.Count > 0) Add(3, "Field mapping", "Choose a column for: " + string.Join(", ", s.UnmappedFields) + ".");
        if (s.HasData && s.SelectedRecords == 0) Add(7, "Record preview", "Select at least one record.");
        if (!s.AnyOutput) Add(8, "Output configuration", "Select an individual format or printable sheets.");
        if (string.IsNullOrWhiteSpace(s.OutputFolder) || !Path.IsPathFullyQualified(s.OutputFolder.Trim()))
            Add(8, "Output configuration", "Choose an output folder with a full path.");
        if (s.BackSelected && !s.BackHasContent) Add(8, "Output configuration", "The back is selected but empty. Add back content or choose Front only.");
        if (s.LayoutError is not null) Add(9, "Print layout", s.LayoutError);
        return list;
    }
}
