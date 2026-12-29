using System.Text.Json;
using Meridian.Core.Abstractions;
using Meridian.Core.Models;
using Microsoft.Data.Sqlite;

namespace Meridian.Data.Repositories;

public sealed class DatasetRepository : IDatasetRepository
{
    private readonly SqliteDatabase _db;

    public DatasetRepository(SqliteDatabase db) => _db = db;

    public async Task<long> CreateAsync(string name, string? sourceFile, IReadOnlyList<string> columns, IReadOnlyList<string[]> rows, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        long id;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                "INSERT INTO datasets(name, source_file, columns_json, row_count, created_utc) VALUES(@n,@s,@c,@r,@t); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@n", name);
            cmd.Parameters.AddWithValue("@s", (object?)sourceFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@c", JsonSerializer.Serialize(columns));
            cmd.Parameters.AddWithValue("@r", rows.Count);
            cmd.Parameters.AddWithValue("@t", SqliteDatabase.ToIso(DateTime.UtcNow));
            id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        }

        await using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO dataset_rows(dataset_id, row_index, values_json) VALUES(@d,@i,@v)";
            var pd = ins.Parameters.Add("@d", SqliteType.Integer);
            var pi = ins.Parameters.Add("@i", SqliteType.Integer);
            var pv = ins.Parameters.Add("@v", SqliteType.Text);
            pd.Value = id;
            for (var i = 0; i < rows.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                pi.Value = i;
                pv.Value = JsonSerializer.Serialize(rows[i]);
                await ins.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
        return id;
    }

    public async Task<IReadOnlyList<DatasetInfo>> ListAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, source_file, row_count, created_utc FROM datasets ORDER BY created_utc DESC, id DESC";
        var list = new List<DatasetInfo>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new DatasetInfo(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.GetInt32(3), SqliteDatabase.ParseUtc(r.GetString(4))));
        return list;
    }

    public async Task<TabularData?> GetTableAsync(long datasetId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        string[] columns;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT columns_json FROM datasets WHERE id = @id";
            cmd.Parameters.AddWithValue("@id", datasetId);
            var json = await cmd.ExecuteScalarAsync(ct) as string;
            if (json is null) return null;
            columns = JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>();
        }

        var rows = new List<string[]>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT values_json FROM dataset_rows WHERE dataset_id = @id ORDER BY row_index";
            cmd.Parameters.AddWithValue("@id", datasetId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add(JsonSerializer.Deserialize<string[]>(r.GetString(0)) ?? Array.Empty<string>());
        }
        return new TabularData(columns, rows);
    }

    public async Task DeleteAsync(long datasetId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM datasets WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", datasetId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<DatasetStats> GetStatsAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(row_count), 0) FROM datasets";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new DatasetStats(r.GetInt32(0), r.GetInt64(1));
    }
}
