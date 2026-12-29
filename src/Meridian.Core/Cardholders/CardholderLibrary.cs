namespace Meridian.Core.Cardholders;

/// <summary>The saved fields and cardholders, with the rules for changing them. UI-independent.</summary>
public sealed class CardholderLibrary
{
    private readonly ICardholderRepository _repo;

    public CardholderLibrary(ICardholderRepository repo, PhotoStore photos)
    {
        _repo = repo;
        Photos = photos;
    }

    public PhotoStore Photos { get; }

    /// <summary>Fields in display order, as of the last reload or field change.</summary>
    public IReadOnlyList<CardholderField> Fields { get; private set; } = Array.Empty<CardholderField>();

    public event EventHandler? FieldsChanged;

    public async Task ReloadFieldsAsync(CancellationToken ct = default)
    {
        Fields = await _repo.GetFieldsAsync(ct).ConfigureAwait(true);
        FieldsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<CardholderField> AddFieldAsync(string name, FieldType type, bool required, CancellationToken ct = default)
    {
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
        if (CardholderValidator.FieldNameProblem(name, Fields) is { } problem) throw new CardholderException(problem);
        var order = Fields.Count == 0 ? 0 : Fields.Max(f => f.Order) + 1;
        var saved = await _repo.SaveFieldAsync(new CardholderField(0, name.Trim(), type, required, order), ct).ConfigureAwait(true);
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
        return saved;
    }

    public async Task SetRequiredAsync(CardholderField field, bool required, CancellationToken ct = default)
    {
        await _repo.SaveFieldAsync(field with { Required = required }, ct).ConfigureAwait(true);
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
    }

    /// <summary>Renames a field. Values are stored by id, so no cardholder data moves or is lost.</summary>
    public async Task RenameFieldAsync(long id, string name, CancellationToken ct = default)
    {
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
        var field = Fields.FirstOrDefault(f => f.Id == id) ?? throw new CardholderException("This field no longer exists.");
        if (CardholderValidator.FieldNameProblem(name, Fields, id) is { } problem) throw new CardholderException(problem);
        await _repo.SaveFieldAsync(field with { Name = name.Trim() }, ct).ConfigureAwait(true);
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
    }

    /// <summary>Moves a field one place up (-1) or down (+1); does nothing at either end.</summary>
    public async Task MoveFieldAsync(long id, int step, CancellationToken ct = default)
    {
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
        var list = Fields.ToList();
        var from = list.FindIndex(f => f.Id == id);
        var to = from + Math.Sign(step);
        if (from < 0 || to < 0 || to >= list.Count || to == from) return;
        (list[from], list[to]) = (list[to], list[from]);
        for (var i = 0; i < list.Count; i++)
            if (list[i].Order != i)
                await _repo.SaveFieldAsync(list[i] with { Order = i }, ct).ConfigureAwait(true);
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
    }

    /// <summary>Removes the field. Its values are kept and come back if a field of the same name and type is added again.</summary>
    public async Task DeleteFieldAsync(long id, CancellationToken ct = default)
    {
        await _repo.DeleteFieldAsync(id, ct).ConfigureAwait(true);
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
    }

    /// <summary>A usual starting set; fields whose name already exists are left alone.</summary>
    public async Task AddStandardFieldsAsync(CancellationToken ct = default)
    {
        (string, FieldType, bool)[] standard =
        {
            ("Name", FieldType.Text, true), ("ID Number", FieldType.Text, true), ("Department", FieldType.Text, false),
            ("Date of Birth", FieldType.Date, false), ("Phone", FieldType.Phone, false), ("Email", FieldType.Email, false),
            ("Photo", FieldType.Image, false), ("Logo", FieldType.Image, false)
        };
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
        foreach (var (name, type, required) in standard)
            if (!Fields.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
                await AddFieldAsync(name, type, required, ct).ConfigureAwait(true);
    }

    public Task<IReadOnlyList<Cardholder>> ListAsync(CancellationToken ct = default) => _repo.ListAsync(ct);

    /// <summary>Validates and stores. Invalid or missing required values are refused with every problem listed.</summary>
    public async Task<Cardholder> SaveAsync(Cardholder record, CancellationToken ct = default)
    {
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
        var errors = CardholderValidator.Validate(Fields, record);
        if (errors.Count > 0) throw new CardholderException(string.Join(Environment.NewLine, errors.Select(e => e.Message)));
        var clean = record with { Values = record.Values.ToDictionary(kv => kv.Key, kv => kv.Value.Trim()) };
        return await _repo.SaveAsync(clean, ct).ConfigureAwait(true);
    }

    /// <summary>Stores a copy. Stored pictures are never edited, so the copy can safely share them.</summary>
    public Task<Cardholder> DuplicateAsync(Cardholder record, CancellationToken ct = default) =>
        _repo.SaveAsync(record with { Id = 0, CreatedUtc = default }, ct);

    /// <summary>
    /// Stores previewed spreadsheet rows. Photo values are source paths and are copied into the store. A failing row is
    /// reported and leaves nothing behind; the other rows continue. An update never blanks a saved value.
    /// </summary>
    public async Task<ImportResult> ImportAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct = default,
        IReadOnlyList<Dictionary<long, PhotoFraming>>? framings = null, bool requireComplete = true)
    {
        await ReloadFieldsAsync(ct).ConfigureAwait(true);
        var existing = (await _repo.ListAsync(ct).ConfigureAwait(true)).ToDictionary(c => c.Id);
        var images = Fields.Where(f => f.Type == FieldType.Image).Select(f => f.Id).ToHashSet();
        int added = 0, updated = 0, skipped = 0, rejected = 0;
        var problems = new List<string>();
        var replaced = new List<string>();

        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            ct.ThrowIfCancellationRequested();
            if (row.Action == ImportAction.Skip) { skipped++; continue; }
            if (row.Action == ImportAction.Rejected) { rejected++; continue; }
            var copied = new List<string>();
            try
            {
                Cardholder record = new();
                if (row.Action == ImportAction.Update && !existing.TryGetValue(row.ExistingId, out record!))
                    throw new CardholderException("The cardholder to update no longer exists.");
                var values = record.Values.ToDictionary(kv => kv.Key, kv => kv.Value);
                var framing = record.Framing.ToDictionary(kv => kv.Key, kv => kv.Value);
                foreach (var (id, value) in row.Values)
                {
                    if (!images.Contains(id)) { values[id] = value; continue; }
                    var name = Photos.Import(value);
                    copied.Add(name);
                    if (values.TryGetValue(id, out var old) && old.Length > 0) replaced.Add(old);
                    values[id] = name;
                    framing.Remove(id);
                }
                if (framings is not null)
                    foreach (var (id, saved) in framings[index]) framing[id] = saved;
                var changed = record with { Values = values, Framing = framing };
                var errors = CardholderValidator.Validate(Fields, changed);
                // a restore keeps incomplete records: losing them would be worse, and the quality check still reports them
                if (requireComplete && errors.Count > 0) throw new CardholderException(string.Join(" ", errors.Select(e => e.Message)));
                await _repo.SaveAsync(changed, ct).ConfigureAwait(true);
                if (row.Action == ImportAction.Update) updated++; else added++;
            }
            catch (CardholderException ex)
            {
                foreach (var name in copied) Photos.Delete(name);
                rejected++;
                problems.Add($"Record {row.Row + 1}: {ex.Message}");
            }
        }
        await DeleteUnusedPhotosAsync(replaced, ct).ConfigureAwait(true);
        return new ImportResult(added, updated, skipped, rejected, problems);
    }

    public async Task DeleteAsync(Cardholder record, CancellationToken ct = default)
    {
        await _repo.DeleteAsync(record.Id, ct).ConfigureAwait(true);
        await DeleteUnusedPhotosAsync(record.Values.Values, ct).ConfigureAwait(true);
    }

    /// <summary>Deletes those of the given stored pictures that no saved cardholder refers to.</summary>
    public async Task DeleteUnusedPhotosAsync(IEnumerable<string> candidates, CancellationToken ct = default)
    {
        var used = (await _repo.ListAsync(ct).ConfigureAwait(true)).SelectMany(c => c.Values.Values).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            if (!used.Contains(name)) Photos.Delete(name);
    }
}
