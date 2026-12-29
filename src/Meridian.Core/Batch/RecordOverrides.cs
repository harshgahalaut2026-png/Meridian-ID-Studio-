using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meridian.Core.Models;

namespace Meridian.Core.Batch;

/// <summary>
/// Manual corrections for single records. The spreadsheet is never changed. A correction is tied to the contents of the original
/// row, not its position, so sorting the file cannot move it (or a photograph) to another person. Editing the row drops it.
/// </summary>
public sealed class RecordOverrides
{
    private readonly Dictionary<string, Dictionary<string, string>> _rows;
    private readonly string? _path;

    public RecordOverrides(string? path = null)
    {
        _path = path;
        _rows = JsonFile.Read<Dictionary<string, Dictionary<string, string>>>(path) ?? new();
    }

    public static string Fingerprint(IEnumerable<string> row) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', row))));

    public IReadOnlyDictionary<string, string>? For(string[] originalRow) =>
        _rows.TryGetValue(Fingerprint(originalRow), out var values) ? values : null;

    /// <summary>Stores only the cells that differ from the original row; an unchanged set removes the correction.</summary>
    public void Set(IReadOnlyList<string> columns, string[] originalRow, IReadOnlyDictionary<string, string> edited)
    {
        var changed = new Dictionary<string, string>();
        for (var i = 0; i < columns.Count; i++)
            if (edited.TryGetValue(columns[i], out var value) && value != (i < originalRow.Length ? originalRow[i] : string.Empty))
                changed[columns[i]] = value;
        var key = Fingerprint(originalRow);
        if (changed.Count == 0) _rows.Remove(key);
        else _rows[key] = changed;
        JsonFile.Write(_path, _rows);
    }

    /// <summary>A copy of the table with the corrections applied.</summary>
    public TabularData Apply(TabularData table)
    {
        if (_rows.Count == 0) return table;
        var rows = table.Rows.Select(row =>
        {
            var values = For(row);
            if (values is null) return row;
            var copy = new string[table.Columns.Count];
            for (var i = 0; i < copy.Length; i++)
                copy[i] = values.TryGetValue(table.Columns[i], out var v) ? v : i < row.Length ? row[i] : string.Empty;
            return copy;
        }).ToList();
        return new TabularData(table.Columns, rows);
    }
}

/// <summary>Named field-to-column mappings that can be reused with other spreadsheets.</summary>
public sealed class MappingProfiles
{
    private readonly Dictionary<string, Dictionary<string, string>> _profiles;
    private readonly string? _path;

    public MappingProfiles(string? path = null)
    {
        _path = path;
        _profiles = JsonFile.Read<Dictionary<string, Dictionary<string, string>>>(path) ?? new();
    }

    public IReadOnlyList<string> Names => _profiles.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    public IReadOnlyDictionary<string, string>? Get(string name) => _profiles.TryGetValue(name.Trim(), out var map) ? map : null;

    public void Save(string name, IReadOnlyDictionary<string, string> mapping)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Enter a name for the mapping profile.", nameof(name));
        _profiles[name.Trim()] = new Dictionary<string, string>(mapping);
        JsonFile.Write(_path, _profiles);
    }
}

internal static class JsonFile
{
    public static T? Read<T>(string? path) where T : class
    {
        if (path is null || !File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Write<T>(string? path, T value)
    {
        if (path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value));
        File.Move(temp, path, overwrite: true);
    }
}
