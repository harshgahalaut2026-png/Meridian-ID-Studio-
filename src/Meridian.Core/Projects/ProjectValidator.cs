using Meridian.Core.Design;

namespace Meridian.Core.Projects;

public static class ProjectValidator
{
    /// <summary>Checks a project for problems that would break editing, preview or printing. Errors need fixing; warnings are advisory.</summary>
    public static IReadOnlyList<ProjectIssue> Validate(MeridianProject project, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var issues = new List<ProjectIssue>();
        var design = project.Design;

        if (string.IsNullOrWhiteSpace(project.Name))
            issues.Add(new ProjectIssue(IssueSeverity.Warning, "The project has no name."));
        if (!design.Size.IsValid)
            issues.Add(new ProjectIssue(IssueSeverity.Error,
                $"Card size {design.Size.WidthMm} x {design.Size.HeightMm} mm is outside the supported range {CardSize.MinMm}-{CardSize.MaxMm} mm."));

        var seenIds = new HashSet<Guid>();
        foreach (var (side, surface) in new[] { (CardSide.Front, design.Front), (CardSide.Back, design.Back) })
        {
            if (!ColorHex.IsValid(surface.BackgroundColorHex))
                issues.Add(new ProjectIssue(IssueSeverity.Error, $"{side}: the background colour '{surface.BackgroundColorHex}' is not valid."));

            foreach (var e in surface.Elements)
            {
                var label = $"{side}: {(string.IsNullOrWhiteSpace(e.Name) ? e.Kind : e.Name)}";
                void Error(string msg) => issues.Add(new ProjectIssue(IssueSeverity.Error, $"{label} - {msg}", e.Id));
                void Warn(string msg) => issues.Add(new ProjectIssue(IssueSeverity.Warning, $"{label} - {msg}", e.Id));

                if (!seenIds.Add(e.Id)) Error("its id is used by more than one object.");
                if (!double.IsFinite(e.X) || !double.IsFinite(e.Y) || !double.IsFinite(e.Width) || !double.IsFinite(e.Height) || !double.IsFinite(e.RotationDeg))
                    Error("position, size or rotation is not a valid number.");
                else if (e.Width < DesignEditor.MinElementMm || e.Height < DesignEditor.MinElementMm)
                    Error($"it is smaller than {DesignEditor.MinElementMm} mm.");

                switch (e)
                {
                    case TextElement t:
                        if (!ColorHex.IsValid(t.ColorHex)) Error($"text colour '{t.ColorHex}' is not valid.");
                        if (!(t.FontSizePt >= 1 && t.FontSizePt <= 300)) Error("font size must be between 1 and 300 pt.");
                        break;
                    case ShapeElement s:
                        if (!ColorHex.IsValid(s.StrokeColorHex)) Error($"stroke colour '{s.StrokeColorHex}' is not valid.");
                        if (s.FillColorHex is not null && !ColorHex.IsValid(s.FillColorHex)) Error($"fill colour '{s.FillColorHex}' is not valid.");
                        if (!(s.StrokeWidthMm >= 0)) Error("stroke width cannot be negative.");
                        break;
                    case ImageElement i:
                        if (i.BorderColorHex is not null && !ColorHex.IsValid(i.BorderColorHex)) Error($"border colour '{i.BorderColorHex}' is not valid.");
                        if (!InRange(i.CropLeft) || !InRange(i.CropTop) || !InRange(i.CropRight) || !InRange(i.CropBottom)
                            || i.CropLeft + i.CropRight >= 1 || i.CropTop + i.CropBottom >= 1)
                            Error("crop values must be between 0 and 0.95 and leave part of the image visible.");
                        if (!string.IsNullOrWhiteSpace(i.AssetPath) && !i.AssetPath.StartsWith(ProjectFormat.AssetPrefix, StringComparison.Ordinal) && !fileExists(i.AssetPath))
                            Warn($"image file not found: {i.AssetPath}");
                        break;
                    case BarcodeElement b:
                        if (string.IsNullOrEmpty(b.Content) && string.IsNullOrEmpty(b.BoundField)) Warn("it has no value to encode.");
                        break;
                }
            }

            foreach (var lonely in surface.Elements.Where(e => e.GroupId.HasValue).GroupBy(e => e.GroupId!.Value).Where(g => g.Count() == 1))
                issues.Add(new ProjectIssue(IssueSeverity.Warning, $"{side}: a group contains only one object.", lonely.First().Id));

            var outside = DesignAnalysis.FindOutsideCard(design, side);
            if (outside.Count > 0)
                issues.Add(new ProjectIssue(IssueSeverity.Warning, $"{side}: {outside.Count} object(s) extend beyond the card edge and will be clipped."));
        }
        return issues;
    }

    private static bool InRange(double v) => v >= 0 && v <= 0.95;
}
