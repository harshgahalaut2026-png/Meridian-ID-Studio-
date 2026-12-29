using Meridian.Core.Abstractions;
using Meridian.Core.Models;
using Meridian.Core.Security;
using Microsoft.Extensions.Logging;

namespace Meridian.Core.Services;

public enum LoginStatus { Success, InvalidCredentials, LockedOut }

public sealed record LoginResult(LoginStatus Status, UserAccount? User, TimeSpan? RetryAfter);

public sealed class AuthService : IAuthService, ISessionContext
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan LockDuration = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, int> _lockouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly IUserRepository _users;
    private readonly IPasswordHasher _hasher;
    private readonly IAuditRepository _audit;
    private readonly TimeProvider _time;
    private readonly ILogger<AuthService> _log;
    private readonly object _gate = new();
    // Sign-in attempts run one at a time, so parallel guesses cannot all pass the lockout check before a failure is counted.
    private readonly SemaphoreSlim _loginGate = new(1, 1);
    private readonly Dictionary<string, (int Count, DateTimeOffset LockedUntil)> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<string> _dummyHash;

    public AuthService(IUserRepository users, IPasswordHasher hasher, IAuditRepository audit, TimeProvider time, ILogger<AuthService> log)
    {
        _users = users; _hasher = hasher; _audit = audit; _time = time; _log = log;
        _dummyHash = new Lazy<string>(() => _hasher.Hash("timing-equalisation-only"));
    }

    public UserAccount? CurrentUser { get; private set; }
    public bool IsAuthenticated => CurrentUser is not null;

    public async Task<bool> RequiresInitialSetupAsync(CancellationToken ct = default) =>
        await _users.CountAsync(ct) == 0;

    public async Task<UserAccount> CreateInitialAdminAsync(string username, string displayName, string password, CancellationToken ct = default)
    {
        var error = PasswordPolicy.ValidateUsername(username) ?? PasswordPolicy.Validate(password);
        if (error is not null) throw new ArgumentException(error);
        if (await _users.CountAsync(ct) > 0)
            throw new InvalidOperationException("Initial setup has already been completed.");

        var name = username.Trim();
        var display = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim();
        var user = await _users.CreateFirstAsync(name, display, _hasher.Hash(password), UserRole.Admin, ct)
                   ?? throw new InvalidOperationException("Initial setup has already been completed.");
        await _audit.AddAsync(user.Username, "setup.admin_created", null, ct);
        _log.LogInformation("Initial administrator account created");
        CurrentUser = user;
        return user;
    }

    public async Task<LoginResult> LoginAsync(string username, string password, CancellationToken ct = default)
    {
        await _loginGate.WaitAsync(ct);
        try { return await LoginOneAsync(username, password, ct); }
        finally { _loginGate.Release(); }
    }

    private async Task<LoginResult> LoginOneAsync(string username, string password, CancellationToken ct)
    {
        var key = (username ?? string.Empty).Trim();
        var now = _time.GetUtcNow();

        lock (_gate)
        {
            if (_failures.TryGetValue(key, out var f) && f.LockedUntil > now)
                return new LoginResult(LoginStatus.LockedOut, null, f.LockedUntil - now);
        }

        var user = key.Length == 0 ? null : await _users.FindByUsernameAsync(key, ct);
        bool ok;
        if (user is null)
        {
            _hasher.Verify(password ?? string.Empty, _dummyHash.Value); // keep timing similar
            ok = false;
        }
        else
        {
            ok = _hasher.Verify(password ?? string.Empty, user.PasswordHash);
        }

        if (!ok)
        {
            lock (_gate)
            {
                _failures.TryGetValue(key, out var f);
                var count = f.Count + 1;
                if (count < MaxFailures) _failures[key] = (count, default(DateTimeOffset));
                else
                {
                    // Each further lockout doubles the wait (30 s, 60 s ... at most 16 minutes) until a successful sign-in.
                    var earlier = _lockouts.GetValueOrDefault(key);
                    _lockouts[key] = earlier + 1;
                    _failures[key] = (0, now + LockDuration * Math.Pow(2, Math.Min(earlier, 5)));
                }
            }
            await _audit.AddAsync(user?.Username, "auth.login_failed", user is null ? "unknown user" : null, ct);
            return new LoginResult(LoginStatus.InvalidCredentials, null, null);
        }

        lock (_gate) { _failures.Remove(key); _lockouts.Remove(key); }
        await _users.TouchLastLoginAsync(user!.Id, now.UtcDateTime, ct);
        CurrentUser = user with { LastLoginUtc = now.UtcDateTime };
        await _audit.AddAsync(user.Username, "auth.login", null, ct);
        return new LoginResult(LoginStatus.Success, CurrentUser, null);
    }

    public void Logout() => CurrentUser = null;
}
