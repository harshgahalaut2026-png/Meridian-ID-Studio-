using Meridian.Core.Design;

namespace Meridian.Core.Projects;

/// <summary>Constants of the native Meridian project container (a ZIP with project.json and assets/).</summary>
public static class ProjectFormat
{
    /// <summary>Version written by this build. Increase it when project.json changes incompatibly and add a migration.</summary>
    public const int CurrentVersion = 1;
    public const int MinSupportedVersion = 1;
    public const string Extension = ".meridian";
    public const string ManifestEntry = "project.json";
    public const string AssetFolder = "assets/";
    /// <summary>Prefix of image references that point to an embedded asset inside the container.</summary>
    public const string AssetPrefix = "asset:";
    public const long MaxAssetBytes = 50L * 1024 * 1024;
    public const long MaxManifestBytes = 20L * 1024 * 1024;
    /// <summary>Limit for all embedded images together. Enforced on save too, so a saved project can always be opened.</summary>
    public const long MaxTotalAssetBytes = 500L * 1024 * 1024;
    public const int MaxEntries = 2000;
}

public sealed record MeridianProject
{
    public int FormatVersion { get; init; } = ProjectFormat.CurrentVersion;
    public string Name { get; init; } = "Untitled card";
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime ModifiedUtc { get; init; } = DateTime.UtcNow;
    public string? CreatedWith { get; init; }
    public CardDesign Design { get; init; } = new();
    /// <summary>Spreadsheet reference and field mapping (added in 0.1.7; absent in older projects, which load with null).</summary>
    public DataSourceSettings? DataSource { get; init; }
    /// <summary>Export and print choices (added in 1.0.0; absent in older projects, which load with null).</summary>
    public OutputSettings? Output { get; init; }
}

/// <summary>The file is not a usable Meridian project (damaged, wrong type, or from a newer version). The message is safe to show to users.</summary>
public sealed class ProjectFormatException : Exception
{
    public ProjectFormatException(string message, Exception? inner = null) : base(message, inner) { }
}

public enum IssueSeverity { Warning, Error }

public sealed record ProjectIssue(IssueSeverity Severity, string Message, Guid? ElementId = null);

/// <param name="MissingAssets">Image files that were referenced but not found; the reference is kept so the user can relink.</param>
/// <param name="EmbeddedAssets">Number of distinct image files stored inside the container.</param>
public sealed record SaveResult(IReadOnlyList<string> MissingAssets, int EmbeddedAssets);

public sealed record LoadResult(MeridianProject Project, IReadOnlyList<string> Warnings, IReadOnlyList<ProjectIssue> Issues);
