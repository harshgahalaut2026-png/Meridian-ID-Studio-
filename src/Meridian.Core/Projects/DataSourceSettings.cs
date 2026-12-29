namespace Meridian.Core.Projects;

/// <summary>
/// Reference to the spreadsheet a project takes its card data from, plus the field mapping. The records themselves are
/// never stored in the project: they are re-read from the file when the project is opened. Everything here is optional,
/// so projects written before v0.1.7 (no "dataSource" entry) load unchanged.
/// </summary>
public sealed record DataSourceSettings
{
    /// <summary>Full path of the spreadsheet when it was last used.</summary>
    public string? FilePath { get; init; }

    /// <summary>Path relative to the project file (set when saving), used when the absolute path no longer exists.</summary>
    public string? RelativePath { get; init; }

    public int SheetIndex { get; init; }

    /// <summary>Preferred over <see cref="SheetIndex"/> when the sheet still exists (sheets may be reordered).</summary>
    public string? SheetName { get; init; }

    /// <summary>Design field name -> spreadsheet column name. Only choices the user made explicitly are stored.</summary>
    public Dictionary<string, string> Mapping { get; init; } = new();

    /// <summary>Folder that bound image file names are relative to. Empty means the spreadsheet's own folder.</summary>
    public string? ImageFolder { get; init; }

    /// <summary>Equality ignores <see cref="RelativePath"/>, which is derived at save time and must not make a project look edited.</summary>
    public bool Equals(DataSourceSettings? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        if (!string.Equals(FilePath, other.FilePath, StringComparison.Ordinal)
            || SheetIndex != other.SheetIndex
            || !string.Equals(SheetName, other.SheetName, StringComparison.Ordinal)
            || !string.Equals(ImageFolder, other.ImageFolder, StringComparison.Ordinal)
            || Mapping.Count != other.Mapping.Count)
            return false;
        foreach (var (field, column) in Mapping)
            if (!other.Mapping.TryGetValue(field, out var otherColumn) || !string.Equals(column, otherColumn, StringComparison.Ordinal))
                return false;
        return true;
    }

    public override int GetHashCode() => HashCode.Combine(FilePath, SheetIndex, SheetName, ImageFolder, Mapping.Count);
}

public static class DataSourceResolver
{
    /// <summary>
    /// Finds the spreadsheet a project refers to: the stored absolute path first, then the path relative to the project file.
    /// Returns null when neither exists (the project still opens; the data just has to be chosen again).
    /// </summary>
    public static string? Resolve(DataSourceSettings settings, string? projectFilePath)
    {
        if (!string.IsNullOrWhiteSpace(settings.FilePath) && File.Exists(settings.FilePath)) return settings.FilePath;
        if (!string.IsNullOrWhiteSpace(settings.RelativePath) && !string.IsNullOrWhiteSpace(projectFilePath))
        {
            try
            {
                var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectFilePath));
                if (projectDir is not null)
                {
                    var candidate = Path.GetFullPath(Path.Combine(projectDir, settings.RelativePath));
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { /* unusable relative path */ }
        }
        return null;
    }

    /// <summary>Returns a copy whose RelativePath points from the project file's folder to the data file (null when that is not possible).</summary>
    public static DataSourceSettings WithRelativePath(DataSourceSettings settings, string projectFilePath)
    {
        if (string.IsNullOrWhiteSpace(settings.FilePath)) return settings with { RelativePath = null };
        try
        {
            var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectFilePath))!;
            var relative = Path.GetRelativePath(projectDir, Path.GetFullPath(settings.FilePath));
            // GetRelativePath returns the absolute path unchanged when there is no relative route (different drive).
            return settings with { RelativePath = Path.IsPathRooted(relative) ? null : relative };
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return settings with { RelativePath = null };
        }
    }
}
