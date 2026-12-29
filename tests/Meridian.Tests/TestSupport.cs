using Meridian.Core.Abstractions;
using Meridian.Core.Models;
using Microsoft.Data.Sqlite;

namespace Meridian.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "meridian-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class FakeUserRepository : IUserRepository
{
    private readonly List<UserAccount> _users = new();
    public Task<int> CountAsync(CancellationToken ct = default) => Task.FromResult(_users.Count);
    public Task<UserAccount?> FindByUsernameAsync(string username, CancellationToken ct = default) =>
        Task.FromResult(_users.FirstOrDefault(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase)));
    public Task<UserAccount> CreateAsync(string username, string displayName, string passwordHash, UserRole role, CancellationToken ct = default)
    {
        var u = new UserAccount(_users.Count + 1, username, displayName, passwordHash, role, DateTime.UtcNow, null);
        _users.Add(u);
        return Task.FromResult(u);
    }
    public Task<UserAccount?> CreateFirstAsync(string username, string displayName, string passwordHash, UserRole role, CancellationToken ct = default)
    {
        lock (_users)
        {
            if (_users.Count > 0) return Task.FromResult<UserAccount?>(null);
            var u = new UserAccount(1, username, displayName, passwordHash, role, DateTime.UtcNow, null);
            _users.Add(u);
            return Task.FromResult<UserAccount?>(u);
        }
    }
    public Task TouchLastLoginAsync(long id, DateTime utc, CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class FakeAuditRepository : IAuditRepository
{
    public List<string> Actions { get; } = new();
    public Task AddAsync(string? username, string action, string? details, CancellationToken ct = default)
    {
        Actions.Add(action);
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<AuditEntry>> RecentAsync(int count, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AuditEntry>>(Array.Empty<AuditEntry>());
}
