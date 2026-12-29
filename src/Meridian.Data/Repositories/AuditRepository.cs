using Meridian.Core.Abstractions;
using Meridian.Core.Models;

namespace Meridian.Data.Repositories;

public sealed class AuditRepository : IAuditRepository
{
    private readonly SqliteDatabase _db;

    public AuditRepository(SqliteDatabase db) => _db = db;

    public async Task AddAsync(string? username, string action, string? details, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO audit_log(ts_utc, username, action, details) VALUES(@t,@u,@a,@d)";
        cmd.Parameters.AddWithValue("@t", SqliteDatabase.ToIso(DateTime.UtcNow));
        cmd.Parameters.AddWithValue("@u", (object?)username ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@a", action);
        cmd.Parameters.AddWithValue("@d", (object?)details ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AuditEntry>> RecentAsync(int count, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, ts_utc, username, action, details FROM audit_log ORDER BY id DESC LIMIT @n";
        cmd.Parameters.AddWithValue("@n", Math.Clamp(count, 1, 500));
        var list = new List<AuditEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new AuditEntry(r.GetInt64(0), SqliteDatabase.ParseUtc(r.GetString(1)),
                r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
        return list;
    }
}
