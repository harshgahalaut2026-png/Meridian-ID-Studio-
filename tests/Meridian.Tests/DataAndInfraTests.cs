using System.Net;
using Meridian.Core.Abstractions;
using Meridian.Core.Configuration;
using Meridian.Core.Models;
using Meridian.Core.Web;
using Meridian.Data;
using Meridian.Data.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Meridian.Tests;

public class DatabaseTests
{
    private static async Task<SqliteDatabase> CreateDb(TempDir dir)
    {
        var db = new SqliteDatabase(dir.File("t.db"));
        await new DatabaseMigrator(db, NullLogger<DatabaseMigrator>.Instance).MigrateAsync();
        return db;
    }

    [Fact]
    public async Task Migrator_is_idempotent_and_sets_user_version()
    {
        using var dir = new TempDir();
        var db = new SqliteDatabase(dir.File("t.db"));
        var migrator = new DatabaseMigrator(db, NullLogger<DatabaseMigrator>.Instance);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();
        await using var conn = await db.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(migrator.LatestVersion, Convert.ToInt32(await cmd.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task Users_create_find_touch_and_reject_duplicates()
    {
        using var dir = new TempDir();
        var repo = new UserRepository(await CreateDb(dir));
        Assert.Equal(0, await repo.CountAsync());
        var u = await repo.CreateAsync("Alice", "Alice A", "hash", UserRole.Admin);
        var found = await repo.FindByUsernameAsync("alice");
        Assert.NotNull(found);
        Assert.Equal(u.Id, found!.Id);
        Assert.Null(found.LastLoginUtc);
        await repo.TouchLastLoginAsync(u.Id, DateTime.UtcNow);
        Assert.NotNull((await repo.FindByUsernameAsync("ALICE"))!.LastLoginUtc);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.CreateAsync("alice", "x", "h", UserRole.Operator));
    }

    [Fact]
    public async Task Datasets_round_trip_list_stats_and_cascade_delete()
    {
        using var dir = new TempDir();
        var db = await CreateDb(dir);
        var repo = new DatasetRepository(db);
        var rows = new List<string[]> { new[] { "1", "a \"quoted\" ✓" }, new[] { "2", "" } };
        var id = await repo.CreateAsync("Sample", "sample.csv", new[] { "Id", "Text" }, rows);

        var list = await repo.ListAsync();
        Assert.Single(list);
        Assert.Equal(2, list[0].RowCount);

        var table = await repo.GetTableAsync(id);
        Assert.NotNull(table);
        Assert.Equal(new[] { "Id", "Text" }, table!.Columns);
        Assert.Equal("a \"quoted\" ✓", table.Rows[0][1]);

        var stats = await repo.GetStatsAsync();
        Assert.Equal(1, stats.DatasetCount);
        Assert.Equal(2, stats.RowCount);

        await repo.DeleteAsync(id);
        Assert.Null(await repo.GetTableAsync(id));
        await using var conn = await db.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM dataset_rows";
        Assert.Equal(0, Convert.ToInt32(await cmd.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task Audit_returns_newest_first()
    {
        using var dir = new TempDir();
        var repo = new AuditRepository(await CreateDb(dir));
        await repo.AddAsync("u", "first", null);
        await repo.AddAsync(null, "second", "details");
        var recent = await repo.RecentAsync(10);
        Assert.Equal(new[] { "second", "first" }, recent.Select(e => e.Action));
        Assert.Equal("details", recent[0].Details);
    }
}

public class SettingsTests
{
    [Fact]
    public void Save_then_reload_preserves_values()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var s1 = new JsonSettingsService(paths, NullLogger<JsonSettingsService>.Instance);
        s1.Save(s1.Current with { Theme = AppTheme.Dark, ApiBaseUrl = "https://example.test", ApiTimeoutSeconds = 12 });
        var s2 = new JsonSettingsService(paths, NullLogger<JsonSettingsService>.Instance);
        Assert.Equal(AppTheme.Dark, s2.Current.Theme);
        Assert.Equal("https://example.test", s2.Current.ApiBaseUrl);
        Assert.Equal(12, s2.Current.ApiTimeoutSeconds);
    }

    [Fact]
    public void Corrupt_file_falls_back_to_defaults_and_keeps_backup()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        File.WriteAllText(paths.SettingsFile, "{ not json");
        var s = new JsonSettingsService(paths, NullLogger<JsonSettingsService>.Instance);
        Assert.Equal(AppTheme.System, s.Current.Theme);
        Assert.True(File.Exists(paths.SettingsFile + ".bad"));
    }
}

public class ApiClientTests
{
    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Current { get; set; } = new();
        public void Save(AppSettings settings) => Current = settings;
        public event EventHandler? Changed { add { } remove { } }
    }

    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string plainText) => "p:" + plainText;
        public string? Unprotect(string protectedValue) => protectedValue.StartsWith("p:") ? protectedValue[2..] : null;
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        public int Calls { get; private set; }
        public Func<int, HttpStatusCode> Status { get; set; } = _ => HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Last = request;
            return Task.FromResult(new HttpResponseMessage(Status(Calls)) { Content = new StringContent("{\"ok\":true}") });
        }
    }

    private static (ApiClient Client, CapturingHandler Handler, FakeSettings Settings) Create()
    {
        var handler = new CapturingHandler();
        var settings = new FakeSettings { Current = new AppSettings { ApiBaseUrl = "https://api.example.test/v1", ApiTokenProtected = "p:secret" } };
        var client = new ApiClient(new HttpClient(handler), settings, new PlainProtector(), NullLogger<ApiClient>.Instance);
        return (client, handler, settings);
    }

    [Fact]
    public async Task Builds_url_and_sends_bearer_token()
    {
        var (client, handler, _) = Create();
        var response = await client.SendAsync(HttpMethod.Get, "/items?x=1", null);
        Assert.True(response.IsSuccess);
        Assert.Equal("https://api.example.test/v1/items?x=1", handler.Last!.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.Last.Headers.Authorization!.Scheme);
        Assert.Equal("secret", handler.Last.Headers.Authorization.Parameter);
    }

    [Fact]
    public async Task Refuses_other_hosts_so_the_token_cannot_leak()
    {
        var (client, handler, _) = Create();
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(HttpMethod.Get, "https://evil.test/x", null));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Missing_base_url_gives_clear_error()
    {
        var (client, _, settings) = Create();
        settings.Current = new AppSettings();
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(HttpMethod.Get, "x", null));
    }

    [Fact]
    public async Task Get_retries_on_server_errors_but_post_does_not()
    {
        var (client, handler, _) = Create();
        handler.Status = n => n < 3 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
        Assert.True((await client.SendAsync(HttpMethod.Get, "x", null)).IsSuccess);
        Assert.Equal(3, handler.Calls);

        var (client2, handler2, _) = Create();
        handler2.Status = _ => HttpStatusCode.ServiceUnavailable;
        Assert.Equal(503, (await client2.SendAsync(HttpMethod.Post, "x", "{}")).StatusCode);
        Assert.Equal(1, handler2.Calls);
    }
}
