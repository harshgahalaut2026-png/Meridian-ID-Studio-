using Meridian.Core.Security;
using Meridian.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Meridian.Tests;

public class PasswordHasherTests
{
    private readonly Pbkdf2PasswordHasher _hasher = new(1000);

    [Fact]
    public void Hash_then_verify_succeeds_and_wrong_password_fails()
    {
        var hash = _hasher.Hash("Correct-Horse1");
        Assert.True(_hasher.Verify("Correct-Horse1", hash));
        Assert.False(_hasher.Verify("wrong-password1", hash));
    }

    [Fact]
    public void Same_password_produces_different_hashes()
    {
        Assert.NotEqual(_hasher.Hash("Abcdefg1"), _hasher.Hash("Abcdefg1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("v1.10.notbase64.notbase64")]
    [InlineData("v2.1000.AAAA.AAAA")]
    public void Malformed_hashes_never_verify(string stored)
    {
        Assert.False(_hasher.Verify("whatever1", stored));
    }

    [Fact]
    public void NeedsRehash_detects_lower_iteration_counts()
    {
        var weak = new Pbkdf2PasswordHasher(500).Hash("Abcdefg1");
        Assert.True(_hasher.NeedsRehash(weak));
        Assert.False(_hasher.NeedsRehash(_hasher.Hash("Abcdefg1")));
    }
}

public class PasswordPolicyTests
{
    [Theory]
    [InlineData("short1", false)]
    [InlineData("longbutnodigits", false)]
    [InlineData("12345678", false)]
    [InlineData("goodpass1", true)]
    public void Validate_enforces_length_letter_and_digit(string pw, bool valid) =>
        Assert.Equal(valid, PasswordPolicy.Validate(pw) is null);

    [Theory]
    [InlineData("ab", false)]
    [InlineData("has space", false)]
    [InlineData("admin.user-1", true)]
    public void ValidateUsername_checks_pattern(string name, bool valid) =>
        Assert.Equal(valid, PasswordPolicy.ValidateUsername(name) is null);
}

public class AuthServiceTests
{
    private readonly ManualTime _time = new();
    private readonly FakeAuditRepository _audit = new();

    private AuthService Create(FakeUserRepository? users = null) =>
        new(users ?? new FakeUserRepository(), new Pbkdf2PasswordHasher(1000), _audit, _time, NullLogger<AuthService>.Instance);

    [Fact]
    public async Task Initial_setup_creates_admin_once()
    {
        var auth = Create();
        Assert.True(await auth.RequiresInitialSetupAsync());
        var user = await auth.CreateInitialAdminAsync("admin", "Admin", "goodpass1");
        Assert.Equal(Meridian.Core.Models.UserRole.Admin, user.Role);
        Assert.False(await auth.RequiresInitialSetupAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => auth.CreateInitialAdminAsync("second", "S", "goodpass1"));
    }

    [Fact]
    public async Task Repeated_lockouts_wait_longer()
    {
        var auth = Create();
        async Task<LoginResult> FailFive()
        {
            for (var i = 0; i < 5; i++) await auth.LoginAsync("nobody", "wrong");
            return await auth.LoginAsync("nobody", "wrong");
        }
        Assert.Equal(TimeSpan.FromSeconds(30), (await FailFive()).RetryAfter);
        _time.Now += TimeSpan.FromSeconds(31);
        Assert.Equal(TimeSpan.FromSeconds(60), (await FailFive()).RetryAfter);
    }

    [Fact]
    public async Task Weak_password_is_rejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Create().CreateInitialAdminAsync("admin", "A", "weak"));
    }

    [Fact]
    public async Task Login_succeeds_with_correct_credentials_only()
    {
        var users = new FakeUserRepository();
        var auth = Create(users);
        await auth.CreateInitialAdminAsync("admin", "Admin", "goodpass1");
        auth.Logout();

        Assert.Equal(LoginStatus.InvalidCredentials, (await auth.LoginAsync("admin", "nope-nope1")).Status);
        Assert.False(auth.IsAuthenticated);
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync("ADMIN", "goodpass1")).Status);
        Assert.True(auth.IsAuthenticated);
    }

    [Fact]
    public async Task Five_failures_lock_the_account_until_the_lock_expires()
    {
        var auth = Create();
        await auth.CreateInitialAdminAsync("admin", "Admin", "goodpass1");
        auth.Logout();

        for (var i = 0; i < 5; i++) await auth.LoginAsync("admin", "bad-pass1");
        var locked = await auth.LoginAsync("admin", "goodpass1");
        Assert.Equal(LoginStatus.LockedOut, locked.Status);
        Assert.NotNull(locked.RetryAfter);

        _time.Now = _time.Now.AddSeconds(31);
        Assert.Equal(LoginStatus.Success, (await auth.LoginAsync("admin", "goodpass1")).Status);
    }
}
