using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Meridian.Data;

/// <summary>Forward-only schema migrations tracked with PRAGMA user_version. Append new scripts; never edit old ones.</summary>
public sealed class DatabaseMigrator
{
    private static readonly string[] Migrations =
    {
        // v1: users, datasets, rows, audit log
        """
        CREATE TABLE users(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            username TEXT NOT NULL UNIQUE COLLATE NOCASE,
            display_name TEXT NOT NULL,
            password_hash TEXT NOT NULL,
            role INTEGER NOT NULL,
            created_utc TEXT NOT NULL,
            last_login_utc TEXT NULL);
        CREATE TABLE datasets(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            source_file TEXT NULL,
            columns_json TEXT NOT NULL,
            row_count INTEGER NOT NULL,
            created_utc TEXT NOT NULL);
        CREATE TABLE dataset_rows(
            dataset_id INTEGER NOT NULL REFERENCES datasets(id) ON DELETE CASCADE,
            row_index INTEGER NOT NULL,
            values_json TEXT NOT NULL,
            PRIMARY KEY(dataset_id, row_index)) WITHOUT ROWID;
        CREATE TABLE audit_log(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            ts_utc TEXT NOT NULL,
            username TEXT NULL,
            action TEXT NOT NULL,
            details TEXT NULL);
        """,
        // v2: individual cardholders and their configurable fields
        """
        CREATE TABLE card_fields(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL UNIQUE COLLATE NOCASE,
            type INTEGER NOT NULL,
            required INTEGER NOT NULL,
            sort_order INTEGER NOT NULL);
        CREATE TABLE cardholders(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            data_json TEXT NOT NULL,
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL);
        """,
        // v3: removing a field only hides it, so adding it again brings its values back
        """
        ALTER TABLE card_fields ADD COLUMN removed INTEGER NOT NULL DEFAULT 0;
        """
    };

    private readonly SqliteDatabase _db;
    private readonly ILogger<DatabaseMigrator> _log;

    public DatabaseMigrator(SqliteDatabase db, ILogger<DatabaseMigrator> log)
    {
        _db = db; _log = log;
    }

    public int LatestVersion => Migrations.Length;

    public async Task MigrateAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await ExecAsync(conn, null, "PRAGMA journal_mode=WAL;", ct);

        await using var versionCmd = conn.CreateCommand();
        versionCmd.CommandText = "PRAGMA user_version;";
        var current = Convert.ToInt32(await versionCmd.ExecuteScalarAsync(ct));

        for (var v = current; v < Migrations.Length; v++)
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            await ExecAsync(conn, tx, Migrations[v], ct);
            await ExecAsync(conn, tx, $"PRAGMA user_version = {v + 1};", ct);
            await tx.CommitAsync(ct);
            _log.LogInformation("Database migrated to version {Version}", v + 1);
        }
    }

    private static async Task ExecAsync(SqliteConnection conn, SqliteTransaction? tx, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
