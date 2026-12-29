using System.IO.Compression;
using System.Text.Json;

namespace Meridian.Core.Cardholders;

public sealed record ArchiveField(long Id, string Name, FieldType Type, bool Required, int Order);
public sealed record ArchiveRecord(Dictionary<long, string> Values, Dictionary<long, PhotoFraming> Framing, DateTime CreatedUtc);
public sealed record ArchiveData(int Version, List<ArchiveField> Fields, List<ArchiveRecord> Records, Dictionary<string, string>? ColumnMapping);
public sealed record ArchiveReport(int Added, int Updated, int Skipped, int Failed, IReadOnlyList<string> Problems);

/// <summary>
/// A portable backup of fields, cardholders, pictures and the remembered spreadsheet mapping (one ZIP file). Project
/// files are not changed: designs and people stay separate.
/// </summary>
public static class CardholderArchive
{
    public const string Extension = ".meridiancards";
    public const string DialogFilter = "Cardholder backup (*.meridiancards)|*.meridiancards";
    public const int CurrentVersion = 1;
    private const string DataEntry = "cardholders.json";
    private const string PhotoPrefix = "photos/";
    private const long MaxDataBytes = 100L * 1024 * 1024;

    /// <returns>Problems such as pictures that were missing. The backup is still written without them.</returns>
    public static async Task<IReadOnlyList<string>> ExportAsync(CardholderLibrary library, string path,
        IReadOnlyDictionary<string, string>? mapping = null, CancellationToken ct = default)
    {
        await library.ReloadFieldsAsync(ct).ConfigureAwait(true);
        var fields = library.Fields;
        var records = await library.ListAsync(ct).ConfigureAwait(true);
        var images = fields.Where(f => f.Type == FieldType.Image).Select(f => f.Id).ToHashSet();
        var ids = fields.Select(f => f.Id).ToHashSet();
        var problems = new List<string>();
        var photos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stored = new List<ArchiveRecord>();

        foreach (var record in records)
        {
            // values of removed fields are not exported
            var values = record.Values.Where(kv => ids.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var (id, name) in values.Where(kv => images.Contains(kv.Key) && kv.Value.Length > 0).ToList())
            {
                var file = library.Photos.PathOf(name);
                if (file is not null && File.Exists(file)) photos[name] = file;
                else
                {
                    problems.Add($"{record.DisplayName(fields)}: a picture file is missing and is not in the backup.");
                    values[id] = string.Empty;
                }
            }
            stored.Add(new ArchiveRecord(values, record.Framing.Where(kv => ids.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value), record.CreatedUtc));
        }

        var data = new ArchiveData(CurrentVersion, fields.Select(f => new ArchiveField(f.Id, f.Name, f.Type, f.Required, f.Order)).ToList(),
            stored, mapping?.ToDictionary(kv => kv.Key, kv => kv.Value));
        var temp = path + ".part";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                using (var entry = zip.CreateEntry(DataEntry).Open()) JsonSerializer.Serialize(entry, data);
                foreach (var (name, file) in photos)
                {
                    ct.ThrowIfCancellationRequested();
                    using var source = File.OpenRead(file);
                    using var target = zip.CreateEntry(PhotoPrefix + name, CompressionLevel.NoCompression).Open();
                    source.CopyTo(target);
                }
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return problems;
    }

    /// <summary>
    /// Adds the backup's people to this computer. Fields are matched by name; a field with the same name but another type
    /// is imported under "Name (imported)". People are duplicates when the key field (if any) has the same value.
    /// </summary>
    public static async Task<(ArchiveReport Report, IReadOnlyDictionary<string, string>? Mapping)> ImportAsync(
        CardholderLibrary library, string path, string? keyFieldName, DuplicatePolicy duplicates, CancellationToken ct = default)
    {
        var temp = Path.Combine(Path.GetTempPath(), "meridian-restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry(DataEntry) ?? throw new CardholderException("This is not a cardholder backup.");
            if (entry.Length > MaxDataBytes) throw new CardholderException("The backup is too large to open safely.");
            ArchiveData data;
            using (var stream = entry.Open())
                data = JsonSerializer.Deserialize<ArchiveData>(stream) ?? throw new CardholderException("The backup is empty.");
            if (data.Version > CurrentVersion) throw new CardholderException("This backup was made by a newer version of Meridian.");
            if (data.Fields is null || data.Records is null) throw new CardholderException("The backup is damaged.");

            // match or create fields
            await library.ReloadFieldsAsync(ct).ConfigureAwait(true);
            var problems = new List<string>();
            var map = new Dictionary<long, CardholderField>();
            foreach (var source in data.Fields.OrderBy(f => f.Order))
            {
                var name = source.Name;
                var target = library.Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
                if (target is not null && target.Type != source.Type)
                {
                    name += " (imported)";
                    problems.Add($"Field '{source.Name}' has a different type here; its values went to '{name}'.");
                    target = library.Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase) && f.Type == source.Type);
                }
                // new fields are optional, so cardholders already on this computer stay valid
                target ??= await library.AddFieldAsync(name, source.Type, required: false, ct).ConfigureAwait(true);
                map[source.Id] = target;
            }

            Directory.CreateDirectory(temp);
            var key = library.Fields.FirstOrDefault(f => string.Equals(f.Name, keyFieldName, StringComparison.OrdinalIgnoreCase));
            var existing = await library.ListAsync(ct).ConfigureAwait(true);
            var rows = new List<ImportRow>();
            var framings = new List<Dictionary<long, PhotoFraming>>();
            for (var r = 0; r < data.Records.Count; r++)
            {
                var record = data.Records[r];
                if (record?.Values is null) { problems.Add($"Record {r + 1} is damaged and was left out."); continue; }
                var values = new Dictionary<long, string>();
                foreach (var (oldId, value) in record.Values)
                {
                    if (!map.TryGetValue(oldId, out var field) || value.Length == 0) continue;
                    if (field.Type != FieldType.Image) { values[field.Id] = value; continue; }
                    // only plain file names are extracted, so an archive cannot write outside the temporary folder
                    var photo = value == Path.GetFileName(value) && !value.Contains(':') ? zip.GetEntry(PhotoPrefix + value) : null;
                    if (photo is null || photo.Length > PhotoStore.MaxFileBytes)
                    {
                        problems.Add($"Record {r + 1}: the picture for '{field.Name}' is missing from the backup.");
                        continue;
                    }
                    var file = Path.Combine(temp, value);
                    if (!File.Exists(file)) photo.ExtractToFile(file);
                    values[field.Id] = file;
                }

                var matches = key is null || !values.TryGetValue(key.Id, out var id)
                    ? new List<Cardholder>()
                    : existing.Where(c => string.Equals(c.ValueOf(key.Id), id, StringComparison.OrdinalIgnoreCase)).ToList();
                var action = matches.Count == 0 || duplicates == DuplicatePolicy.AddAnyway ? ImportAction.Add
                    : duplicates == DuplicatePolicy.Skip ? ImportAction.Skip
                    : matches.Count == 1 ? ImportAction.Update : ImportAction.Rejected;
                if (action == ImportAction.Rejected) problems.Add($"Record {r + 1}: several saved cardholders have the same identifier.");
                rows.Add(new ImportRow(r, action, matches.Count == 1 ? matches[0].Id : 0, values, Array.Empty<ImportPhoto>(), Array.Empty<string>()));
                framings.Add(record.Framing?.Where(kv => map.ContainsKey(kv.Key)).ToDictionary(kv => map[kv.Key].Id, kv => kv.Value) ?? new());
            }

            var result = await library.ImportAsync(rows, ct, framings, requireComplete: false).ConfigureAwait(true);
            problems.AddRange(result.Problems);
            return (new ArchiveReport(result.Added, result.Updated, result.Skipped, result.Rejected, problems), data.ColumnMapping);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            throw new CardholderException("The backup could not be read: " + ex.Message, ex);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
