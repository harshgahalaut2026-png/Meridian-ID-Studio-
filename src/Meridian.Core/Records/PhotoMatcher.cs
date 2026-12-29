namespace Meridian.Core.Records;

/// <summary>
/// Finds the picture a spreadsheet value means when no file has exactly that name. The name must be the same apart from letter
/// case and separators (space, "_", "-", "."); an omitted extension matches any picture type. Separators are not removed, so
/// "1-23" never matches "12-3". The caller uses a result only when there is exactly one.
/// </summary>
public static class PhotoMatcher
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif" };

    private const int MaxCachedFolders = 4;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime Stamp, ILookup<string, string> Files)> Cache = new(StringComparer.Ordinal);

    /// <param name="expectedPath">The full path that was looked for and does not exist.</param>
    public static IReadOnlyList<string> Candidates(string expectedPath)
    {
        var folder = Path.GetDirectoryName(expectedPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return Array.Empty<string>();

        var name = Path.GetFileName(expectedPath);
        var extension = Path.GetExtension(name);
        var hasExtension = Extensions.Contains(extension);
        var key = Key(hasExtension ? name[..^extension.Length] : name);
        if (key.Length == 0) return Array.Empty<string>();

        try
        {
            return Index(folder)[key]
                .Where(f => !hasExtension || string.Equals(Path.GetExtension(f), extension, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static string Key(string stem) =>
        string.Join(' ', stem.Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    // Listing a folder once per record would be far too slow for large batches, so the index is kept until the folder changes.
    private static ILookup<string, string> Index(string folder)
    {
        var stamp = Directory.GetLastWriteTimeUtc(folder);
        lock (Gate)
        {
            if (Cache.TryGetValue(folder, out var hit) && hit.Stamp == stamp) return hit.Files;
            var files = Directory.EnumerateFiles(folder)
                .Where(f => Extensions.Contains(Path.GetExtension(f)) && new FileInfo(f).LinkTarget is null)
                .ToLookup(f => Key(Path.GetFileNameWithoutExtension(f)), StringComparer.Ordinal);
            if (Cache.Count >= MaxCachedFolders) Cache.Clear();
            Cache[folder] = (stamp, files);
            return files;
        }
    }
}
