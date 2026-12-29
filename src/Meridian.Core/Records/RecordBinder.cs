using System.Collections.Immutable;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Models;

namespace Meridian.Core.Records;

public sealed record DataRecord(int Index, IReadOnlyDictionary<string, string> Values);

public enum BindingIssueKind { MissingColumn, EmptyValue, InvalidBarcode, ImageNotFound, UnsafeImagePath, AmbiguousImage }

public sealed record BindingIssue(int RecordIndex, string Field, BindingIssueKind Kind, string Message);

/// <summary>A card design with one record's data filled in, plus everything that went wrong while filling it.</summary>
public sealed record BoundCard(int RecordIndex, CardDesign Design, IReadOnlyList<BindingIssue> Issues);

public static class RecordBinder
{
    public static DataRecord GetRecord(TabularData table, int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= table.Rows.Count)
            throw new ArgumentOutOfRangeException(nameof(rowIndex), $"Record {rowIndex + 1} does not exist (the data has {table.Rows.Count} records).");
        var row = table.Rows[rowIndex];
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < table.Columns.Count; i++) values[table.Columns[i]] = i < row.Length ? row[i] : string.Empty;
        return new DataRecord(rowIndex, values);
    }

    /// <param name="imageBaseDirectory">Folder that bound image file names are relative to. Absolute paths and ".." are never followed.</param>
    public static BoundCard Bind(CardDesign design, ColumnMapping mapping, DataRecord record, string? imageBaseDirectory, bool allowAbsolutePaths = false)
    {
        var issues = new List<BindingIssue>();
        var reportedMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? Lookup(string field)
        {
            field = field.Trim();
            var column = mapping.ColumnFor(field) ?? field;
            if (record.Values.TryGetValue(column, out var value)) return value;
            if (reportedMissing.Add(field))
                issues.Add(new BindingIssue(record.Index, field, BindingIssueKind.MissingColumn, $"Field '{field}': column '{column}' was not found in the data."));
            return null;
        }

        TextElement BindText(TextElement t)
        {
            if (!string.IsNullOrWhiteSpace(t.BoundField))
            {
                var bound = Lookup(t.BoundField);
                return t with { Text = string.IsNullOrWhiteSpace(bound) && !string.IsNullOrEmpty(t.FallbackText) ? t.FallbackText : bound ?? string.Empty };
            }
            if (t.Text.Contains("{{", StringComparison.Ordinal)) return t with { Text = TextTemplate.Resolve(t.Text, Lookup) };
            return t;
        }

        BarcodeElement BindBarcode(BarcodeElement b)
        {
            if (string.IsNullOrWhiteSpace(b.BoundField)) return b;
            var field = b.BoundField.Trim();
            var value = Lookup(field)?.Trim();
            if (value is null) return b with { Content = string.Empty };
            if (value.Length == 0)
            {
                issues.Add(new BindingIssue(record.Index, field, BindingIssueKind.EmptyValue, $"Field '{field}': the {b.Symbology} value is empty."));
                return b with { Content = string.Empty };
            }
            var problem = BarcodeValidator.Validate(b.Symbology, value);
            if (problem is not null)
                issues.Add(new BindingIssue(record.Index, field, BindingIssueKind.InvalidBarcode, $"Field '{field}' ({value}): {problem}"));
            return b with { Content = value };
        }

        ImageElement BindImage(ImageElement i)
        {
            if (string.IsNullOrWhiteSpace(i.BoundField)) return i;
            var field = i.BoundField.Trim();
            var value = Lookup(field)?.Trim();
            if (string.IsNullOrEmpty(value) && i.KeepImageWhenEmpty && !string.IsNullOrWhiteSpace(i.AssetPath)) return i;
            if (value is null) return i with { AssetPath = null };
            if (value.Length == 0)
            {
                issues.Add(new BindingIssue(record.Index, field, BindingIssueKind.EmptyValue, $"Field '{field}': no image file name."));
                return i with { AssetPath = null };
            }
            // Absolute local paths only when the user opted in; network (UNC) paths are never followed.
            var path = allowAbsolutePaths && Path.IsPathFullyQualified(value)
                    && !value.StartsWith("\\\\", StringComparison.Ordinal) && !value.StartsWith("//", StringComparison.Ordinal)
                ? Path.GetFullPath(value)
                : SafeImagePath(imageBaseDirectory, value);
            if (path is null)
            {
                issues.Add(new BindingIssue(record.Index, field, BindingIssueKind.UnsafeImagePath,
                    $"Field '{field}': '{value}' is not allowed. Image names must be relative to the chosen image folder."));
                return i with { AssetPath = null };
            }
            if (!File.Exists(path))
            {
                var candidates = PhotoMatcher.Candidates(path);
                if (candidates.Count == 1) return i with { AssetPath = candidates[0] };
                if (candidates.Count > 1)
                {
                    issues.Add(new BindingIssue(record.Index, field, BindingIssueKind.AmbiguousImage,
                        $"Field '{field}': '{value}' matches several files ({string.Join(", ", candidates.Take(5).Select(Path.GetFileName))}). Put the exact file name in the spreadsheet."));
                    return i with { AssetPath = null };
                }
                issues.Add(new BindingIssue(record.Index, field, BindingIssueKind.ImageNotFound, $"Field '{field}': image file not found: {value}"));
            }
            return i with { AssetPath = path };
        }

        DesignElement Rewrite(DesignElement e) => e switch
        {
            TextElement t => BindText(t),
            BarcodeElement b => BindBarcode(b),
            ImageElement i => BindImage(i),
            _ => e
        };

        DesignSurface RewriteSurface(DesignSurface s) => s with { Elements = s.Elements.Select(Rewrite).ToImmutableList() };

        var bound = design with { Front = RewriteSurface(design.Front), Back = RewriteSurface(design.Back) };
        return new BoundCard(record.Index, bound, issues);
    }

    /// <summary>Combines a base folder and a spreadsheet value; returns null for absolute/UNC paths, invalid characters or paths escaping the folder.</summary>
    public static string? SafeImagePath(string? baseDirectory, string value)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory)) return null;
        if (value.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal)) return null;
        if (value.Contains(':') || Path.IsPathRooted(value)) return null;   // drive letters and NTFS alternate streams

        var root = Path.GetFullPath(baseDirectory);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, value));
        return full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && !CrossesLink(root, full) ? full : null;
    }

    /// <summary>True when a symbolic link or junction below the image folder could lead outside it.</summary>
    internal static bool CrossesLink(string root, string full)
    {
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try { if (new FileInfo(current).LinkTarget is not null) return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        return false;
    }
}
