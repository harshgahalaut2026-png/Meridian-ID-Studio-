using System.Text.Json;
using Meridian.Core.Cardholders;

namespace Meridian.Data.Repositories;

public sealed class CardholderRepository : ICardholderRepository
{
    private sealed record Payload(Dictionary<long, string>? Values, Dictionary<long, PhotoFraming>? Framing);

    private readonly SqliteDatabase _db;

    public CardholderRepository(SqliteDatabase db) => _db = db;

    public async Task<IReadOnlyList<CardholderField>> GetFieldsAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, type, required, sort_order FROM card_fields WHERE removed = 0 ORDER BY sort_order, id";
        var list = new List<CardholderField>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new CardholderField(r.GetInt64(0), r.GetString(1), (FieldType)r.GetInt32(2), r.GetInt32(3) != 0, r.GetInt32(4)));
        return list;
    }

    public async Task<CardholderField> SaveFieldAsync(CardholderField field, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        if (field.Id == 0 || field.Name.Length > 0)
        {
            // A removed field may still hold this name. Same type: bring it back with its values. Otherwise move it aside.
            await using var find = conn.CreateCommand();
            find.CommandText = "SELECT id, type FROM card_fields WHERE removed = 1 AND name = @n COLLATE NOCASE";
            find.Parameters.AddWithValue("@n", field.Name);
            long hidden = 0;
            var type = -1;
            await using (var r = await find.ExecuteReaderAsync(ct))
                if (await r.ReadAsync(ct)) { hidden = r.GetInt64(0); type = r.GetInt32(1); }
            if (hidden != 0 && field.Id == 0 && type == (int)field.Type)
            {
                await using var restore = conn.CreateCommand();
                restore.CommandText = "UPDATE card_fields SET removed=0, name=@n, required=@r, sort_order=@o WHERE id=@id";
                restore.Parameters.AddWithValue("@n", field.Name);
                restore.Parameters.AddWithValue("@r", field.Required ? 1 : 0);
                restore.Parameters.AddWithValue("@o", field.Order);
                restore.Parameters.AddWithValue("@id", hidden);
                await restore.ExecuteNonQueryAsync(ct);
                return field with { Id = hidden };
            }
            if (hidden != 0 && hidden != field.Id)
            {
                await using var aside = conn.CreateCommand();
                aside.CommandText = "UPDATE card_fields SET name = name || ' {removed ' || id || '}' WHERE id=@id";
                aside.Parameters.AddWithValue("@id", hidden);
                await aside.ExecuteNonQueryAsync(ct);
            }
        }
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = field.Id == 0
            ? "INSERT INTO card_fields(name, type, required, sort_order) VALUES(@n,@t,@r,@o); SELECT last_insert_rowid();"
            : "UPDATE card_fields SET name=@n, type=@t, required=@r, sort_order=@o WHERE id=@id; SELECT @id;";
        cmd.Parameters.AddWithValue("@n", field.Name);
        cmd.Parameters.AddWithValue("@t", (int)field.Type);
        cmd.Parameters.AddWithValue("@r", field.Required ? 1 : 0);
        cmd.Parameters.AddWithValue("@o", field.Order);
        cmd.Parameters.AddWithValue("@id", field.Id);
        return field with { Id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) };
    }

    public async Task DeleteFieldAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE card_fields SET removed = 1 WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<Cardholder>> ListAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, data_json, created_utc, updated_utc FROM cardholders ORDER BY id";
        var list = new List<Cardholder>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var data = JsonSerializer.Deserialize<Payload>(r.GetString(1));
            list.Add(new Cardholder
            {
                Id = r.GetInt64(0),
                Values = data?.Values ?? new Dictionary<long, string>(),
                Framing = data?.Framing ?? new Dictionary<long, PhotoFraming>(),
                CreatedUtc = SqliteDatabase.ParseUtc(r.GetString(2)),
                UpdatedUtc = SqliteDatabase.ParseUtc(r.GetString(3))
            });
        }
        return list;
    }

    public async Task<Cardholder> SaveAsync(Cardholder cardholder, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var saved = cardholder with { CreatedUtc = cardholder.Id == 0 || cardholder.CreatedUtc == default ? now : cardholder.CreatedUtc, UpdatedUtc = now };
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = saved.Id == 0
            ? "INSERT INTO cardholders(data_json, created_utc, updated_utc) VALUES(@d,@c,@u); SELECT last_insert_rowid();"
            : "UPDATE cardholders SET data_json=@d, updated_utc=@u WHERE id=@id; SELECT CASE WHEN changes() > 0 THEN @id ELSE 0 END;";
        cmd.Parameters.AddWithValue("@d", JsonSerializer.Serialize(new Payload(
            saved.Values.ToDictionary(kv => kv.Key, kv => kv.Value), saved.Framing.ToDictionary(kv => kv.Key, kv => kv.Value))));
        cmd.Parameters.AddWithValue("@c", SqliteDatabase.ToIso(saved.CreatedUtc));
        cmd.Parameters.AddWithValue("@u", SqliteDatabase.ToIso(saved.UpdatedUtc));
        cmd.Parameters.AddWithValue("@id", saved.Id);
        var id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        if (id == 0) throw new CardholderException("This cardholder no longer exists. It may have been deleted.");
        return saved with { Id = id };
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM cardholders WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
