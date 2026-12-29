using System.Text.Json;

namespace Meridian.Core.Cardholders;

/// <summary>Remembers which spreadsheet column fed each field, so the next import is suggested the same way.</summary>
public sealed class ImportMappingStore
{
    private readonly string _path;
    public ImportMappingStore(string path) => _path = path;

    public IReadOnlyDictionary<string, string> Load()
    {
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) is { } map)
                return new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return new Dictionary<string, string>();
    }

    /// <summary>A lost mapping only means choosing columns again, so failures are ignored.</summary>
    public void Save(IReadOnlyDictionary<string, string> mapping)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(mapping));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
