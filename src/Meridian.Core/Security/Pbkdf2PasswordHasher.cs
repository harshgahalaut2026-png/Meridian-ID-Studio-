using System.Security.Cryptography;
using Meridian.Core.Abstractions;

namespace Meridian.Core.Security;

/// <summary>PBKDF2-SHA256 with per-password random salt. Format: v1.{iterations}.{salt}.{key} (base64).</summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    public const int DefaultIterations = 210_000;
    private const int SaltSize = 16;
    private const int KeySize = 32;
    /// <summary>Upper bound for stored or configured iteration counts, so a tampered database cannot make sign-in hang.</summary>
    public const int MaxIterations = 2_000_000;
    private const int MaxSaltSize = 64;
    private const int MaxKeySize = 64;
    private const int MinKeySize = 16;
    private const int MaxStoredLength = 512;
    private readonly int _iterations;

    public Pbkdf2PasswordHasher(int iterations = DefaultIterations)
    {
        if (iterations < 1 || iterations > MaxIterations) throw new ArgumentOutOfRangeException(nameof(iterations));
        _iterations = iterations;
    }

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, _iterations, HashAlgorithmName.SHA256, KeySize);
        return $"v1.{_iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    public bool Verify(string password, string stored)
    {
        if (!TryParse(stored, out var iterations, out var salt, out var expected)) return false;
        var actual = Rfc2898DeriveBytes.Pbkdf2(password ?? string.Empty, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public bool NeedsRehash(string stored) =>
        !TryParse(stored, out var iterations, out _, out _) || iterations < _iterations;

    private static bool TryParse(string? stored, out int iterations, out byte[] salt, out byte[] key)
    {
        iterations = 0; salt = Array.Empty<byte>(); key = Array.Empty<byte>();
        if (string.IsNullOrEmpty(stored) || stored.Length > MaxStoredLength) return false;
        var parts = stored.Split('.');
        if (parts.Length != 4 || parts[0] != "v1") return false;
        if (!int.TryParse(parts[1], out iterations) || iterations < 1 || iterations > MaxIterations) return false;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            key = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException) { return false; }
        return salt.Length is > 0 and <= MaxSaltSize && key.Length is >= MinKeySize and <= MaxKeySize;
    }
}
