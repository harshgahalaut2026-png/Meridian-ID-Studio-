using System.Text;

namespace Meridian.Core.Rendering;

/// <summary>
/// Turns spreadsheet values into safe, unique file names inside one folder. Invalid characters and Windows device names are
/// replaced, long names are shortened, and duplicates (within a run or already on disk) get " (2)", " (3)" ... unless overwriting is allowed.
/// </summary>
public sealed class OutputNamer
{
    public const int MaxStemLength = 100;
    private static readonly char[] WindowsInvalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly string _directory;
    private readonly bool _overwrite;
    private readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase);

    public OutputNamer(string directory, bool overwriteExisting = false)
    {
        _directory = directory;
        _overwrite = overwriteExisting;
    }

    /// <summary>Makes any text usable as the stem of a file name (never empty, no path characters, no trailing dots or spaces).</summary>
    public static string Sanitize(string? value, string fallback = "card")
    {
        var sb = new StringBuilder();
        foreach (var ch in value ?? string.Empty)
        {
            if (char.IsControl(ch) || Array.IndexOf(WindowsInvalid, ch) >= 0) sb.Append('_');
            else sb.Append(ch);
        }
        var text = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (text.Length > MaxStemLength) text = text[..MaxStemLength].TrimEnd('.', ' ');
        if (text.Length == 0 || text.All(c => c == '_' || c == '.')) text = fallback;
        if (ReservedNames.Contains(text) || ReservedNames.Contains(text.Split('.')[0])) text = "_" + text;
        return text;
    }

    /// <summary>
    /// Reserves a stem for which every <c>stem + suffix + extension</c> is free, and returns the full path of each suffix.
    /// Example: suffixes ["_front", "_back"] and extension ".png" give "Ann_front.png" and "Ann_back.png".
    /// </summary>
    public IReadOnlyList<string> Reserve(string? desiredName, IReadOnlyList<string> suffixes, string extension, string fallbackName = "card")
    {
        var stem = Sanitize(desiredName, fallbackName);
        if (suffixes.Count == 0) suffixes = new[] { string.Empty };

        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? stem : $"{stem} ({n})";
            var names = suffixes.Select(s => candidate + s + extension).ToList();
            if (names.Any(name => _reserved.Contains(name))) continue;
            if (!_overwrite && names.Any(name => File.Exists(Path.Combine(_directory, name)))) continue;
            foreach (var name in names) _reserved.Add(name);
            return names.Select(name => Path.Combine(_directory, name)).ToList();
        }
    }
}
