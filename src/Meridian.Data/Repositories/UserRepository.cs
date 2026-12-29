using Meridian.Core.Abstractions;
using Meridian.Core.Models;
using Microsoft.Data.Sqlite;

namespace Meridian.Data.Repositories;

public sealed class UserRepository : IUserRepository
{
    private const string Columns = "id, username, display_name, password_hash, role, created_utc, last_login_utc";
    private readonly SqliteDatabase _db;

    public UserRepository(SqliteDatabase db) => _db = db;

    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM users";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task<UserAccount?> FindByUsernameAsync(string username, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM users WHERE username = @u";
        cmd.Parameters.AddWithValue("@u", username);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Map(r) : null;
    }

    public async Task<UserAccount> CreateAsync(string username, string displayName, string passwordHash, UserRole role, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "INSERT INTO users(username, display_name, password_hash, role, created_utc) VALUES(@u,@d,@p,@r,@c); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("@u", username);
        cmd.Parameters.AddWithValue("@d", displayName);
        cmd.Parameters.AddWithValue("@p", passwordHash);
        cmd.Parameters.AddWithValue("@r", (int)role);
        cmd.Parameters.AddWithValue("@c", SqliteDatabase.ToIso(now));
        try
        {
            var id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            return new UserAccount(id, username, displayName, passwordHash, role, now, null);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new InvalidOperationException("A user with this name already exists.", ex);
        }
    }

    public async Task<UserAccount?> CreateFirstAsync(string username, string displayName, string passwordHash, UserRole role, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        // One statement: the "no users yet" check and the insert cannot be separated by another writer.
        cmd.CommandText =
            "INSERT INTO users(username, display_name, password_hash, role, created_utc) " +
            "SELECT @u,@d,@p,@r,@c WHERE NOT EXISTS (SELECT 1 FROM users); " +
            "SELECT CASE WHEN changes() > 0 THEN last_insert_rowid() ELSE 0 END;";
        cmd.Parameters.AddWithValue("@u", username);
        cmd.Parameters.AddWithValue("@d", displayName);
        cmd.Parameters.AddWithValue("@p", passwordHash);
        cmd.Parameters.AddWithValue("@r", (int)role);
        cmd.Parameters.AddWithValue("@c", SqliteDatabase.ToIso(now));
        var id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        return id == 0 ? null : new UserAccount(id, username, displayName, passwordHash, role, now, null);
    }

    public async Task TouchLastLoginAsync(long id, DateTime utc, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE users SET last_login_utc = @t WHERE id = @id";
        cmd.Parameters.AddWithValue("@t", SqliteDatabase.ToIso(utc));
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static UserAccount Map(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), (UserRole)r.GetInt32(4),
        SqliteDatabase.ParseUtc(r.GetString(5)),
        r.IsDBNull(6) ? null : SqliteDatabase.ParseUtc(r.GetString(6)));
}
