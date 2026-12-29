using System.Globalization;
using Meridian.Core.Models;

namespace Meridian.Core.Cardholders;

public enum DuplicatePolicy { Skip, Update, AddAnyway }
public enum ImportAction { Add, Update, Skip, Rejected }
public enum PhotoStatus { Matched, NotGiven, Missing, Ambiguous, Unsupported, NotAllowed }

public sealed record ColumnSuggestion(long FieldId, int? Column, string Note);
public sealed record ImportPhoto(long FieldId, PhotoStatus Status, string Given, string? Path, string Note);

/// <param name="Columns">Field id to zero-based column index. Unmapped fields are absent.</param>
/// <param name="KeyFieldId">Field that identifies a person (an ID number), or null to add every row.</param>
/// <param name="ManualPhotos">Files the user picked for rows whose photo was not matched.</param>
public sealed record ImportOptions(
    IReadOnlyDictionary<long, int> Columns, string PhotoFolder = "", long? KeyFieldId = null,
    DuplicatePolicy Duplicates = DuplicatePolicy.Skip,
    IReadOnlyDictionary<(int Row, long FieldId), string>? ManualPhotos = null);

public sealed record ImportRow(
    int Row, ImportAction Action, long ExistingId, IReadOnlyDictionary<long, string> Values,
    IReadOnlyList<ImportPhoto> Photos, IReadOnlyList<string> Problems);

public sealed record ImportResult(int Added, int Updated, int Skipped, int Rejected, IReadOnlyList<string> Problems);

/// <summary>Turns spreadsheet rows into cardholders: suggest a mapping, preview every row, then import.</summary>
public static class CardholderImport
{
    private static readonly Dictionary<string, string[]> Synonyms = new()
    {
        ["name"] = new[] { "fullname", "cardholdername", "studentname", "employeename" },
        ["idnumber"] = new[] { "id", "idno", "employeeid", "employeeno", "studentid", "studentno", "cardnumber", "cardno", "rollno", "rollnumber" },
        ["department"] = new[] { "dept", "division" },
        ["dateofbirth"] = new[] { "dob", "birthdate" },
        ["phone"] = new[] { "phonenumber", "mobile", "mobilenumber", "contact", "contactnumber" },
        ["email"] = new[] { "emailaddress", "mail" },
        ["photo"] = new[] { "photofile", "photopath", "photofilename", "picture", "image", "imagefile", "filename" }
    };

    private static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Exact names win over synonyms. Two equally good columns are left for the user to choose.</summary>
    public static IReadOnlyList<ColumnSuggestion> Suggest(IReadOnlyList<CardholderField> fields, IReadOnlyList<string> columns,
        IReadOnlyDictionary<string, string>? remembered = null)
    {
        var taken = new HashSet<int>();
        var result = fields.ToDictionary(f => f.Id, f => new ColumnSuggestion(f.Id, null, "No matching column."));

        void Pass(Func<CardholderField, string, bool> match, string how)
        {
            foreach (var field in fields)
            {
                if (result[field.Id].Column is not null) continue;
                var hits = Enumerable.Range(0, columns.Count).Where(i => !taken.Contains(i) && match(field, columns[i])).ToList();
                if (hits.Count == 1)
                {
                    taken.Add(hits[0]);
                    result[field.Id] = new ColumnSuggestion(field.Id, hits[0], how);
                }
                else if (hits.Count > 1)
                    result[field.Id] = new ColumnSuggestion(field.Id, null, "Several columns could fit: " + string.Join(", ", hits.Select(i => columns[i])) + ".");
            }
        }

        if (remembered is not null)
            Pass((f, c) => remembered.TryGetValue(f.Name, out var saved) && string.Equals(saved, c, StringComparison.OrdinalIgnoreCase), "Used last time.");
        Pass((f, c) => Key(c) == Key(f.Name), "Same name.");
        Pass((f, c) => Synonyms.TryGetValue(Key(f.Name), out var names) && names.Contains(Key(c)), "Similar name.");
        return fields.Select(f => result[f.Id]).ToList();
    }

    /// <returns>Reasons the whole import cannot run with this mapping.</returns>
    public static IReadOnlyList<string> MappingProblems(IReadOnlyList<CardholderField> fields, TabularData table, ImportOptions options)
    {
        var problems = new List<string>();
        if (fields.Count == 0) problems.Add("Add cardholder fields first.");
        if (table.Rows.Count == 0) problems.Add("The sheet has column names but no records.");
        if (options.Columns.Count == 0) problems.Add("Map at least one column.");
        foreach (var f in fields.Where(f => f.Required && !options.Columns.ContainsKey(f.Id)))
            problems.Add($"Required field '{f.Name}' is not mapped to a column.");
        if (options.Columns.Values.Any(i => i < 0 || i >= table.Columns.Count)) problems.Add("A mapped column is not in this sheet.");
        foreach (var shared in options.Columns.GroupBy(kv => kv.Value).Where(g => g.Count() > 1))
            problems.Add($"Column number {shared.Key + 1} is mapped to more than one field.");
        if (options.KeyFieldId is { } key && !options.Columns.ContainsKey(key)) problems.Add("Map the field used to find duplicates, or choose none.");
        return problems;
    }

    public static IReadOnlyList<ImportRow> Preview(IReadOnlyList<CardholderField> fields, TabularData table,
        ImportOptions options, IReadOnlyList<Cardholder> existing)
    {
        var rows = new List<ImportRow>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var saved = new Dictionary<string, List<Cardholder>>(StringComparer.OrdinalIgnoreCase);
        if (options.KeyFieldId is { } k)
            foreach (var record in existing)
            {
                var value = record.ValueOf(k).Trim();
                if (value.Length == 0) continue;
                if (!saved.TryGetValue(value, out var list)) saved[value] = list = new List<Cardholder>();
                list.Add(record);
            }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var source = table.Rows[r];
            var values = new Dictionary<long, string>();
            var photos = new List<ImportPhoto>();
            var problems = new List<string>();
            foreach (var field in fields)
            {
                var manual = options.ManualPhotos is not null && options.ManualPhotos.TryGetValue((r, field.Id), out var chosen) ? chosen : null;
                var mapped = options.Columns.TryGetValue(field.Id, out var column);
                if (!mapped && manual is null) continue;
                var text = mapped && column >= 0 && column < source.Length ? source[column].Trim() : string.Empty;
                if (field.Type == FieldType.Image)
                {
                    var photo = ResolvePhoto(field.Id, text, options.PhotoFolder, manual);
                    photos.Add(photo);
                    if (photo.Status == PhotoStatus.Matched) values[field.Id] = photo.Path!;
                    else if (photo.Status != PhotoStatus.NotGiven) problems.Add($"{field.Name}: {photo.Note}");
                }
                else
                {
                    // Excel dates arrive as yyyy-MM-dd, sometimes with a midnight time
                    if (field.Type == FieldType.Date && text.EndsWith(" 00:00:00", StringComparison.Ordinal)) text = text[..10];
                    if (text.Length > 0) values[field.Id] = text;
                }
            }

            var action = ImportAction.Add;
            Cardholder? target = null;
            if (options.KeyFieldId is { } keyId)
            {
                var id = values.GetValueOrDefault(keyId, string.Empty);
                if (id.Length == 0) problems.Add("The identifying value is empty, so duplicates cannot be checked.");
                else if (seen.TryGetValue(id, out var first))
                {
                    problems.Add($"'{id}' is already used by record {first + 1} of this sheet.");
                    if (options.Duplicates != DuplicatePolicy.AddAnyway) action = ImportAction.Rejected;
                }
                else
                {
                    seen[id] = r;
                    if (saved.TryGetValue(id, out var matches))
                    {
                        if (options.Duplicates == DuplicatePolicy.Skip) action = ImportAction.Skip;
                        else if (options.Duplicates == DuplicatePolicy.Update)
                        {
                            if (matches.Count > 1) { action = ImportAction.Rejected; problems.Add($"Several saved cardholders use '{id}'."); }
                            else { action = ImportAction.Update; target = matches[0]; }
                        }
                    }
                }
            }

            // validate what would be stored; an update keeps saved values that this row leaves empty
            foreach (var field in fields)
            {
                var value = values.GetValueOrDefault(field.Id) ?? target?.ValueOf(field.Id);
                if (CardholderValidator.ValueProblem(field, value) is not { } problem) continue;
                if (field.Type == FieldType.Image && value is { Length: > 0 }) continue;
                problems.Add(problem);
                if (action is ImportAction.Add or ImportAction.Update) action = ImportAction.Rejected;
            }
            if (values.Count == 0) { action = ImportAction.Rejected; problems.Add("No mapped column has a value."); }
            rows.Add(new ImportRow(r, action, target?.Id ?? 0, values, photos, problems));
        }
        return rows;
    }

    /// <summary>
    /// Relative names are looked up inside the photo folder and may not leave it. Full local paths are accepted;
    /// network paths and web addresses are not.
    /// </summary>
    public static ImportPhoto ResolvePhoto(long fieldId, string given, string folder, string? manual = null)
    {
        ImportPhoto Result(PhotoStatus status, string? path, string note) => new(fieldId, status, given, path, note);
        ImportPhoto Checked(string path) => PhotoStore.Problem(path) is { } problem
            ? Result(PhotoStatus.Unsupported, null, problem)
            : Result(PhotoStatus.Matched, path, Path.GetFileName(path));

        if (manual is not null) return Checked(manual);
        if (given.Length == 0) return Result(PhotoStatus.NotGiven, null, "No photo named.");
        if (given.StartsWith(@"\\", StringComparison.Ordinal) || given.StartsWith("//", StringComparison.Ordinal) || given.Contains("://"))
            return Result(PhotoStatus.NotAllowed, null, $"'{given}': network and web addresses are not allowed.");
        try
        {
            string path;
            if (Path.IsPathFullyQualified(given)) path = Path.GetFullPath(given);
            else
            {
                if (string.IsNullOrWhiteSpace(folder)) return Result(PhotoStatus.Missing, null, "Choose the photo folder.");
                var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                path = Path.GetFullPath(Path.Combine(root, given));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return Result(PhotoStatus.NotAllowed, null, $"'{given}' points outside the photo folder.");
            }
            if (File.Exists(path)) return Checked(path);
            var candidates = Records.PhotoMatcher.Candidates(path);
            return candidates.Count switch
            {
                1 => Checked(candidates[0]),
                0 => Result(PhotoStatus.Missing, null, $"'{given}' was not found."),
                _ => Result(PhotoStatus.Ambiguous, null, $"'{given}' matches several files. Choose one.")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return Result(PhotoStatus.NotAllowed, null, $"'{given}' is not a usable file path.");
        }
    }
}
